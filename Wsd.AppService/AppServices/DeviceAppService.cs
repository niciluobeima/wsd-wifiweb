using System;
using System.Collections.Generic;
using System.Linq;
using Wsd.Common.Const;
using Wsd.Common.DtoModel;
using Wsd.Common.Helper;
using Wsd.Common.Result;
using Wsd.Domain.Entitys.Monitor;
using Wsd.Infrastructure.DBUtility;
using Wsd.AppService.Protocol;
using Wsd.Infrastructure.Repositories;

namespace Wsd.AppService.AppServices
{
    /// <summary>
    /// 设备管理。
    ///
    /// 除了常规增删改查，这里承担一个关键职责：
    /// 上下限 / 补偿值 / 采集间隔一旦改动，就自动生成一条下发指令，
    /// 让现场屏幕按新参数工作（屏幕端的声光报警由它自己按阈值判断）。
    /// </summary>
    public class DeviceAppService
    {
        public PagedResult<DeviceListView> Query(DeviceQuery query, int offlineMinutes)
        {
            using (var db = new WsdDbContext())
            {
                return new DeviceRepository(db).QueryDevices(query, offlineMinutes);
            }
        }

        public MON_Device Get(int id)
        {
            using (var db = new WsdDbContext())
            {
                return new DeviceRepository(db).GetDevice(id);
            }
        }

        /// <summary>设备管理页顶部统计条（总数/在线/离线/待下发/停用）。</summary>
        public DeviceStatView QueryStats(int offlineMinutes)
        {
            using (var db = new WsdDbContext())
            {
                return new DeviceRepository(db).QueryDeviceStats(offlineMinutes);
            }
        }

        /// <summary>单台设备的实时值（编辑页顶部"当前读数"）。</summary>
        public RealtimeRow GetRealtime(int deviceId)
        {
            using (var db = new WsdDbContext())
            {
                return new DeviceRepository(db).GetRealtime(deviceId);
            }
        }

        /// <summary>
        /// 取设备的版本戳（UpdateTime 的 Ticks 字符串）。
        /// 保存成功后回给页面，让同一个页面继续操作（比如再点一次「下发到屏」）
        /// 不会被自己的上一次保存判成"过期表单"。
        /// </summary>
        public string GetRowStamp(int deviceId)
        {
            using (var db = new WsdDbContext())
            {
                var updateTime = db.MON_Device
                                   .Where(d => d.Id == deviceId)
                                   .Select(d => d.UpdateTime)
                                   .FirstOrDefault();

                return updateTime.HasValue ? updateTime.Value.Ticks.ToString() : null;
            }
        }

        /// <summary>按设备编号（报文 BN）取设备。网关拉配置时用。</summary>
        public MON_Device GetByNo(string deviceNo)
        {
            using (var db = new WsdDbContext())
            {
                return new DeviceRepository(db).GetDeviceByNo(deviceNo);
            }
        }

        public List<AreaView> GetAreas()
        {
            using (var db = new WsdDbContext())
            {
                return new DeviceRepository(db).ListAreas();
            }
        }

        public List<KeyValuePair<int, string>> GetDeviceOptions()
        {
            using (var db = new WsdDbContext())
            {
                return new DeviceRepository(db).GetDeviceOptions();
            }
        }

        /// <summary>新增/编辑设备。返回结果 + 是否已生成下发指令。</summary>
        public OpResult Save(DeviceEditModel model, int userId, string userName)
        {
            // 模型可能为 null：请求体不是表单编码（比如直接 POST JSON）、或者页面元素被删导致没提交任何字段时，
            // MVC 的默认绑定器拿不到值。这里必须挡住，否则 Validate 里第一行访问属性就抛 NullReference。
            if (model == null) return OpResult.Fail("提交的数据为空，请刷新页面重试");

            var errors = Validate(model);
            if (errors.Count > 0) return OpResult.Fail(errors[0]);

            using (var db = new WsdDbContext())
            {
                var repo = new DeviceRepository(db);
                var cmdRepo = new CmdRepository(db);

                var exists = repo.GetDeviceByNo(model.DeviceNo);
                if (exists != null && exists.Id != model.Id)
                {
                    return OpResult.Fail("设备编号 " + model.DeviceNo + " 已存在");
                }

                MON_Device entity;
                bool isNew = model.Id <= 0;

                if (isNew)
                {
                    entity = new MON_Device
                    {
                        CreateTime = DateTime.Now,
                        CreateUserId = userId
                    };
                }
                else
                {
                    entity = repo.GetDevice(model.Id);
                    if (entity == null) return OpResult.Fail("设备不存在或已被删除");

                    // 版本戳校验：页面是"哪一刻"打开的，就只能基于那一刻的数据来改。
                    // 不校验的话，浏览器后退回来的旧表单（名称还是老的）一点保存
                    // 就会把新改的名称/参数静默冲掉——现场看到的就是"改完又变回去"。
                    var stale = DetectStaleForm(model.RowStamp, entity);
                    if (stale != null) return OpResult.Fail(stale);
                }

                // 记录改动前的阈值/补偿，用于判断是否需要下发
                decimal? oldTempUp = entity.TempUp, oldTempDown = entity.TempDown;
                decimal? oldHumiUp = entity.HumiUp, oldHumiDown = entity.HumiDown;
                decimal oldTempOffset = entity.TempOffset, oldHumiOffset = entity.HumiOffset;
                int oldInterval = entity.IntervalMinutes;

                ApplyModelToEntity(db, entity, model, userId);

                repo.SaveDevice(entity);
                repo.SaveChanges();

                // 指标行是主数据（型号决定能测哪几项），写完再回写设备表的温度/湿度旧列。
                // 放在 SaveChanges 之后，是因为新增设备要先拿到 Id 才能挂指标行。
                ApplyMetrics(db, entity, model);

                // 【重要】保存只写档案，不生成下发指令、不连设备。
                // 下发是单独的动作（设备列表 / 编辑页的「下发到屏」按钮），
                // 这样"改了参数"和"要不要现在改屏"是两件事——否则改个名称、改个区域也会往屏上写一遍。
                WriteLog(db, userId, userName, isNew ? "新增设备" : "编辑设备",
                    string.Format("编号 {0} / 名称 {1}", entity.DeviceNo, entity.DeviceName));

                string message = isNew ? "设备已添加" : "设备已保存";

                bool paramsChanged = isNew || oldTempUp != entity.TempUp || oldTempDown != entity.TempDown
                                     || oldHumiUp != entity.HumiUp || oldHumiDown != entity.HumiDown
                                     || oldTempOffset != entity.TempOffset || oldHumiOffset != entity.HumiOffset;

                if (paramsChanged)
                {
                    // 打上"待下发"标记：在成功下发之前，回读同步不能拿屏上的旧值覆盖这份档案，
                    // 否则用户刚改的补偿会被同步冲回去（表现为"改了又变回来"）
                    entity.ParamsDirty = 1;
                    db.SaveChanges();

                    message += "（未下发，需要时点「下发到屏」）";
                }

                return OpResult.Ok(message);
            }
        }

        /// <summary>
        /// 判断提交上来的表单是不是"过期页面"。返回 null 表示可以继续，返回字符串表示拒绝原因。
        ///
        /// 场景：编辑页打开后，设备又被改过一次（另一个标签页、别人、或自己点了浏览器后退
        /// 从缓存里恢复了旧表单）。这时页面上的名称/参数已经不是库里最新的那份，
        /// 直接保存会把那次修改静默覆盖掉——用户看到的现象是"名称自己变回去了"。
        ///
        /// 这里让"覆盖"变成一个明确的失败提示，而不是悄悄写库。
        /// 新建设备（RowStamp 为空）不校验；老接口/自测不传也不校验（向后兼容）。
        /// </summary>
        private static string DetectStaleForm(string rowStamp, MON_Device entity)
        {
            if (string.IsNullOrWhiteSpace(rowStamp)) return null;
            if (!entity.UpdateTime.HasValue) return null;

            long stamp;
            if (!long.TryParse(rowStamp, out stamp)) return null;
            if (stamp == entity.UpdateTime.Value.Ticks) return null;

            return string.Format(
                "这台设备在你打开页面之后又被改过了（库里现在的名称是「{0}」，更新时间 {1:yyyy-MM-dd HH:mm:ss}）。" +
                "为避免覆盖那次修改，本次保存没有执行——请刷新页面后重新编辑。",
                entity.DeviceName, entity.UpdateTime.Value);
        }

        /// <summary>
        /// 把编辑页提交的模型映射到实体上（含各种兜底收敛）。
        ///
        /// 单独拆出来是为了让 Save 只负责"流程"（校验 → 映射 → 存 → 指标 → 日志），
        /// 字段赋值这种琐碎但容易漏的东西集中在一处，加字段时不会漏。
        /// </summary>
        private static void ApplyModelToEntity(WsdDbContext db, MON_Device entity, DeviceEditModel model, int userId)
        {
            entity.DeviceNo = model.DeviceNo.Trim();
            entity.DeviceName = model.DeviceName.Trim();
            entity.AreaId = model.AreaId;
            entity.ModelId = model.ModelId;
            entity.InstallDate = model.InstallDate;

            // 设备档案上的型号文本跟型号表保持一致（列表、导出直接显示，不用每行关联查询）
            if (model.ModelId.HasValue && model.ModelId.Value > 0)
            {
                var modelEntity = db.MON_DeviceModel.FirstOrDefault(m => m.Id == model.ModelId.Value);
                entity.Model = modelEntity == null
                    ? model.Model
                    : (string.IsNullOrWhiteSpace(modelEntity.ModelCode) ? modelEntity.ModelName : modelEntity.ModelCode);
            }
            else
            {
                entity.Model = model.Model;
            }

            entity.InstallAddress = model.InstallAddress;

            // 这四列是"指标表派生出来的缓存"：编辑页提交的是 Metrics[]，不是它们。
            // 调用方没给值（null）时不能当成"清空"来写——否则一个没配指标的设备
            // 或只改名称的老接口，一保存就会把上下限抹成 NULL。
            if (model.TempUp.HasValue || model.TempDown.HasValue)
            {
                entity.TempUp = model.TempUp;
                entity.TempDown = model.TempDown;
            }
            if (model.HumiUp.HasValue || model.HumiDown.HasValue)
            {
                entity.HumiUp = model.HumiUp;
                entity.HumiDown = model.HumiDown;
            }

            entity.TempOffset = model.TempOffset;
            entity.HumiOffset = model.HumiOffset;

            // 补偿一律由屏自己加（固件 Uart.c: value += offsets），平台不再补算。
            entity.Protocol = model.Protocol == WsdConst.ProtocolAa55
                ? WsdConst.ProtocolAa55
                : (model.Protocol == WsdConst.ProtocolModbusRtu ? WsdConst.ProtocolModbusRtu : WsdConst.ProtocolModbus);
            entity.IpAddress = string.IsNullOrWhiteSpace(model.IpAddress) ? null : model.IpAddress.Trim();
            entity.Port = model.Port <= 0 ? 8000 : model.Port;
            entity.SlaveId = model.SlaveId <= 0 ? 1 : model.SlaveId;
            entity.UplinkMode = (model.UplinkMode == WsdConst.UplinkPoll || model.UplinkMode == WsdConst.UplinkBoth)
                ? model.UplinkMode
                : WsdConst.UplinkReport;
            entity.IntervalMinutes = model.IntervalMinutes;
            entity.AlarmEnabled = model.AlarmEnabled == 1 ? 1 : 0;
            entity.Status = model.Status == 1 ? 1 : 0;
            entity.Remark = model.Remark;
            entity.UpdateTime = DateTime.Now;
            entity.UpdateUserId = userId;
        }

        /// <summary>
        /// 把设备当前档案里的上下限/补偿下发到屏（独立动作，和"保存"分开）。
        ///
        /// 为什么单独做：保存是"改档案"，下发是"改现场设备"，两件事不该捆在一起。
        /// 以前保存就下发，导致只改个名称、改个区域也会往屏上写一遍参数，
        /// 而且没有"改完先看看、确认了再下发"的余地。
        ///
        /// 直连型设备：生成指令 → 立即写寄存器 → 读回校验，当场返回成败。
        /// 上报型设备：只入队，等它 POST /BoxData 时顺路取走。
        /// </summary>
        public OpResult PushToDevice(int deviceId, int userId, string userName)
        {
            using (var db = new WsdDbContext())
            {
                var device = new DeviceRepository(db).GetDevice(deviceId);
                if (device == null) return OpResult.Fail("设备不存在");

                if (device.Status != 1) return OpResult.Fail("设备已停用，先启用再下发");
                if (string.IsNullOrWhiteSpace(device.IpAddress) && device.UplinkMode != WsdConst.UplinkReport)
                {
                    return OpResult.Fail("设备没有配置 IP，无法直连下发");
                }

                EnqueueThreshold(db, device);
                db.SaveChanges();

                // SupersedeOld 已经把同类型的旧指令作废，队首这条就是刚生成的
                int commandId = db.MON_Command
                    .Where(c => c.DeviceId == device.Id
                                && c.CmdType == WsdConst.CmdThreshold
                                && c.Status == WsdConst.CmdPending)
                    .OrderByDescending(c => c.Id)
                    .Select(c => c.Id)
                    .FirstOrDefault();

                WriteLog(db, userId, userName, "下发到屏",
                    string.Format("设备 {0}（{1}）：温度 {2}~{3} 补偿 {4}；湿度 {5}~{6} 补偿 {7}",
                        device.DeviceNo, device.DeviceName,
                        device.TempDown ?? 0m, device.TempUp ?? 0m, device.TempOffset,
                        device.HumiDown ?? 0m, device.HumiUp ?? 0m, device.HumiOffset));

                if (device.UplinkMode == WsdConst.UplinkReport)
                {
                    return OpResult.Ok("已生成下发指令，等设备下次上报时取走");
                }

                var downlink = new DownlinkAppService();
                if (!Settings.SettingsProvider.Current.DirectPushEnabled)
                {
                    return OpResult.Ok("已生成下发指令（平台直连已关闭，等待现场网关取走）");
                }

                // 按指令 Id 精确推送。不能再用"本次推成功几条"来判成败：
                // 补发定时器每 5 秒扫一次，经常在按钮按下之前就把这条推走了，
                // 那样 PushForDevice 拿到 0 条待发，会把"其实已经成功"误报成"下发未成功"。
                downlink.PushOne(commandId);

                // 回查这条指令的最终状态——它才是"屏上到底成没成"的唯一依据
                var final = db.MON_Command.AsNoTracking().FirstOrDefault(c => c.Id == commandId);
                if (final == null) return OpResult.Fail("下发指令已被清理，请重试");

                // 首次没推成功（模块会话没释放、或撞上轮询），隔一下当场再试一次：
                // 后台每 5 秒也会重试，但让操作人干等 5 秒体验太差
                if (final.Status == WsdConst.CmdPending || final.Status == WsdConst.CmdFailed)
                {
                    db.Database.ExecuteSqlCommand(
                        "UPDATE MON_Command SET Status = 0, RetryCount = 0 WHERE Id = {0} AND Status = 3", commandId);
                    db.SaveChanges();

                    System.Threading.Thread.Sleep(400);
                    downlink.PushOne(commandId);

                    final = db.MON_Command.AsNoTracking().FirstOrDefault(c => c.Id == commandId);
                    if (final == null) return OpResult.Fail("下发指令已被清理，请重试");
                }

                if (final.Status == WsdConst.CmdSuccess)
                {
                    // 已经落到屏上了，档案与设备一致，清掉待下发标记，回读同步恢复正常
                    device.ParamsDirty = 0;
                    db.SaveChanges();

                    string verify = final.AckMessage ?? string.Empty;
                    int idx = verify.IndexOf('；');
                    return OpResult.Ok(idx > 0 ? "已下发到设备并校验通过" + verify.Substring(idx) : "已下发到设备并校验通过");
                }

                if (final.Status == WsdConst.CmdSent)
                {
                    return OpResult.Ok("设备已取走指令，等待它回执");
                }

                if (final.Status == WsdConst.CmdPending)
                {
                    // 两次都没推成：指令留在队列，后台每 5 秒继续重试，或等设备来取件
                    return OpResult.Ok("指令已入队，后台每 5 秒自动重试（" +
                        (final.AckMessage ?? "尚未推送") + "）");
                }

                return OpResult.Fail("下发未成功：" + (final.AckMessage ?? "请到「下发记录」查看原因"));
            }
        }

        /// <summary>
        /// 给"没有指标行"的设备补记录（老版本建的设备、或指标功能上线前就存在的设备）。
        /// 只补缺的，不动已有记录；补完阈值取设备表里的旧列，等于把当时的值继承过来。
        /// 在站点启动时调一次即可，重复调用无副作用。
        /// </summary>
        public void RepairMissingMetrics()
        {
            using (var db = new WsdDbContext())
            {
                var devices = db.MON_Device.ToList();

                var missing = new List<MON_Device>();
                foreach (var device in devices)
                {
                    if (!db.MON_DeviceMetric.Any(x => x.DeviceId == device.Id)) missing.Add(device);
                }

                if (missing.Count == 0) return;

                foreach (var device in missing)
                {
                    InitDeviceMetrics(db, device, device.ModelId);
                }

                db.SaveChanges();

                int fixedCount = missing.Count(d => db.MON_DeviceMetric.Any(x => x.DeviceId == d.Id));

                if (fixedCount > 0)
                {
                    LogHelper.Info(string.Format("补齐设备指标行：{0} 台设备原来没有阈值记录，已按型号补齐", fixedCount));
                }
            }
        }

        /// <summary>
        /// 新设备按型号可测指标初始化指标行，阈值取批次参数/字典默认。
        /// 没有这一步，新设备就没有 MON_DeviceMetric 记录，编辑页打开只有默认值、报警判定也没据可依。
        /// </summary>
        private static void InitDeviceMetrics(WsdDbContext db, MON_Device device, int? modelId)
        {
            if (db.MON_DeviceMetric.Any(x => x.DeviceId == device.Id)) return;

            var metricIds = modelId.HasValue
                ? db.MON_DeviceModel_Metric.Where(l => l.ModelId == modelId.Value).OrderBy(l => l.Sort).Select(l => l.MetricId).ToList()
                : new List<int>();

            // 设备没挂型号（或型号没配可测指标）时退回整本字典：
            // 温湿度屏只有温度、湿度两个指标，全给上不会多建；没这一步会留下"空指标表"的设备。
            if (metricIds.Count == 0)
            {
                metricIds = db.MON_Metric.OrderBy(m => m.Sort).Select(m => m.Id).ToList();
            }

            if (metricIds.Count == 0) return;

            var metrics = db.MON_Metric.Where(m => metricIds.Contains(m.Id)).OrderBy(m => m.Sort).ToList();

            int sort = 1;

            foreach (var metric in metrics)
            {
                decimal min = metric.DefaultMin ?? 0m;
                decimal max = metric.DefaultMax ?? 0m;
                decimal offset = 0m;

                if (metric.MetricCode == "temp")
                {
                    min = device.TempDown ?? min;
                    max = device.TempUp ?? max;
                    offset = device.TempOffset;
                }
                else if (metric.MetricCode == "humi")
                {
                    min = device.HumiDown ?? min;
                    max = device.HumiUp ?? max;
                    offset = device.HumiOffset;
                }

                db.MON_DeviceMetric.Add(new MON_DeviceMetric
                {
                    DeviceId = device.Id,
                    MetricId = metric.Id,
                    Enabled = 1,
                    MinValue = min,
                    MaxValue = max,
                    OffsetValue = offset,
                    AlarmEnabled = device.AlarmEnabled,
                    Sort = sort++
                });
            }
        }

        /// <summary>
        /// 写入设备指标行（阈值/补偿/报警），并把温度、湿度回写到设备表的旧列。
        ///
        /// 为什么还要回写：下发组帧、报警判定、Excel 导出现在都读 device.TempUp 等旧列，
        /// 改成全链路读指标表要动的地方太多、风险大。这里让旧列成为"派生缓存"，
        /// 指标表为唯一入口，两边永远一致。
        /// </summary>
        private static void ApplyMetrics(WsdDbContext db, MON_Device device, DeviceEditModel model)
        {
            // 老页面/接口没传指标行（例如只改名称）：保持原逻辑，不动指标
            if (model.Metrics == null || model.Metrics.Count == 0) return;

            var allowed = db.MON_DeviceModel_Metric
                            .Where(l => l.ModelId == model.ModelId)
                            .Select(l => l.MetricId)
                            .ToList();

            var dict = db.MON_Metric.ToDictionary(m => m.Id);
            var existing = db.MON_DeviceMetric.Where(x => x.DeviceId == device.Id).ToList();

            int sort = 1;

            foreach (var row in model.Metrics)
            {
                if (!dict.ContainsKey(row.MetricId)) continue;

                var record = existing.FirstOrDefault(x => x.MetricId == row.MetricId);

                // 型号不允许的指标一律拒绝（防止页面伪造），已有记录顺手删掉
                if (model.ModelId.HasValue && allowed.Count > 0 && !allowed.Contains(row.MetricId))
                {
                    if (record != null) db.MON_DeviceMetric.Remove(record);
                    continue;
                }

                if (record == null)
                {
                    record = new MON_DeviceMetric { DeviceId = device.Id, MetricId = row.MetricId };
                    db.MON_DeviceMetric.Add(record);
                }

                record.Enabled = row.Enabled ? 1 : 0;
                record.MinValue = row.MinValue;
                record.MaxValue = row.MaxValue;
                record.OffsetValue = Math.Round(row.OffsetValue, 1);
                record.AlarmEnabled = row.AlarmEnabled ? 1 : 0;
                record.Sort = sort++;
            }

            // 提交里没有、库里还留着的（换型号后旧型号才有的指标）：删掉
            foreach (var record in existing)
            {
                bool inSubmit = model.Metrics.Any(r => r.MetricId == record.MetricId);
                if (!inSubmit && !db.Entry(record).State.Equals(System.Data.Entity.EntityState.Deleted))
                {
                    db.MON_DeviceMetric.Remove(record);
                }
            }

            db.SaveChanges();

            WriteBackLegacyColumns(db, device);
        }

        /// <summary>
        /// 把指标表里的温度/湿度回写到设备表旧列。
        /// 补偿值也在这里统一来源：改补偿只改指标表，设备表的 TempOffset 由这里派生。
        /// </summary>
        private static void WriteBackLegacyColumns(WsdDbContext db, MON_Device device)
        {
            // 规则集中在 DeviceMetricSync：只改指标表，旧列由它统一派生
            DeviceMetricSync.WriteBackLegacy(db, device);
        }

        /// <summary>
        /// 读某台设备的指标行，供编辑页回填。
        /// 按"型号可测指标"生成行，库里没有的用指标字典默认上下限填上，方便直接保存。
        /// </summary>
        public List<DeviceMetricEditModel> GetDeviceMetrics(int deviceId, int modelId)
        {
            using (var db = new WsdDbContext())
            {
                var metricIds = modelId > 0
                    ? db.MON_DeviceModel_Metric.Where(l => l.ModelId == modelId).OrderBy(l => l.Sort).Select(l => l.MetricId).ToList()
                    : new List<int>();

                var dict = db.MON_Metric.Where(m => m.Status == 1).OrderBy(m => m.Sort).ToList();
                var saved = db.MON_DeviceMetric.Where(x => x.DeviceId == deviceId).ToList();

                var result = new List<DeviceMetricEditModel>();

                foreach (var metric in dict)
                {
                    if (metricIds.Count > 0 && !metricIds.Contains(metric.Id)) continue;

                    var record = saved.FirstOrDefault(x => x.MetricId == metric.Id);

                    result.Add(new DeviceMetricEditModel
                    {
                        MetricId = metric.Id,
                        Enabled = record == null || record.Enabled == 1,
                        MinValue = record != null && record.MinValue.HasValue ? record.MinValue : metric.DefaultMin,
                        MaxValue = record != null && record.MaxValue.HasValue ? record.MaxValue : metric.DefaultMax,
                        OffsetValue = record != null ? record.OffsetValue : 0m,
                        AlarmEnabled = record == null || record.AlarmEnabled == 1
                    });
                }

                return result;
            }
        }

        /// <summary>
        /// 实测采集间隔（分钟）：按最近若干条历史数据的相邻时间差取中位数。
        /// 用来核对"设定的间隔到底生效没有"——设定 60 分钟、实测 5 分钟，说明固件没按新周期报。
        /// 数据不足两条返回 null（页面显示 --）。
        /// </summary>
        public int? GetMeasuredIntervalMinutes(int deviceId)
        {
            using (var db = new WsdDbContext())
            {
                var times = db.MON_Data
                              .Where(d => d.DeviceId == deviceId)
                              .OrderByDescending(d => d.CollectTime)
                              .Take(11)
                              .Select(d => d.CollectTime)
                              .ToList();

                if (times.Count < 2) return null;

                var gaps = new List<double>();

                for (int i = 0; i < times.Count - 1; i++)
                {
                    double gap = (times[i] - times[i + 1]).TotalMinutes;
                    if (gap > 0) gaps.Add(gap);
                }

                if (gaps.Count == 0) return null;

                // 取中位数：中间漏采一条也不会把结果拉飞
                gaps.Sort();
                return (int)Math.Round(gaps[gaps.Count / 2]);
            }
        }

        public OpResult Delete(int id, int userId, string userName)
        {
            using (var db = new WsdDbContext())
            {
                var repo = new DeviceRepository(db);
                var entity = repo.GetDevice(id);
                if (entity == null) return OpResult.Fail("设备不存在");

                // 历史数据是追溯依据，删设备不删数据；这里只删设备档案与实时值，
                // 历史表保留（DeviceNo 仍在，导出时按编号还能查到）。
                var realtime = db.MON_RealTime.FirstOrDefault(r => r.DeviceId == id);
                if (realtime != null) db.MON_RealTime.Remove(realtime);

                // 指标行跟着设备走，别留孤儿记录（否则新设备复用了这个 Id 会读到别人的阈值）
                var metricRows = db.MON_DeviceMetric.Where(x => x.DeviceId == id).ToList();
                foreach (var row in metricRows) db.MON_DeviceMetric.Remove(row);

                var cmds = db.MON_Command.Where(c => c.DeviceId == id && c.Status == 0).ToList();
                foreach (var cmd in cmds)
                {
                    cmd.Status = WsdConst.CmdFailed;
                    cmd.AckTime = DateTime.Now;
                    cmd.AckMessage = "设备已删除";
                }

                repo.DeleteDevice(entity);
                repo.SaveChanges();

                WriteLog(db, userId, userName, "删除设备", "编号 " + entity.DeviceNo + " / " + entity.DeviceName);

                return OpResult.Ok("设备已删除（历史数据保留）");
            }
        }

        /// <summary>
        /// 批量下发到屏。
        ///
        /// 和单台下发不同，这里**只入队、不立即逐台直连**：
        ///   - 100 台设备挨个建 TCP 连接会把串口服务器的会话表打满（踩过：45 秒内全部超时）
        ///   - 批量操作本来就不是"立刻要看到结果"，而是"排好队让系统慢慢发"
        /// 入队后由后台补发定时器（每 5 秒一轮）逐台推送，结果到「下发记录」里看。
        /// 停用 / 没配 IP 的设备直接跳过并说明原因，不静默忽略。
        /// </summary>
        public OpResult BatchPush(int[] ids, int userId, string userName)
        {
            if (ids == null || ids.Length == 0) return OpResult.Fail("请先勾选要下发的设备");

            var idList = ids.Where(x => x > 0).Distinct().ToList();
            if (idList.Count == 0) return OpResult.Fail("请先勾选要下发的设备");
            if (idList.Count > 500) return OpResult.Fail("一次最多批量下发 500 台，请分批操作");

            int queued = 0;
            var skipped = new List<string>();

            using (var db = new WsdDbContext())
            {
                var devices = db.MON_Device.Where(d => idList.Contains(d.Id)).OrderBy(d => d.Id).ToList();

                foreach (var device in devices)
                {
                    if (device.Status != 1)
                    {
                        skipped.Add(device.DeviceNo + "（已停用）");
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(device.IpAddress) && device.UplinkMode != WsdConst.UplinkReport)
                    {
                        skipped.Add(device.DeviceNo + "（未配 IP）");
                        continue;
                    }

                    // 每台生成一条新指令；SupersedeOld 会把同设备上还没发的旧指令作废，
                    // 所以连着点两次批量下发不会在队列里堆两份。
                    EnqueueThreshold(db, device);
                    queued++;
                }

                db.SaveChanges();

                string detail = string.Format("勾选 {0} 台，入队 {1} 台", idList.Count, queued);
                if (skipped.Count > 0)
                {
                    detail += string.Format("；跳过 {0} 台：{1}{2}",
                        skipped.Count,
                        string.Join("、", skipped.Take(5).ToArray()),
                        skipped.Count > 5 ? " 等" : "");
                }

                WriteLog(db, userId, userName, "批量下发到屏", detail);

                if (queued == 0)
                {
                    return OpResult.Fail("没有可下发的设备：" + string.Join("、", skipped.Take(5).ToArray()));
                }

                string message = string.Format("已把 {0} 台设备加入下发队列，后台每 5 秒推送一批", queued);
                if (skipped.Count > 0) message += string.Format("；{0} 台被跳过（停用或未配 IP）", skipped.Count);

                return OpResult.Ok(message);
            }
        }

        /// <summary>
        /// 批量启用 / 停用。
        ///
        /// 停用会把该设备"还没发出去"的指令一并作废——否则补发定时器会继续往
        /// 一台已停用的屏上写参数，现场看到的是一台"说不通"的设备莫名被改了值。
        /// </summary>
        public OpResult BatchSetStatus(int[] ids, int status, int userId, string userName)
        {
            if (ids == null || ids.Length == 0) return OpResult.Fail("请先勾选设备");

            var idList = ids.Where(x => x > 0).Distinct().ToList();
            if (idList.Count == 0) return OpResult.Fail("请先勾选设备");
            if (idList.Count > 500) return OpResult.Fail("一次最多操作 500 台，请分批处理");

            bool enable = status == 1;
            int changed = 0;

            using (var db = new WsdDbContext())
            {
                var devices = db.MON_Device.Where(d => idList.Contains(d.Id)).ToList();

                foreach (var device in devices)
                {
                    int target = enable ? 1 : 0;
                    if (device.Status == target) continue;

                    device.Status = target;
                    device.UpdateTime = DateTime.Now;
                    device.UpdateUserId = userId;
                    changed++;

                    if (!enable)
                    {
                        var pending = db.MON_Command
                                        .Where(c => c.DeviceId == device.Id && c.Status == WsdConst.CmdPending)
                                        .ToList();
                        foreach (var cmd in pending)
                        {
                            cmd.Status = WsdConst.CmdFailed;
                            cmd.AckTime = DateTime.Now;
                            cmd.AckMessage = "设备已停用，指令作废";
                        }
                    }
                }

                db.SaveChanges();

                WriteLog(db, userId, userName, enable ? "批量启用设备" : "批量停用设备",
                    string.Format("勾选 {0} 台，实际变更 {1} 台", idList.Count, changed));

                return OpResult.Ok(string.Format("已{0} {1} 台设备", enable ? "启用" : "停用", changed));
            }
        }

        /// <summary>批量新增：编号前缀 + 起止序号，扩线时一次建几十上百台。</summary>
        public OpResult BatchCreate(DeviceBatchModel model, int userId, string userName)
        {
            if (model == null) return OpResult.Fail("提交的数据为空，请刷新页面重试");
            if (model.Count <= 0 || model.Count > 200) return OpResult.Fail("一次最多新增 200 台");
            if (model.StartNo < 0) return OpResult.Fail("起始序号不能为负");
            if (model.IntervalMinutes < 1 || model.IntervalMinutes > 60) return OpResult.Fail("采集间隔必须在 1~60 分钟之间");

            if (model.TempDown.HasValue && model.TempUp.HasValue && model.TempDown >= model.TempUp)
            {
                return OpResult.Fail("温度下限必须小于上限");
            }
            if (model.HumiDown.HasValue && model.HumiUp.HasValue && model.HumiDown >= model.HumiUp)
            {
                return OpResult.Fail("湿度下限必须小于上限");
            }

            int created = 0, skipped = 0;

            using (var db = new WsdDbContext())
            {
                var repo = new DeviceRepository(db);
                var allNos = new HashSet<string>(repo.GetAllDevices().Select(d => d.DeviceNo));
                var createdList = new List<MON_Device>();

                // 批量建的设备统一挂默认型号（第一个启用的），这样它们也有指标行可配阈值
                int? defaultModelId = db.MON_DeviceModel
                                        .Where(m => m.Status == 1)
                                        .OrderBy(m => m.Id)
                                        .Select(m => (int?)m.Id)
                                        .FirstOrDefault();

                for (int i = 0; i < model.Count; i++)
                {
                    string no = (model.Prefix ?? "") + (model.StartNo + i);
                    if (allNos.Contains(no))
                    {
                        skipped++;
                        continue;
                    }

                    var entity = new MON_Device
                    {
                        DeviceNo = no,
                        DeviceName = (string.IsNullOrWhiteSpace(model.NamePrefix) ? "温湿度屏" : model.NamePrefix) + no,
                        AreaId = model.AreaId,
                        ModelId = defaultModelId,
                        TempUp = model.TempUp,
                        TempDown = model.TempDown,
                        HumiUp = model.HumiUp,
                        HumiDown = model.HumiDown,
                        TempOffset = 0,
                        HumiOffset = 0,
                        // 协议与端口统一的，从站地址按序号递增（Modbus 总线上必须唯一）；
                        // IP 留空，批量建完到列表里逐台补（或现场用规划表导入）
                        Protocol = model.Protocol == WsdConst.ProtocolAa55
                            ? WsdConst.ProtocolAa55
                            : (model.Protocol == WsdConst.ProtocolModbusRtu ? WsdConst.ProtocolModbusRtu : WsdConst.ProtocolModbus),
                        Port = model.Port <= 0 ? 8000 : model.Port,
                        SlaveId = model.StartNo + i,
                        // 批量建的是"还不知道怎么接"的设备，默认按屏主动上报；
                        // 现场确认为轮询后，在设备页勾上即可，EF 插入时这列不能留 0
                        UplinkMode = WsdConst.UplinkReport,
                        IntervalMinutes = model.IntervalMinutes,
                        AlarmEnabled = 1,
                        Status = 1,
                        CreateTime = DateTime.Now,
                        CreateUserId = userId
                    };

                    repo.SaveDevice(entity);
                    createdList.Add(entity);
                    allNos.Add(no);
                    created++;
                }

                repo.SaveChanges();

                // 只建指标行，不生成下发指令：
                // 下发是显式动作（设备列表的「下发到屏」），批量建档不该顺手改 100 台现场设备。
                foreach (var device in createdList)
                {
                    InitDeviceMetrics(db, device, defaultModelId);
                }
                db.SaveChanges();

                WriteLog(db, userId, userName, "批量新增设备",
                    string.Format("前缀 {0}，序号 {1}~{2}，成功 {3} 台，跳过 {4} 台", model.Prefix, model.StartNo, model.StartNo + model.Count - 1, created, skipped));

                return OpResult.Ok(string.Format("已新增 {0} 台，跳过 {1} 台（编号已存在）", created, skipped));
            }
        }

        #region 区域

        public OpResult SaveArea(AreaView model, int userId, string userName)
        {
            if (model == null) return OpResult.Fail("提交的数据为空，请刷新页面重试");
            if (string.IsNullOrWhiteSpace(model.AreaName)) return OpResult.Fail("区域名称不能为空");

            using (var db = new WsdDbContext())
            {
                var repo = new DeviceRepository(db);
                MON_Area entity;
                bool isNew = model.Id <= 0;

                if (isNew)
                {
                    entity = new MON_Area { CreateTime = DateTime.Now, CreateUserId = userId };
                }
                else
                {
                    entity = repo.GetArea(model.Id);
                    if (entity == null) return OpResult.Fail("区域不存在");
                }

                entity.AreaName = model.AreaName.Trim();
                entity.Sort = model.Sort;
                entity.Remark = model.Remark;
                entity.UpdateTime = DateTime.Now;

                repo.SaveArea(entity);
                repo.SaveChanges();

                WriteLog(db, userId, userName, isNew ? "新增区域" : "编辑区域", entity.AreaName);
                return OpResult.Ok(isNew ? "区域已添加" : "区域已保存");
            }
        }

        public OpResult DeleteArea(int id, int userId, string userName)
        {
            using (var db = new WsdDbContext())
            {
                var repo = new DeviceRepository(db);
                var entity = repo.GetArea(id);
                if (entity == null) return OpResult.Fail("区域不存在");

                if (repo.CountDevicesInArea(id) > 0)
                {
                    return OpResult.Fail("该区域下还有设备，请先把设备转到其他区域");
                }

                repo.DeleteArea(entity);
                repo.SaveChanges();
                WriteLog(db, userId, userName, "删除区域", entity.AreaName);
                return OpResult.Ok("区域已删除");
            }
        }

        #endregion

        /// <summary>立刻读一次（设备管理页的"读取一次"，用于联调轮询链路）。</summary>
        public PollReadResult PollOnce(int deviceId)
        {
            return new PollingAppService().PollOnce(deviceId);
        }

        /// <summary>测试设备 TCP 端口是否可达（设备管理页的"测试连接"）。</summary>
        public OpResult TestConnection(string ip, int port)
        {
            string message;
            bool ok = DeviceTcpClient.TestConnect(ip, port, out message);
            return ok ? OpResult.Ok(message) : OpResult.Fail(message);
        }

        #region 内部

        /// <summary>校验设备入参。返回空列表表示通过。</summary>
        private static List<string> Validate(DeviceEditModel model)
        {
            var errors = new List<string>();
            if (model == null)
            {
                errors.Add("提交的数据为空，请刷新页面重试");
                return errors;
            }

            if (string.IsNullOrWhiteSpace(model.DeviceNo)) errors.Add("设备编号不能为空");
            if (string.IsNullOrWhiteSpace(model.DeviceName)) errors.Add("设备名称不能为空");

            if (model.IntervalMinutes < 1 || model.IntervalMinutes > 60)
            {
                errors.Add("采集间隔必须在 1~60 分钟之间（要求数据密度 ≤1 小时）");
            }

            if (model.TempDown.HasValue && model.TempUp.HasValue && model.TempDown >= model.TempUp)
            {
                errors.Add("温度下限必须小于温度上限");
            }
            if (model.HumiDown.HasValue && model.HumiUp.HasValue && model.HumiDown >= model.HumiUp)
            {
                errors.Add("湿度下限必须小于湿度上限");
            }
            if (model.TempDown.HasValue && (model.TempDown < -40 || model.TempDown > 120)) errors.Add("温度下限超出 -40~120 的合理范围");
            if (model.TempUp.HasValue && (model.TempUp < -40 || model.TempUp > 120)) errors.Add("温度上限超出 -40~120 的合理范围");
            if (model.HumiDown.HasValue && (model.HumiDown < 0 || model.HumiDown > 100)) errors.Add("湿度下限应在 0~100 之间");
            if (model.HumiUp.HasValue && (model.HumiUp < 0 || model.HumiUp > 100)) errors.Add("湿度上限应在 0~100 之间");

            if (model.TempOffset < -99.9m || model.TempOffset > 99.9m) errors.Add("温度补偿值应在 -99.9~99.9 之间");
            if (model.HumiOffset < -99.9m || model.HumiOffset > 99.9m) errors.Add("湿度补偿值应在 -99.9~99.9 之间");


            if (model.Port <= 0 || model.Port > 65535) errors.Add("设备端口应在 1~65535 之间（现场 LED 屏通常 8000）");
            if (model.SlaveId < 0 || model.SlaveId > 255) errors.Add("Modbus 从站地址应在 0~255 之间");

            if ((model.UplinkMode == WsdConst.UplinkPoll || model.UplinkMode == WsdConst.UplinkBoth)
                && string.IsNullOrWhiteSpace(model.IpAddress))
            {
                errors.Add("选了「平台轮询」就必须填设备 IP（平台要靠它去读数据）");
            }

            if (!string.IsNullOrWhiteSpace(model.IpAddress))
            {
                System.Net.IPAddress parsed;
                if (!System.Net.IPAddress.TryParse(model.IpAddress.Trim(), out parsed))
                {
                    errors.Add("设备 IP 格式不正确，例如 192.168.1.101");
                }
            }

            return errors;
        }

        /// <summary>
        /// 生成一条阈值 + 补偿的下发指令。
        ///
        /// 载荷由 DownlinkPayloadBuilder 统一生成，两种协议各自成型：
        ///   AA55   → 26 字节帧（一次写完温度/湿度/噪音三组参数）
        ///   Modbus → 有序寄存器写（29 号写保护在前，再写参数）
        /// 现场无论是平台直连下发，还是网关来取，都用这一份载荷，不会再算第二遍。
        /// </summary>
        public static void EnqueueThreshold(WsdDbContext db, MON_Device device)
        {
            var cmdRepo = new CmdRepository(db);
            cmdRepo.SupersedeOld(device.Id, WsdConst.CmdThreshold);

            cmdRepo.Add(new MON_Command
            {
                DeviceId = device.Id,
                DeviceNo = device.DeviceNo,
                CmdType = WsdConst.CmdThreshold,
                Payload = DownlinkPayloadBuilder.BuildPayload(device),
                Status = WsdConst.CmdPending,
                CreateTime = DateTime.Now
            });
        }

        /// <summary>
        /// 记一条操作日志并**立刻落库**。
        ///
        /// 这里必须自己 SaveChanges：AddOperLog 只是把实体挂到上下文上，
        /// 而各调用点大多在它之前就 SaveChanges 过了（例如"只改名称"这种
        /// 参数没变化的保存根本不会再存一次），后来又会随 using 一起释放——
        /// 结果就是"改了名称但操作日志里查不到"，出事时完全没有痕迹可翻。
        /// </summary>
        private static void WriteLog(WsdDbContext db, int userId, string userName, string action, string detail)
        {
            new SysRepository(db).AddOperLog(new Wsd.Domain.Entitys.System.SYS_OperLog
            {
                UserId = userId,
                UserName = userName,
                Module = "设备管理",
                Action = action,
                Detail = detail,
                CreateTime = DateTime.Now
            });

            db.SaveChanges();
        }

        #endregion
    }
}
