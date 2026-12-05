using System;
using System.Collections.Generic;
using System.Linq;
using Wsd.AppService.Settings;
using Wsd.Common.Const;
using Wsd.Common.DtoModel;
using Wsd.Common.Helper;
using Wsd.Common.Result;
using Wsd.Domain.Entitys.Monitor;
using Wsd.Infrastructure.DBUtility;
using Wsd.Infrastructure.Repositories;

namespace Wsd.AppService.AppServices
{
    /// <summary>
    /// 监测业务：数据接入、看板、历史查询。
    ///
    /// 接入这一段是整个系统的核心，处理顺序为：
    ///   解析 → 归组 → 补偿 → 判定超限 → 覆盖实时值 → 节流写历史 → 维护报警
    /// 其中「节流」保证历史数据密度不超过设备设定的采集间隔（上限 60 分钟）。
    /// </summary>
    public class MonitorAppService
    {
        #region 数据接入

        /// <summary>
        /// 处理一包上报数据。抛异常表示服务端故障（调用方应返回 0xFF / 503），
        /// 单条数据的问题只计入 Ignored，不影响整包。
        /// </summary>
        /// <param name="markOnline">
        /// 是否刷新"设备最后在线时间"。默认 true（真上报、定时轮询都算）。
        /// 页面上的「读一次」传 false —— 那是人工诊断动作，不该把一台离线设备刷成在线，
        /// 尤其上报型设备：平台能连上它的网口，不代表它正在往平台上报数据。
        /// </param>
        public IngestResult Ingest(List<SensorItem> items, bool markOnline = true)
        {
            var result = new IngestResult();
            if (items == null || items.Count == 0) return result;

            var settings = SettingsProvider.Current;
            var now = DateTime.Now;

            // ---------- 1. 按设备归组 ----------
            var groups = new Dictionary<string, DeviceSample>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in items)
            {
                if (item == null) continue;

                string bn = (item.BN ?? string.Empty).Trim();
                if (bn.Length == 0)
                {
                    result.Ignored++;
                    result.AddDetail("报文缺少 BN");
                    continue;
                }

                string dt = (item.DT ?? string.Empty).Trim();
                int metric = MapMetric(dt);
                if (metric == 0)
                {
                    result.Ignored++;
                    result.AddDetail(string.Format("BN={0} 的 DT={1} 不是温度(3)/湿度(4)，已忽略", bn, dt));
                    continue;
                }

                if (!item.V.HasValue)
                {
                    result.Ignored++;
                    result.AddDetail(string.Format("BN={0} 数值 V 缺失或不是有效数字", bn));
                    continue;
                }

                DeviceSample sample;
                if (!groups.TryGetValue(bn, out sample))
                {
                    sample = new DeviceSample { DeviceNo = bn };
                    groups[bn] = sample;
                }

                decimal value = ValueHelper.Round1(item.V.Value);
                DateTime collectTime = ValueHelper.ToDateTime(item.T) ?? now;

                if (metric == WsdConst.MetricTemp)
                {
                    sample.TempRaw = value;
                    sample.CollectTime = collectTime;
                }
                else
                {
                    sample.HumiRaw = value;
                    if (!sample.TempRaw.HasValue) sample.CollectTime = collectTime;
                }

                result.Accepted++;
            }

            if (groups.Count == 0) return result;
            result.DeviceCount = groups.Count;

            // ---------- 2. 落库 ----------
            PersistSamples(groups, settings, now, result, markOnline);

            return result;
        }

        /// <summary>
        /// 把分组后的采样落库：建档 → 预取 → 逐台处理 → 提交。
        ///
        /// 单独拆出来是因为 Ingest 前半段在"解析报文"，后半段在"写库"，
        /// 两件事混在一个 150 行的方法里，出错时很难一眼看出是解析问题还是库问题。
        /// </summary>
        private void PersistSamples(Dictionary<string, DeviceSample> groups, PlatformSettings settings,
                                    DateTime now, IngestResult result, bool markOnline)
        {

            using (var db = new WsdDbContext())
            {
                var deviceRepo = new DeviceRepository(db);
                var dataRepo = new DataRepository(db);
                var alarmRepo = new AlarmRepository(db);

                var deviceMap = new Dictionary<string, MON_Device>(StringComparer.OrdinalIgnoreCase);
                foreach (var device in deviceRepo.GetAllDevices())
                {
                    deviceMap[device.DeviceNo] = device;
                }

                // 未登记的设备：按参数决定自动建档还是丢弃
                foreach (var no in groups.Keys.ToList())
                {
                    if (deviceMap.ContainsKey(no)) continue;

                    if (!settings.AutoRegisterDevice)
                    {
                        result.Ignored++;
                        result.AddDetail(string.Format("设备编号 {0} 未登记，已丢弃", no));
                        groups.Remove(no);
                        continue;
                    }

                    var device = new MON_Device
                    {
                        DeviceNo = no,
                        DeviceName = "监测点" + no,
                        UplinkMode = WsdConst.UplinkReport,   // 能上报过来的设备，数据来源就是"主动上报"
                        IntervalMinutes = settings.DefaultIntervalMinutes,
                        AlarmEnabled = 1,
                        Status = 1,
                        CreateTime = now,
                        LastOnlineTime = now,
                        Remark = "首次上报自动建档，请在设备管理中补全名称与阈值"
                    };
                    deviceRepo.SaveDevice(device);
                    deviceMap[no] = device;
                }

                deviceRepo.SaveChanges();   // 新设备在这里拿到自增 Id

                var ids = groups.Keys.Where(deviceMap.ContainsKey).Select(k => deviceMap[k].Id).Distinct().ToList();
                if (ids.Count == 0) return;

                // ---------- 3. 批量预取，避免每台设备各查一遍 ----------
                var realtimeMap = dataRepo.GetRealtimeBatch(ids).ToDictionary(r => r.DeviceId);
                var lastCollectMap = dataRepo.GetLastCollectTimes(ids);
                var activeAlarms = alarmRepo.GetActiveBatch(ids);
                var latestAlarms = alarmRepo.GetLatestBatch(ids, now.AddMinutes(-Math.Max(settings.AlarmSuppressMinutes, 1)));

                foreach (var pair in groups)
                {
                    MON_Device device;
                    if (!deviceMap.TryGetValue(pair.Key, out device)) continue;

                    try
                    {
                        int historyRows = ProcessSample(db, device, pair.Value, realtimeMap, lastCollectMap,
                            activeAlarms, latestAlarms, settings, now, markOnline);
                        result.HistoryRows += historyRows;
                    }
                    catch (Exception ex)
                    {
                        // 单台设备出错不拖垮整包（比如某条历史数据超长）
                        LogHelper.Error("处理设备 " + pair.Key + " 上报数据失败", ex);
                        result.Ignored++;
                        result.AddDetail("设备 " + pair.Key + " 处理异常：" + ex.Message);
                    }
                }

                db.SaveChanges();
                result.AlarmCreated = latestAlarms.Count(a => a.Id == 0 && a.Status == WsdConst.AlarmStatusPending);
            }
        }

        /// <summary>
        /// 处理一台设备的一次采样。
        /// 返回值：本次是否写入了一条历史数据（0/1）。
        /// </summary>
        private static int ProcessSample(
            WsdDbContext db,
            MON_Device device,
            DeviceSample sample,
            Dictionary<int, MON_RealTime> realtimeMap,
            Dictionary<int, DateTime> lastCollectMap,
            List<MON_Alarm> activeAlarms,
            List<MON_Alarm> latestAlarms,
            PlatformSettings settings,
            DateTime now,
            bool markOnline)
        {
            bool enabled = device.Status == 1 && device.AlarmEnabled == 1;

            // ---------- 补偿：设备端已补偿过就不再重复加 ----------
            decimal? tempValue = null;
            decimal? humiValue = null;

            if (sample.TempRaw.HasValue)
            {
                // 屏固件自己把补偿加到读数里（Uart.c 的 value += offsets），平台不再重复补算；
                // 早期"平台端/设备端"选项已下线，见 DeviceAppService.Save 的说明
                tempValue = ValueHelper.Round1(sample.TempRaw.Value);
            }
            if (sample.HumiRaw.HasValue)
            {
                humiValue = ValueHelper.Round1(sample.HumiRaw.Value);
            }

            // ---------- 实时值：没有上报的指标保留上一次的值 ----------
            MON_RealTime rt;
            if (!realtimeMap.TryGetValue(device.Id, out rt) || rt == null)
            {
                rt = new MON_RealTime { DeviceId = device.Id };
                db.MON_RealTime.Add(rt);
                realtimeMap[device.Id] = rt;
            }

            if (tempValue.HasValue)
            {
                rt.TempRaw = sample.TempRaw;
                rt.TempValue = tempValue;
            }
            if (humiValue.HasValue)
            {
                rt.HumiRaw = sample.HumiRaw;
                rt.HumiValue = humiValue;
            }
            rt.CollectTime = sample.CollectTime;
            rt.UpdateTime = now;

            // ---------- 超限判定（用补偿后的最终值） ----------
            // out 参数先初始化：下面用了 && 短路，enabled=false 时不会赋值
            int tempAlarmType = 0;
            int humiAlarmType = 0;
            bool tempOut = enabled && IsOutOfRange(rt.TempValue, device.TempUp, device.TempDown, out tempAlarmType);
            bool humiOut = enabled && IsOutOfRange(rt.HumiValue, device.HumiUp, device.HumiDown, out humiAlarmType);

            rt.TempAlarm = tempOut ? 1 : 0;
            rt.HumiAlarm = humiOut ? 1 : 0;

            // ---------- 报警状态机 ----------
            decimal tempLimit = tempAlarmType == WsdConst.AlarmTypeLower ? (device.TempDown ?? 0) : (device.TempUp ?? 0);
            decimal humiLimit = humiAlarmType == WsdConst.AlarmTypeLower ? (device.HumiDown ?? 0) : (device.HumiUp ?? 0);

            EvaluateAlarm(db, device, WsdConst.MetricTemp, rt.TempValue, tempOut, tempAlarmType, tempLimit,
                now, settings.AlarmSuppressMinutes, activeAlarms, latestAlarms);

            EvaluateAlarm(db, device, WsdConst.MetricHumi, rt.HumiValue, humiOut, humiAlarmType, humiLimit,
                now, settings.AlarmSuppressMinutes, activeAlarms, latestAlarms);

            // ---------- 历史：按采集间隔节流 ----------
            DateTime last;
            int interval = device.IntervalMinutes;
            if (interval < 1) interval = 1;
            if (interval > 60) interval = 60;

            bool due = !lastCollectMap.TryGetValue(device.Id, out last)
                       || (sample.CollectTime - last).TotalMinutes >= interval;

            int historyRows = 0;
            if (due)
            {
                db.MON_Data.Add(new MON_Data
                {
                    DeviceId = device.Id,
                    DeviceNo = device.DeviceNo,
                    TempRaw = tempValue.HasValue ? sample.TempRaw : rt.TempRaw,
                    HumiRaw = humiValue.HasValue ? sample.HumiRaw : rt.HumiRaw,
                    TempValue = rt.TempValue,
                    HumiValue = rt.HumiValue,
                    // 上报值已含屏端补偿，历史表里记 0 表示"平台没有额外加"
                    TempOffset = 0m,
                    HumiOffset = 0m,
                    CollectTime = sample.CollectTime,
                    DataDate = sample.CollectTime.Date,
                    IsAlarm = (rt.TempAlarm == 1 || rt.HumiAlarm == 1) ? 1 : 0,
                    CreateTime = now
                });
                lastCollectMap[device.Id] = sample.CollectTime;
                historyRows = 1;
            }

            // 在线状态用服务器收到的时间，避免设备时钟不准导致永远"离线"。
            // 手动「读一次」不算——见 Ingest 的 markOnline 说明
            if (markOnline) device.LastOnlineTime = now;

            return historyRows;
        }

        /// <summary>
        /// 单指标报警状态机。规则：
        /// 1. 持续超限只维护一条记录，更新最后时间与极值，不刷屏
        /// 2. 回到范围内自动填恢复时间（报警仍然"待处理"，要人确认）
        /// 3. 抑制窗口内反复横跳，重开原记录而不是新建
        /// 4. 方向翻转（先超上限又掉到下限）视为新报警
        /// </summary>
        private static void EvaluateAlarm(
            WsdDbContext db,
            MON_Device device,
            int metric,
            decimal? value,
            bool isOut,
            int alarmType,
            decimal limit,
            DateTime now,
            int suppressMinutes,
            List<MON_Alarm> activeAlarms,
            List<MON_Alarm> latestAlarms)
        {
            if (!value.HasValue)
            {
                // 这个指标这次没有数据，不改报警状态
                return;
            }

            var active = activeAlarms.FirstOrDefault(a => a.DeviceId == device.Id && a.MetricType == metric);

            if (isOut)
            {
                decimal level = GetLevel(limit, value.Value, alarmType);

                if (active == null)
                {
                    var recent = latestAlarms
                        .Where(a => a.DeviceId == device.Id && a.MetricType == metric
                                    && a.AlarmType == alarmType && a.RecoverTime.HasValue)
                        .OrderByDescending(a => a.Id)
                        .FirstOrDefault();

                    if (recent != null && recent.RecoverTime.Value >= now.AddMinutes(-suppressMinutes))
                    {
                        // 抑制窗口内又超限：把原记录重新打开，避免一条抖动产生一串报警
                        recent.RecoverTime = null;
                        recent.RecoverValue = null;
                        recent.LastTime = now;
                        recent.Status = WsdConst.AlarmStatusPending;
                        recent.PeakValue = alarmType == WsdConst.AlarmTypeUpper
                            ? Math.Max(recent.PeakValue ?? value.Value, value.Value)
                            : Math.Min(recent.PeakValue ?? value.Value, value.Value);
                        activeAlarms.Add(recent);
                        return;
                    }

                    var alarm = new MON_Alarm
                    {
                        DeviceId = device.Id,
                        DeviceNo = device.DeviceNo,
                        DeviceName = device.DeviceName,
                        MetricType = metric,
                        AlarmType = alarmType,
                        Level = (int)level,
                        TriggerValue = value.Value,
                        LimitValue = limit,
                        AlarmTime = now,
                        LastTime = now,
                        PeakValue = value.Value,
                        Status = WsdConst.AlarmStatusPending
                    };
                    db.MON_Alarm.Add(alarm);
                    activeAlarms.Add(alarm);
                    latestAlarms.Insert(0, alarm);
                    return;
                }

                if (active.AlarmType != alarmType)
                {
                    // 方向翻转：旧的先恢复，再开一条新的
                    active.RecoverTime = now;
                    active.RecoverValue = value.Value;
                    active.LastTime = now;
                    activeAlarms.Remove(active);

                    var alarm = new MON_Alarm
                    {
                        DeviceId = device.Id,
                        DeviceNo = device.DeviceNo,
                        DeviceName = device.DeviceName,
                        MetricType = metric,
                        AlarmType = alarmType,
                        Level = (int)level,
                        TriggerValue = value.Value,
                        LimitValue = limit,
                        AlarmTime = now,
                        LastTime = now,
                        PeakValue = value.Value,
                        Status = WsdConst.AlarmStatusPending
                    };
                    db.MON_Alarm.Add(alarm);
                    activeAlarms.Add(alarm);
                    latestAlarms.Insert(0, alarm);
                    return;
                }

                // 同方向持续超限：更新最后时间与极值
                active.LastTime = now;
                active.PeakValue = alarmType == WsdConst.AlarmTypeUpper
                    ? Math.Max(active.PeakValue ?? value.Value, value.Value)
                    : Math.Min(active.PeakValue ?? value.Value, value.Value);

                // 恶化到严重级别时升级（只升不降，避免级别反复跳）
                if (level > active.Level) active.Level = (int)level;
                return;
            }

            if (active != null)
            {
                active.RecoverTime = now;
                active.RecoverValue = value.Value;
                active.LastTime = now;
                activeAlarms.Remove(active);
            }
        }

        /// <summary>
        /// 超出量达到限值 20% 记「严重」，否则「警告」。
        /// 限值接近 0 时用 1 做分母，避免除零把 0.1℃ 的偏差算成严重。
        /// </summary>
        private static decimal GetLevel(decimal limit, decimal value, int alarmType)
        {
            decimal span = Math.Abs(limit);
            if (span < 1m) span = 1m;

            decimal exceed = alarmType == WsdConst.AlarmTypeLower ? limit - value : value - limit;
            return exceed / span >= 0.2m ? WsdConst.AlarmLevelSevere : WsdConst.AlarmLevelWarning;
        }

        private static bool IsOutOfRange(decimal? value, decimal? up, decimal? down, out int alarmType)
        {
            alarmType = 0;
            if (!value.HasValue) return false;

            if (up.HasValue && value.Value > up.Value)
            {
                alarmType = WsdConst.AlarmTypeUpper;
                return true;
            }
            if (down.HasValue && value.Value < down.Value)
            {
                alarmType = WsdConst.AlarmTypeLower;
                return true;
            }
            return false;
        }

        private static int MapMetric(string dt)
        {
            if (string.IsNullOrWhiteSpace(dt)) return 0;
            dt = dt.Trim();

            if (dt == WsdConst.DtTemp || dt.Equals("temp", StringComparison.OrdinalIgnoreCase) || dt == "1") return WsdConst.MetricTemp;
            if (dt == WsdConst.DtHumi || dt.Equals("humi", StringComparison.OrdinalIgnoreCase) || dt == "2") return WsdConst.MetricHumi;
            return 0;
        }

        private class DeviceSample
        {
            public string DeviceNo { get; set; }

            public decimal? TempRaw { get; set; }

            public decimal? HumiRaw { get; set; }

            public DateTime CollectTime { get; set; }
        }

        #endregion

        #region 看板

        public OverviewStatView GetOverview(int offlineMinutes)
        {
            using (var db = new WsdDbContext())
            {
                var deviceRepo = new DeviceRepository(db);

                var rows = deviceRepo.QueryRealtimeRows(offlineMinutes);

                var today = DateTime.Today;

                var stat = new OverviewStatView
                {
                    DeviceTotal = rows.Count,
                    DeviceOnline = rows.Count(r => r.OnlineStatus == 1),
                    DataToday = db.MON_Data.Count(d => d.CollectTime >= today),
                    DataTotal = db.MON_Data.LongCount()
                };
                stat.DeviceOffline = stat.DeviceTotal - stat.DeviceOnline;

                return stat;
            }
        }

        /// <summary>看板卡片。超限按设备当前限值实时算，只用于卡片上的数值强调。</summary>
        public List<DeviceRealtimeView> GetRealtimeCards(int offlineMinutes)
        {
            using (var db = new WsdDbContext())
            {
                var rows = new DeviceRepository(db).QueryRealtimeRows(offlineMinutes);

                var cards = new List<DeviceRealtimeView>();

                foreach (var row in rows)
                {
                    var card = new DeviceRealtimeView
                    {
                        DeviceId = row.DeviceId,
                        DeviceNo = row.DeviceNo,
                        DeviceName = row.DeviceName,
                        AreaName = row.AreaName,
                        OnlineStatus = row.OnlineStatus,
                        CollectTime = row.CollectTime
                    };

                    card.Items.Add(BuildMetric(WsdConst.MetricTemp, row.TempValue, row.TempUp, row.TempDown));
                    card.Items.Add(BuildMetric(WsdConst.MetricHumi, row.HumiValue, row.HumiUp, row.HumiDown));
                    cards.Add(card);
                }

                return cards;
            }
        }

        /// <summary>
        /// 看板卡片上的一个指标。只带"值 + 上下限 + 单位"，不带任何报警标记：
        /// 报警是屏的事，平台看板不标红、不弹窗（超限判定只保留 Ingest 里那一条，用于留痕）。
        /// </summary>
        private static MetricView BuildMetric(int metric, decimal? value, decimal? up, decimal? down)
        {
            return new MetricView
            {
                MetricType = metric,
                TypeName = WsdConst.MetricName(metric),
                Unit = WsdConst.MetricUnit(metric),
                Value = value,
                Up = up,
                Down = down
            };
        }

        /// <summary>实时数据列表页。</summary>
        public List<RealtimeRow> GetRealtimeRows(int offlineMinutes)
        {
            using (var db = new WsdDbContext())
            {
                return new DeviceRepository(db).QueryRealtimeRows(offlineMinutes);
            }
        }

        #endregion

        #region 历史

        public PagedResult<HistoryRow> QueryHistory(HistoryQuery query)
        {
            using (var db = new WsdDbContext())
            {
                return new DataRepository(db).QueryHistory(query);
            }
        }

        /// <summary>历史页顶部的概要（总行数、最早时间），让人对数据规模有数。</summary>
        public Tuple<long, DateTime?> GetHistoryScale()
        {
            using (var db = new WsdDbContext())
            {
                var repo = new DataRepository(db);
                return new Tuple<long, DateTime?>(repo.CountHistory(), repo.GetEarliestHistoryTime());
            }
        }

        #endregion
    }
}
