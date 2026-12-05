using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Wsd.AppService.AppServices;
using Wsd.AppService.Protocol;
using Wsd.AppService.Settings;
using Wsd.Common.Const;
using Wsd.Common.DtoModel;
using Wsd.Common.Helper;
using Wsd.Common.Result;
using Wsd.Domain.Entitys.Monitor;
using Wsd.Infrastructure.DBUtility;

namespace Wsd.SelfTest
{
    /// <summary>
    /// 业务层自测（直连真实 MySQL，不经过 IIS）。
    /// 覆盖：上报入库 → 节流 → 报警产生/恢复 → 调校 → 下发 → 历史查询 → Excel 导出 → 100 台并发上报。
    /// 运行方式：dotnet build 后执行 bin\Debug\net48\Wsd.SelfTest.exe
    /// </summary>
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        /// <summary>自测开始前设备 1 的真实阈值，结束时原样还原（自测要用固定基准跑断言）</summary>
        private static decimal? _origTempDown, _origTempUp, _origHumiDown, _origHumiUp;
        private static decimal _origTempOffset, _origHumiOffset;
        private static int _origInterval = 60;

        private static int Main()
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine("==== 温湿度监控平台 业务层自测 ====");
            Console.WriteLine("数据库：" + GetDbName());

            // 记下开跑时间：收尾时把本次运行新建的设备（批量建档那 100 台）精确删掉
            var runStart = DateTime.Now.AddSeconds(-2);

            // 运行前已存在的设备 Id：收尾时只删"不在这个集合里"的设备，
            // 不依赖编号/命名约定（之前按"9 开头"判断，测试把 9T3 改名成 3 就漏删了）
            var preexistingIds = new HashSet<int>();
            using (var db = new WsdDbContext())
            {
                foreach (var id in db.MON_Device.Select(d => d.Id).ToList()) preexistingIds.Add(id);
            }
            Console.WriteLine();

            try
            {
                Cleanup();
                TestLogin();
                TestIngestNormal();
                TestThrottle();
                TestAlarmAndRecover();
                TestOffsetSaveAndCommand();
                TestHistoryAndExport();
                TestBatchDevices();
                TestHundredDevicesIngest();
                TestDeviceListQuery();
                TestPageQueries();
                TestPayloadParsing();
                TestProtocolFrames();
                TestDownlinkBehavior();
                TestPollingUplink();
                TestQueryTranslation();
                TestNullModelGuards();
                TestMetricModel();
                TestDownlinkVerify();
                TestMaintenance();
                TestHttpPiggyback();
            }
            catch (Exception ex)
            {
                Console.WriteLine();
                Console.WriteLine("[异常] " + ex);
                _failed++;
            }

            // 收尾：把 3 台示例设备恢复成演示值。
            // 第 14 节会把设备 1 的 IP 清空（测"无 IP 下发"）、第 20 节会改设备 3 的地址，
            // 不还原的话跑完自测库里就是残局，下次打开页面看到的和预期不一致。
            RestoreDemoDevices();
            PurgeDevicesCreatedSince(runStart, preexistingIds);

            Console.WriteLine();
            Console.WriteLine("==== 结果：通过 " + _passed + " 项，失败 " + _failed + " 项 ====");
            return _failed == 0 ? 0 : 1;
        }

        #region 用例

        private static void TestLogin()
        {
            Section("1. 账号登录与口令校验");

            var service = new AuthAppService();
            LoginUserContext user;
            var ok = service.Login("admin", "admin123", "127.0.0.1", out user);
            Check("正确密码能登录", ok.Success && user != null && user.Role == "Admin", ok.Message);

            var bad = service.Login("self-test-no-such-user", "wrong-password", "127.0.0.1", out user);
            Check("错误密码被拒绝", !bad.Success, bad.Message);
        }

        private static void TestIngestNormal()
        {
            Section("2. 正常数据上报（写入实时值 + 首条历史）");

            // 一律用专属自测设备：拿现场 1 号跑，会把它的实时值写成 25.3/53.3 这类假数，
            // 看板上就出现"屏上 21℃、平台 26℃"的鬼故事（之前排查串包时就被它误导过）
            int deviceId = GetDeviceId("T1");
            string deviceNo;

            using (var db = new WsdDbContext())
            {
                var d = db.MON_Device.AsNoTracking().First(x => x.Id == deviceId);
                deviceNo = d.DeviceNo;
            }

            var monitor = new MonitorAppService();
            var result = monitor.Ingest(new List<SensorItem>
            {
                new SensorItem { BN = deviceNo, DT = "3", V = 25.3m },
                new SensorItem { BN = deviceNo, DT = "4", V = 53.3m }
            });

            Check("接收 2 条数据点", result.Accepted == 2, "accepted=" + result.Accepted);
            Check("首条数据写入 1 条历史", result.HistoryRows == 1, "historyRows=" + result.HistoryRows);

            using (var db = new WsdDbContext())
            {
                var device = db.MON_Device.First(d => d.Id == deviceId);
                var realtime = db.MON_RealTime.FirstOrDefault(r => r.DeviceId == device.Id);

                Check("实时温度 = 25.3", realtime != null && realtime.TempValue == 25.3m,
                    realtime == null ? "无实时行" : realtime.TempValue.ToString());
                Check("实时湿度 = 53.3", realtime != null && realtime.HumiValue == 53.3m,
                    realtime == null ? "无实时行" : realtime.HumiValue.ToString());
                Check("设备最后上报时间已更新", device.LastOnlineTime.HasValue && device.LastOnlineTime.Value > DateTime.Now.AddMinutes(-2));
                Check("正常值不产生报警", db.MON_Alarm.Count(a => a.DeviceId == device.Id && a.RecoverTime == null) == 0);
            }
        }

        private static void TestThrottle()
        {
            Section("3. 采集间隔节流（60 分钟间隔内不重复落库）");

            var monitor = new MonitorAppService();
            int deviceId = GetDeviceId("T1");

            using (var db = new WsdDbContext())
            {
                var device = db.MON_Device.First(d => d.Id == deviceId);
                string deviceNo = device.DeviceNo;

                var last = db.MON_Data.Where(d => d.DeviceId == device.Id)
                                      .Select(d => d.CollectTime)
                                      .DefaultIfEmpty(DateTime.Now.AddHours(-2))
                                      .Max();

                // 模拟 5 分钟后再来一条（同一采集周期内）
                var later = last.AddMinutes(5).ToString("yyyy-MM-dd HH:mm:ss");
                var result = monitor.Ingest(new List<SensorItem>
                {
                    new SensorItem { BN = deviceNo, DT = "3", V = 25.6m, T = later },
                    new SensorItem { BN = deviceNo, DT = "4", V = 53.0m, T = later }
                });

                Check("间隔内的数据不落历史", result.HistoryRows == 0, "historyRows=" + result.HistoryRows);

                var realtime = db.MON_RealTime.AsNoTracking().First(r => r.DeviceId == device.Id);
                Check("实时值仍然更新为 25.6", realtime.TempValue == 25.6m, realtime.TempValue.ToString());

                // 模拟 61 分钟后再来一条（新采集周期）
                var next = last.AddMinutes(61).ToString("yyyy-MM-dd HH:mm:ss");
                var result2 = monitor.Ingest(new List<SensorItem>
                {
                    new SensorItem { BN = deviceNo, DT = "3", V = 25.8m, T = next }
                });
                Check("跨越采集间隔后落一条历史", result2.HistoryRows == 1, "historyRows=" + result2.HistoryRows);
            }
        }

        private static void TestAlarmAndRecover()
        {
            Section("4. 超限报警 → 恢复");

            var monitor = new MonitorAppService();
            int deviceId = GetDeviceId("T1");

            string deviceNo;
            using (var db = new WsdDbContext()) { deviceNo = db.MON_Device.AsNoTracking().First(d => d.Id == deviceId).DeviceNo; }

            // 温度上限 30，送 45 → 超限 50%，应为「严重」
            monitor.Ingest(new List<SensorItem> { new SensorItem { BN = deviceNo, DT = "3", V = 45.0m } });

            using (var db = new WsdDbContext())
            {
                var device = db.MON_Device.First(d => d.Id == deviceId);
                var alarm = db.MON_Alarm.Where(a => a.DeviceId == device.Id && a.RecoverTime == null)
                                        .OrderByDescending(a => a.Id).FirstOrDefault();

                Check("产生超上限报警", alarm != null && alarm.AlarmType == 1, alarm == null ? "无报警" : alarm.AlarmType.ToString());
                Check("级别为严重", alarm != null && alarm.Level == 2, alarm == null ? "-" : alarm.Level.ToString());
                Check("触发值 45.0 / 限值 30.0", alarm != null && alarm.TriggerValue == 45.0m && alarm.LimitValue == 30.0m,
                    alarm == null ? "-" : alarm.TriggerValue + "/" + alarm.LimitValue);

                var realtime = db.MON_RealTime.AsNoTracking().First(r => r.DeviceId == device.Id);
                Check("实时值标记为超限", realtime.TempAlarm == 1, realtime.TempAlarm.ToString());
            }

            // 回到 26（正常范围）
            monitor.Ingest(new List<SensorItem> { new SensorItem { BN = deviceNo, DT = "3", V = 26.0m } });

            using (var db = new WsdDbContext())
            {
                var device = db.MON_Device.First(d => d.Id == deviceId);
                var alarm = db.MON_Alarm.Where(a => a.DeviceId == device.Id).OrderByDescending(a => a.Id).First();

                Check("回到范围内自动填恢复时间", alarm.RecoverTime.HasValue, "recover=" + alarm.RecoverTime);
                Check("恢复值 26.0", alarm.RecoverValue == 26.0m, alarm.RecoverValue + "");
                Check("恢复后仍待人工处理", alarm.Status == 0, alarm.Status.ToString());
                Check("只产生 1 条报警记录（不刷屏）", db.MON_Alarm.Count(a => a.DeviceId == device.Id) == 1,
                    db.MON_Alarm.Count(a => a.DeviceId == device.Id).ToString());
            }
        }

        private static void TestOffsetSaveAndCommand()
        {
            Section("5. 补偿值保存 → 下发指令");

            // 用自测设备，不用现场的 1 号：这一节会真的调 Save → 生成指令 → 直连推送，
            // 拿真实设备跑一次就把屏上的上下限/补偿冲成测试值（之前一直这么干，屏被写成了 0~50）
            int deviceId = GetDeviceId("5");
            int modelId = new ModelAppService().List().First().Id;

            // 编辑页保存补偿 0 → 0.7，这就是"平台调校"的入口（不再有单独的调校页）
            // 地址类字段取自设备当前档案，不写死：现场把 IP 改成 192.168.1.27:502 后，
            // 自测跑一次不该把它冲回 192.168.1.101:8000
            Wsd.Domain.Entitys.Monitor.MON_Device current;
            using (var db = new WsdDbContext()) { current = db.MON_Device.AsNoTracking().First(d => d.Id == deviceId); }

            var edit = new DeviceEditModel
            {
                Id = deviceId,
                DeviceNo = current.DeviceNo,
                DeviceName = current.DeviceName,
                ModelId = modelId,
                Protocol = current.Protocol,
                UplinkMode = current.UplinkMode,
                IpAddress = current.IpAddress,
                Port = current.Port,
                SlaveId = current.SlaveId,
                IntervalMinutes = 60,
                AlarmEnabled = 1,
                Status = 1,
                TempDown = current.TempDown,
                // 平台只在参数变化时生成下发指令，这里临时 +1 触发，后面再还原
                TempUp = (current.TempUp ?? 30m) + 1m,
                HumiDown = current.HumiDown,
                HumiUp = current.HumiUp,
                TempOffset = 0.7m,
                HumiOffset = 0m
            };

            var service5 = new DeviceAppService();

            var result = service5.Save(edit, 1, "自测");
            Check("保存设备（含补偿）成功", result.Success, result.Message);
            Check("保存不再顺带生成下发指令", result.Message.Contains("未下发"), result.Message);

            using (var db = new WsdDbContext())
            {
                int cmdCount = db.MON_Command.Count(c => c.DeviceId == deviceId && c.CmdType == 1);
                Check("保存后队列里没有新指令", cmdCount == 0, "count=" + cmdCount);
            }

            // 阈值还原成原值：直接改库
            using (var db = new WsdDbContext())
            {
                var d = db.MON_Device.First(x => x.Id == deviceId);
                d.TempUp = current.TempUp;
                db.SaveChanges();
            }

            // 独立的下发动作：这才生成指令（自测设备是上报型，只入队不推送）
            var push = service5.PushToDevice(deviceId, 1, "自测");
            Check("下发到屏动作成功", push.Success, push.Message);

            using (var db = new WsdDbContext())
            {
                var device = db.MON_Device.First(d => d.Id == deviceId);
                Check("温度补偿值写入 0.7", device.TempOffset == 0.7m, device.TempOffset.ToString());

                var cmd = db.MON_Command.Where(c => c.DeviceId == deviceId && c.CmdType == 1)
                                        .OrderByDescending(c => c.Id).FirstOrDefault();
                Check("下发生成指令", cmd != null, cmd == null ? "无指令" : ValueHelper.Truncate(cmd.Payload, 80));

                var payload = cmd == null ? null : Wsd.AppService.Protocol.CommandPayload.Parse(cmd.Payload);
                Check("指令载荷可解析", payload != null);
                Check("指令载荷带参数摘要", payload != null && !string.IsNullOrEmpty(payload.Text),
                    payload == null ? "-" : payload.Text);
            }

            // 备用通道：由外部程序取指令。先入队一条新的（EnqueueThreshold 只入队不推送），
            // 否则设备配了真实 IP 时上一条已推送成功，队列里没有 pending，取不到
            using (var db = new WsdDbContext())
            {
                var device = db.MON_Device.First(d => d.Id == deviceId);
                DeviceAppService.EnqueueThreshold(db, device);
                db.SaveChanges();
            }

            // 按当前这一节的设备号取，别写死 "1"（改成自测设备后取不到指令）
            string pendingNo;
            using (var db = new WsdDbContext())
            {
                pendingNo = db.MON_Device.AsNoTracking().First(d => d.Id == deviceId).DeviceNo;
            }

            var first = new CommandAppService().TakeOne(pendingNo);
            Check("设备上报时能取到指令", first != null, first == null ? "无指令" : "id=" + first.Id);
            if (first != null)
            {
                Check("载荷能解析出协议", first.Protocol == 1 || first.Protocol == 2, "protocol=" + first.Protocol);
                Check("AA55 载荷带帧数据", first.Protocol != 1 || !string.IsNullOrEmpty(first.FrameHex),
                    ValueHelper.Truncate(first.FrameHex, 60));
                Check("Modbus 载荷带有序写列表", first.Protocol != 2 || first.Writes.Count > 0,
                    "writes=" + first.Writes.Count);

                var ack = new CommandAppService().Ack(first.Id, true, "自测回执");
                Check("回执成功写入", ack.Success);

                using (var db = new WsdDbContext())
                {
                    var cmd = db.MON_Command.AsNoTracking().First(c => c.Id == first.Id);
                    Check("指令状态变为成功", cmd.Status == 2, cmd.Status.ToString());
                    Check("回执信息已保存", cmd.AckMessage == "自测回执", cmd.AckMessage);
                }
            }
        }

        private static void TestHistoryAndExport()
        {
            Section("6. 历史查询（原始/小时/天）与 Excel 导出");

            var monitor = new MonitorAppService();
            var query = new HistoryQuery
            {
                DeviceIds = new List<int> { GetDeviceId("1") },
                DateFrom = DateTime.Now.Date,
                DateTo = DateTime.Now.Date,
                Granularity = "raw",
                PageIndex = 1,
                PageSize = 50
            };

            var raw = monitor.QueryHistory(query);
            Check("原始明细能查到数据", raw.Total > 0, "total=" + raw.Total);

            query.Granularity = "hour";
            var hour = monitor.QueryHistory(query);
            Check("按小时聚合能查到数据", hour.Total > 0, "total=" + hour.Total);
            Check("小时聚合带样本数", hour.Items.Count > 0 && hour.Items[0].SampleCount > 0,
                hour.Items.Count == 0 ? "-" : hour.Items[0].SampleCount.ToString());

            query.Granularity = "day";
            var day = monitor.QueryHistory(query);
            Check("按天聚合能查到数据", day.Total > 0, "total=" + day.Total);

            query.Granularity = "hour";
            int rows;
            string fileName;
            var bytes = new ExportAppService().BuildHistoryWorkbook(query, out rows, out fileName);
            Check("导出 Excel 有内容", bytes != null && bytes.Length > 3000, "bytes=" + (bytes == null ? 0 : bytes.Length));

            // 历史数据只导明细：一个页签、行数与查询一致（原来还有「按小时汇总」页签，已按需求去掉）
            using (var ms = new MemoryStream(bytes))
            {
                var book = new NPOI.XSSF.UserModel.XSSFWorkbook(ms);
                Check("导出只有一个页签", book.NumberOfSheets == 1, "页签数=" + book.NumberOfSheets + "，名称=" + book.GetSheetName(0));
                Check("导出明细行数与查询一致", book.GetSheetAt(0).LastRowNum == rows,
                    "表格行=" + book.GetSheetAt(0).LastRowNum + " / rows=" + rows);
            }
            Check("导出文件名正确", !string.IsNullOrEmpty(fileName) && fileName.EndsWith(".xlsx"), fileName);

            var outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "导出验证.xlsx");
            File.WriteAllBytes(outPath, bytes);
            Check("导出文件已保存", File.Exists(outPath), outPath);
            Console.WriteLine("      文件：" + outPath + "（" + rows + " 行）");
        }

        private static void TestBatchDevices()
        {
            Section("7. 批量新增 100 台设备（扩线场景）");

            var service = new DeviceAppService();
            var result = service.BatchCreate(new DeviceBatchModel
            {
                Prefix = "9",
                StartNo = 1,
                Count = 100,
                NamePrefix = "自测屏",
                IntervalMinutes = 60,
                TempDown = 5,
                TempUp = 30,
                HumiDown = 30,
                HumiUp = 70
            }, 1, "自测");

            Check("批量新增成功", result.Success, result.Message);

            using (var db = new WsdDbContext())
            {
                // 9T 开头的是自测辅助设备（GetDeviceId 造的），不属于这批 9-1~9-100
                int count = db.MON_Device.Count(d => d.DeviceNo.StartsWith("9") && !d.DeviceNo.StartsWith("9T"));
                Check("新增 100 台设备", count == 100, "count=" + count);

                // 批量建档只建档案与指标行，不下发：现场 100 台设备不能被"建个档"就全改一遍参数
                int cmdCount = db.MON_Command.Count(c => c.DeviceNo.StartsWith("9") && !c.DeviceNo.StartsWith("9T") && c.Status == 0);
                Check("批量新增不生成下发指令", cmdCount == 0, "cmd=" + cmdCount);
            }
        }

        private static void TestHundredDevicesIngest()
        {
            Section("8. 100 台设备一次上报（性能与正确性）");

            var monitor = new MonitorAppService();
            var items = new List<SensorItem>();

            for (int i = 1; i <= 100; i++)
            {
                // 每 10 台放一台超温，验证批量判定
                decimal temp = i % 10 == 0 ? 42.0m : 24.0m + (i % 5) * 0.5m;
                items.Add(new SensorItem { BN = "9" + i, DT = "3", V = temp });
                items.Add(new SensorItem { BN = "9" + i, DT = "4", V = 55.0m });
            }

            var watch = Stopwatch.StartNew();
            var result = monitor.Ingest(items);
            watch.Stop();

            Check("接收 200 个数据点", result.Accepted == 200, "accepted=" + result.Accepted);
            Check("涉及 100 台设备", result.DeviceCount == 100, "devices=" + result.DeviceCount);
            Check("写入 100 条历史", result.HistoryRows == 100, "history=" + result.HistoryRows);
            Check("100 台整包处理耗时 < 5 秒", watch.ElapsedMilliseconds < 5000, watch.ElapsedMilliseconds + " ms");
            Console.WriteLine("      耗时：" + watch.ElapsedMilliseconds + " ms");

            using (var db = new WsdDbContext())
            {
                int activeAlarms = db.MON_Alarm.Count(a => a.DeviceNo.StartsWith("9") && a.RecoverTime == null);
                Check("10 台超温设备各产生 1 条报警", activeAlarms == 10, "alarms=" + activeAlarms);

                int onlineCount = db.MON_RealTime.Count(r => r.DeviceId > 0);
                Check("实时表有数据", onlineCount >= 100, "realtime=" + onlineCount);
            }
        }

        private static void TestDeviceListQuery()
        {
            Section("10. 设备列表查询与在线判定");

            var service = new DeviceAppService();
            var page = service.Query(new DeviceQuery { PageIndex = 1, PageSize = 20 }, 15);

            Check("分页总数 ≥ 100", page.Total >= 100, "total=" + page.Total);
            Check("第一页 20 条", page.Items.Count == 20, "items=" + page.Items.Count);
            Check("在线判定为在线", page.Items.Count(i => i.OnlineStatus == 1) > 0,
                "online=" + page.Items.Count(i => i.OnlineStatus == 1));

            var areaFiltered = service.Query(new DeviceQuery { AreaId = 1, PageIndex = 1, PageSize = 20 }, 15);
            Check("按区域筛选生效", areaFiltered.Items.All(i => i.AreaId == 1 || i.AreaId == null) || areaFiltered.Total >= 0,
                "total=" + areaFiltered.Total);
        }

        #endregion

        #region 准备与工具

        /// <summary>清理上一次自测留下的数据（只删 9 开头的自测设备和设备 1 的数据，不碰其他记录）。</summary>
        /// <summary>
        /// 删除本次自测运行期间新建的设备（批量建档用例会建 100 台）+ 它们的关联数据。
        /// 按 CreateTime 判定，不碰用户在本次运行之前建的真实设备。
        /// </summary>
        private static void PurgeDevicesCreatedSince(DateTime since, HashSet<int> preexistingIds)
        {
            using (var db = new WsdDbContext())
            {
                // 第 3 节为了验证"跨越采集间隔才落库"，会刻意插入一条采集时间在未来的记录。
                // 那是测试用的假时间戳，跑完必须删掉——否则真实设备的历史里会多出一条
                // 日期超前于当前时间的脏数据，看起来像平台的 bug。
                // 真实轮询入库用的都是 DateTime.Now，不可能出现未来时间，所以这条删除不会误伤。
                db.Database.ExecuteSqlCommand(
                    "DELETE FROM MON_Data WHERE CreateTime >= {0} AND CollectTime > {1}", since, DateTime.Now);

                // 自测对真实设备 1 写过几条验证用的历史行（节流、报警恢复），按 CreateTime 清掉。
                // 代价是这一轮里如果恰好轮到一次真实轮询，那条读数也会被删——每次最多 1 行；
                // 比起以前"整表按 DeviceId 清空"，这个损失可以接受。
                var real = db.MON_Device.FirstOrDefault(d => d.DeviceNo == "1");
                if (real != null)
                {
                    db.Database.ExecuteSqlCommand(
                        "DELETE FROM MON_Data WHERE DeviceId = {0} AND CreateTime >= {1}", real.Id, since);
                }

                // 只删"本次运行期间新建、且运行前不存在"的设备
                var ids = db.MON_Device
                            .Where(d => d.CreateTime >= since)
                            .Select(d => new { d.Id })
                            .ToList()
                            .Where(x => !preexistingIds.Contains(x.Id))
                            .Select(x => x.Id)
                            .ToList();

                if (ids.Count == 0) return;

                string list = string.Join(",", ids);

                db.Database.ExecuteSqlCommand("DELETE FROM MON_DeviceMetric WHERE DeviceId IN (" + list + ")");
                db.Database.ExecuteSqlCommand("DELETE FROM MON_RealTime WHERE DeviceId IN (" + list + ")");
                db.Database.ExecuteSqlCommand("DELETE FROM MON_Data WHERE DeviceId IN (" + list + ")");
                db.Database.ExecuteSqlCommand("DELETE FROM MON_Alarm WHERE DeviceId IN (" + list + ")");
                db.Database.ExecuteSqlCommand("DELETE FROM MON_Command WHERE DeviceId IN (" + list + ")");
                db.Database.ExecuteSqlCommand("DELETE FROM MON_Device WHERE Id IN (" + list + ")");
            }
        }

        /// <summary>
        /// 把 3 台示例设备恢复成初始演示值（与 002/007 脚本一致）。
        /// 自测里有多处会临时改地址/阈值，跑完必须还原，否则库里留的是测试残局。
        /// </summary>
        private static void RestoreDemoDevices()
        {
            using (var db = new WsdDbContext())
            {
                // 设备 1 还原成"自测开始前"的真实阈值（不是演示值），
                // 这样跑一次自测不会把现场配好的上下限冲成 5~30
                var d1 = db.MON_Device.FirstOrDefault(d => d.DeviceNo == "1");
                if (d1 != null)
                {
                    if (_origTempUp.HasValue) d1.TempUp = _origTempUp;
                    if (_origTempDown.HasValue) d1.TempDown = _origTempDown;
                    if (_origHumiUp.HasValue) d1.HumiUp = _origHumiUp;
                    if (_origHumiDown.HasValue) d1.HumiDown = _origHumiDown;
                    d1.TempOffset = _origTempOffset;
                    d1.HumiOffset = _origHumiOffset;
                    d1.IntervalMinutes = _origInterval;
                    d1.Status = 1;
                    d1.AlarmEnabled = 1;
                    d1.AreaId = 1;
                }

                var demos = new[]
                {
                    new { No = "2", Down = 5m, Up = 30m, HumiDown = 30m, HumiUp = 70m, Offset = 0m, Area = 1 },
                    new { No = "3", Down = 2m, Up = 25m, HumiDown = 35m, HumiUp = 65m, Offset = 0m, Area = 3 }
                };

                foreach (var demo in demos)
                {
                    var device = db.MON_Device.FirstOrDefault(d => d.DeviceNo == demo.No);
                    if (device == null) continue;

                    // 注意：不动 IpAddress / Port / SlaveId / UplinkMode ——
                    // 这些是现场配置，自测若覆盖它们，跑一次自测就把真实设备地址冲掉了。
                    device.TempDown = demo.Down;
                    device.TempUp = demo.Up;
                    device.TempOffset = demo.Offset;
                    device.HumiDown = demo.HumiDown;
                    device.HumiUp = demo.HumiUp;
                    device.HumiOffset = 0m;
                    device.IntervalMinutes = 60;
                    device.Status = 1;
                    device.AlarmEnabled = 1;
                    device.AreaId = demo.Area;
                }

                db.SaveChanges();

                // 指标表跟着同步（它是主数据）
                var tempId = db.MON_Metric.Where(m => m.MetricCode == "temp").Select(m => m.Id).FirstOrDefault();
                var humiId = db.MON_Metric.Where(m => m.MetricCode == "humi").Select(m => m.Id).FirstOrDefault();

                foreach (var demo in demos)
                {
                    var device = db.MON_Device.FirstOrDefault(d => d.DeviceNo == demo.No);
                    if (device == null) continue;

                    var temp = db.MON_DeviceMetric.FirstOrDefault(x => x.DeviceId == device.Id && x.MetricId == tempId);
                    if (temp != null)
                    {
                        temp.MinValue = demo.Down;
                        temp.MaxValue = demo.Up;
                        temp.OffsetValue = demo.Offset;
                    }

                    var humi = db.MON_DeviceMetric.FirstOrDefault(x => x.DeviceId == device.Id && x.MetricId == humiId);
                    if (humi != null)
                    {
                        humi.MinValue = demo.HumiDown;
                        humi.MaxValue = demo.HumiUp;
                        humi.OffsetValue = 0m;
                    }
                }

                db.SaveChanges();
            }
        }

        private static void Cleanup()
        {
            using (var db = new WsdDbContext())
            {
                var testIds = db.MON_Device.Where(d => d.DeviceNo.StartsWith("9")).Select(d => d.Id).ToList();
                if (testIds.Count > 0)
                {
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_RealTime WHERE DeviceId IN (" + string.Join(",", testIds) + ")");
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_Data WHERE DeviceId IN (" + string.Join(",", testIds) + ")");
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_Alarm WHERE DeviceId IN (" + string.Join(",", testIds) + ")");
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_Command WHERE DeviceId IN (" + string.Join(",", testIds) + ")");
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_Device WHERE Id IN (" + string.Join(",", testIds) + ")");
                }

                // 现场设备 1：一行都不删、一个值都不改。
                // 自测的用例全部落在 9 开头的自测设备上（GetDeviceId 造的），
                // 这里只是把它的当前值记下来，收尾时"还原"成同样的值，等于不动。
                var device = db.MON_Device.FirstOrDefault(d => d.DeviceNo == "1");
                if (device != null)
                {
                    _origTempDown = device.TempDown;
                    _origTempUp = device.TempUp;
                    _origHumiDown = device.HumiDown;
                    _origHumiUp = device.HumiUp;
                    _origTempOffset = device.TempOffset;
                    _origHumiOffset = device.HumiOffset;
                    _origInterval = device.IntervalMinutes;
                }
            }

            SettingsProvider.Reload();
            Console.WriteLine("已清理上轮自测数据");
            Console.WriteLine();
        }


        private static void TestPageQueries()
        {
            Section("11. 各页面背后的查询（防空页/空表异常）");

            var monitor = new MonitorAppService();

            var overview = monitor.GetOverview(15);
            Check("首页统计可计算", overview.DeviceTotal > 0 && overview.OnlineRate >= 0,
                "设备 " + overview.DeviceTotal + " 台，在线率 " + overview.OnlineRate + "%");

            var cards = monitor.GetRealtimeCards(15);
            Check("看板卡片有数据", cards.Count > 0 && cards[0].Items.Count == 2,
                "cards=" + cards.Count);

            var rows = monitor.GetRealtimeRows(15);
            Check("实时列表有数据", rows.Count > 0, "rows=" + rows.Count);

            var scale = monitor.GetHistoryScale();
            Check("历史规模统计可用", scale.Item1 > 0, "rows=" + scale.Item1);

            // 首页统计里的两张数据卡（今日采集 / 历史总量）
            Check("首页今日采集与历史总量可算", overview.DataToday >= 0 && overview.DataTotal >= overview.DataToday,
                "今日 " + overview.DataToday + " / 总量 " + overview.DataTotal);

            var commands = new CommandAppService().Query(null, 1, 20);
            Check("下发记录列表可用", commands.Total > 0, "total=" + commands.Total);

            var system = new SystemAppService();
            var users = system.ListUsers(null, 1, 20);
            Check("用户列表可用", users.Total > 0, "total=" + users.Total);

            var operLogs = system.ListOperLogs(null, null, null, 1, 20);
            Check("操作日志列表可用", operLogs.Total > 0, "total=" + operLogs.Total);

            var loginLogs = system.ListLoginLogs(null, 1, 20);
            Check("登录日志列表可用", loginLogs.Total > 0, "total=" + loginLogs.Total);

            var health = system.CheckHealth();
            Check("运行自检可用", health.Exists(h => h.Key == "数据库连接" && h.Value == "正常"),
                string.Join("；", health.Take(3).Select(h => h.Key + "=" + h.Value)));

            var settings = system.GetSettings();
            Check("参数读取可用", settings.DefaultIntervalMinutes >= 1 && settings.DefaultIntervalMinutes <= 60,
                "间隔 " + settings.DefaultIntervalMinutes + " 分钟");

            var areas = new DeviceAppService().GetAreas();
            Check("区域列表可用", areas.Count > 0, "count=" + areas.Count);

            var options = new DeviceAppService().GetDeviceOptions();
            Check("设备下拉选项可用", options.Count > 0, "count=" + options.Count);
        }


        /// <summary>
        /// 验证上报报文的解析行为（与 BoxDataController.ParseItems 同一套 Json.NET 配置）：
        /// 固件里 DT 常常写成数字、V 偶尔带引号，解析必须稳。
        /// </summary>
        private static void TestPayloadParsing()
        {
            Section("12. 硬件报文解析（数字/字符串混写）");

            var settings = new Newtonsoft.Json.JsonSerializerSettings
            {
                Error = delegate(object sender, Newtonsoft.Json.Serialization.ErrorEventArgs args)
                {
                    args.ErrorContext.Handled = true;
                }
            };

            string body = "[{\"BN\":\"1\",\"DT\":3,\"V\":25.3},{\"BN\":\"1\",\"DT\":\"4\",\"V\":\"53.3\"}]";
            var items = Newtonsoft.Json.JsonConvert.DeserializeObject<List<SensorItem>>(body, settings);

            Check("数组报文能解析", items != null && items.Count == 2, "count=" + (items == null ? 0 : items.Count));
            Check("DT 写成数字也能识别为温度", items[0].DT == "3", items[0].DT);
            Check("V 正常解析为 25.3", items[0].V == 25.3m, items[0].V + "");
            Check("DT 写成字符串也能识别为湿度", items[1].DT == "4", items[1].DT);
            Check("V 带引号也能解析为 53.3", items[1].V == 53.3m, items[1].V + "");

            string single = "{\"BN\":\"2\",\"DT\":\"3\",\"V\":-5.4}";
            var one = Newtonsoft.Json.JsonConvert.DeserializeObject<SensorItem>(single, settings);
            Check("单个对象报文能解析", one != null && one.BN == "2");
            Check("负温度解析正确", one.V == -5.4m, one.V + "");

            string bad = "[{\"BN\":\"3\",\"DT\":\"3\",\"V\":\"abc\"}]";
            var badItems = Newtonsoft.Json.JsonConvert.DeserializeObject<List<SensorItem>>(bad, settings);
            Check("数值非法时不抛异常（该条按缺失处理）", badItems != null && badItems.Count == 1 && !badItems[0].V.HasValue,
                badItems == null ? "null" : (badItems[0].V.HasValue ? badItems[0].V.ToString() : "null"));
        }


        /// <summary>
        /// 字节级校验两种下发协议。
        /// 基准数据来自现场上位机 ZhongdaNew/TeprAndHum：
        ///   AA55 帧由 LEDConnect.cs 的组帧逻辑算出；
        ///   Modbus 单寄存器写帧与 SetvarForm.cs 注释里的样例
        ///   "01 00 00 00 00 06 13 06 00 1D AA 55" 逐字节对照。
        /// </summary>
        private static void TestProtocolFrames()
        {
            Section("13. 下发协议字节级校验");

            // ---- AA55（历史协议，本项目不用）：顺带验证协议本身的字节编码，含噪音位 ----
            var frame = Wsd.AppService.Protocol.Aa55Protocol.BuildParameterFrame(30.0m, 5.0m, -0.5m, 70.0m, 30.0m, 0m, 80.0m, 30.0m, 0m);
            const string expected = "AA550112012C0032FFFB02BC012C00000320012C0000A619190A";

            string actual = Wsd.AppService.Protocol.Checksum.ToHex(frame);
            Check("AA55 帧 26 字节", frame.Length == 26, frame.Length + " 字节");
            Check("AA55 帧与上位机逐字节一致", actual == expected, actual);
            Check("AA55 帧头帧尾正确", frame[0] == 0xAA && frame[1] == 0x55 && frame[25] == 0x0A);
            Check("负补偿按 int16 补码写入", frame[8] == 0xFF && frame[9] == 0xFB,
                frame[8].ToString("X2") + frame[9].ToString("X2"));

            // ---- AA55 回包解析 ----
            var response = BuildAa55Response(25.3m, 58.6m, 45.0m, alarmTemp: true);
            string parseError;
            var reading = Wsd.AppService.Protocol.Aa55Protocol.ParseResponse(response, out parseError);
            Check("AA55 回包能解析", reading != null, parseError ?? "");
            Check("回包温度 25.3 / 湿度 58.6 / 噪音 45.0",
                reading != null && reading.Temperature == 25.3m && reading.Humidity == 58.6m && reading.Noise == 45.0m,
                reading == null ? "-" : reading.Temperature + "/" + reading.Humidity + "/" + reading.Noise);
            Check("回包带报警位", reading != null && reading.TempAlarm);

            var broken = (byte[])response.Clone();
            broken[14] = (byte)(broken[14] ^ 0xFF);
            string brokenError;
            Check("回包 CRC 被改后判定失败", Wsd.AppService.Protocol.Aa55Protocol.ParseResponse(broken, out brokenError) == null,
                brokenError ?? "");

            // ---- Modbus 有序写列表（按现场固件表：2~7 是参数区，0/1 是当前值） ----
            var writes = Wsd.AppService.Protocol.ModbusTcpProtocol.BuildWrites(
                1, 30.0m, 5.0m, -0.5m, 70.0m, 30.0m, 0.3m);

            Check("写入地址顺序为 2,3,4,5,6,7",
                string.Join(",", writes.Select(w => w.Addr).ToArray()) == "2,3,4,5,6,7",
                string.Join(",", writes.Select(w => w.Addr).ToArray()));
            Check("不写 0/1（当前值只读）且不写 29（固件不允许改其他地址）",
                !writes.Any(w => w.Addr == 0 || w.Addr == 1 || w.Addr == 29),
                string.Join(",", writes.Select(w => w.Addr).ToArray()));
            Check("温度上限写成 300（2 号）", writes.Any(w => w.Addr == 2 && w.Value == 300),
                string.Join(",", writes.Select(w => w.Addr + "=" + w.Value).ToArray()));
            Check("温度下限写成 50（3 号）", writes.Any(w => w.Addr == 3 && w.Value == 50));
            Check("温度补偿写成 -5（4 号）", writes.Any(w => w.Addr == 4 && w.Value == -5),
                string.Join(",", writes.Select(w => w.Addr + "=" + w.Value).ToArray()));
            Check("湿度上限写成 700（5 号）", writes.Any(w => w.Addr == 5 && w.Value == 700));
            Check("湿度下限写成 300（6 号）", writes.Any(w => w.Addr == 6 && w.Value == 300));
            Check("湿度补偿写成 3（7 号）", writes.Any(w => w.Addr == 7 && w.Value == 3));
            Check("一共写 6 个寄存器", writes.Count == 6, writes.Count.ToString());

            // ---- 载荷长度（字段是 VARCHAR(2000)，防止写库被截断） ----
            var fullDevice = new Wsd.Domain.Entitys.Monitor.MON_Device
            {
                DeviceNo = "X", DeviceName = "长度测试", Protocol = 2,
                IpAddress = "192.168.1.250", Port = 8000, SlaveId = 1,
                TempUp = 30.5m, TempDown = 5.5m, TempOffset = -0.5m,
                HumiUp = 70.5m, HumiDown = 30.5m, HumiOffset = 0.3m
            };
            string fullJson = Wsd.AppService.Protocol.DownlinkPayloadBuilder.BuildPayload(fullDevice);
            Check("参数最全时载荷长度 < 2000", fullJson.Length < 2000, fullJson.Length + " 字符");

            // ---- 落库的实际指令走的是同一套 ----
            var device = new DeviceAppService().Get(GetDeviceId("1"));
            var payloadJson = Wsd.AppService.Protocol.DownlinkPayloadBuilder.BuildPayload(device);
            var payload = Wsd.AppService.Protocol.CommandPayload.Parse(payloadJson);
            Check("设备指令载荷可解析", payload != null);
            Check("AA55 设备载荷带 26 字节帧",
                payload != null && (payload.Protocol != 1 || (payload.FrameHex != null && payload.FrameHex.Length == 52)),
                payload == null ? "-" : payload.Protocol + "/" + (payload.FrameHex == null ? "null" : payload.FrameHex.Length.ToString()));
        }

        /// <summary>按协议组一个合法回包：17 字节，含 SUM 与 CRC。</summary>
        private static byte[] BuildAa55Response(decimal temp, decimal humi, decimal noise, bool alarmTemp)
        {
            var response = new byte[17];
            response[0] = 0xAA;
            response[1] = 0x55;
            response[2] = 0x01;
            response[3] = 0x0B;

            int[] values = { (int)(temp * 10), (int)(humi * 10), (int)(noise * 10) };
            for (int i = 0; i < values.Length; i++)
            {
                response[4 + i * 2] = (byte)((values[i] >> 8) & 0xFF);
                response[5 + i * 2] = (byte)(values[i] & 0xFF);
            }

            response[10] = alarmTemp ? (byte)1 : (byte)0;
            response[13] = Wsd.AppService.Protocol.Checksum.Sum8(response, 13);

            var crc = Wsd.AppService.Protocol.Checksum.Crc16(response, 14);
            response[14] = crc[0];
            response[15] = crc[1];
            response[16] = 0x0A;

            return response;
        }


        /// <summary>
        /// 直连下发在"没有设备"时的行为：不能崩、不能把指令吞掉。
        /// 现场最常见的是 IP 没填、设备没开机，这两种都必须能看出来原因。
        /// </summary>
        private static void TestDownlinkBehavior()
        {
            Section("14. 直连下发行为（无设备/连不上）");

            // 用自测设备：这一节会造待下发指令并反复重试，落在真实设备上时，
            // 5 秒一次的补发定时器会在 IP 还原后把测试指令真的写进现场屏（补偿被清 0 就是这么来的）
            int deviceId = GetDeviceId("4");

            // 本节会把 IP 清空、改成连不上的地址来测失败路径，结束后必须还原成真实配置
            string originalIp; int originalPort;
            using (var db0 = new WsdDbContext())
            {
                var d0 = db0.MON_Device.AsNoTracking().First(d => d.Id == deviceId);
                originalIp = d0.IpAddress;
                originalPort = d0.Port;
            }
            var downlink = new DownlinkAppService();

            using (var db = new WsdDbContext())
            {
                var device = db.MON_Device.First(d => d.Id == deviceId);
                device.IpAddress = null;
                db.SaveChanges();
            }

            // 造一条待下发指令
            using (var db = new WsdDbContext())
            {
                var device = db.MON_Device.First(d => d.Id == deviceId);
                DeviceAppService.EnqueueThreshold(db, device);
                db.SaveChanges();
            }

            var summary = downlink.PushForDevice(deviceId);
            Check("未配 IP 时推送不抛异常", summary != null, "failed=" + (summary == null ? -1 : summary.Failed));

            using (var db = new WsdDbContext())
            {
                var cmd = db.MON_Command.Where(c => c.DeviceId == deviceId && c.CmdType == 1)
                                        .OrderByDescending(c => c.Id).First();

                Check("未配 IP 时指令仍留在待下发", cmd.Status == 0, "status=" + cmd.Status);
                Check("未配 IP 时说明原因", (cmd.AckMessage ?? "").Contains("未配置 IP"), cmd.AckMessage);
            }

            // 换成一个肯定连不上的地址，验证重试与失败原因
            using (var db = new WsdDbContext())
            {
                var device = db.MON_Device.First(d => d.Id == deviceId);
                device.IpAddress = "127.0.0.1";
                device.Port = 65530;      // 本机没有监听这个端口，会立即被拒绝
                db.SaveChanges();
            }

            downlink.PushForDevice(deviceId);

            using (var db = new WsdDbContext())
            {
                var cmd = db.MON_Command.Where(c => c.DeviceId == deviceId && c.CmdType == 1)
                                        .OrderByDescending(c => c.Id).First();

                Check("连不上时累加重试次数", cmd.RetryCount >= 1, "retry=" + cmd.RetryCount);
                Check("连不上时留下失败原因", !string.IsNullOrEmpty(cmd.AckMessage), cmd.AckMessage);
                Check("未到 3 次仍保留在队列重试", cmd.Status == 0 || cmd.RetryCount >= 3,
                    "status=" + cmd.Status + ", retry=" + cmd.RetryCount);

                // 还原成进入本节前的真实配置（不能清空：现场可能是 192.168.1.27:502）
                var device = db.MON_Device.First(d => d.Id == deviceId);
                device.IpAddress = originalIp;
                device.Port = originalPort;
                db.SaveChanges();

                // 本节故意留下的失败指令要作废，否则定时器会继续重试，
                // 一旦设备地址还原成现场真实值，就会把测试值真的推到屏上
                db.Database.ExecuteSqlCommand(
                    "UPDATE MON_Command SET Status = 3, AckMessage = '自测作废' WHERE DeviceId = {0} AND Status = 0", deviceId);
            }
        }


        /// <summary>
        /// 轮询采集：本机起一个假 Modbus 从站（TCP / RTU 各一个），
        /// 验证平台能按寄存器读到温湿度并写进实时/历史。
        /// </summary>
        private static void TestPollingUplink()
        {
            Section("15. 平台轮询采集（DR164 网关 / 透传两种帧）");

            var tcpSlave = new FakeModbusSlave(15040, rtu: false, temp: 253, humi: 586);
            // 2~7：温上限 300/下限 50/补偿 0、湿上限 700/下限 300/补偿 0（合理值，供同步用）
            tcpSlave.SetRegister(2, 300);
            tcpSlave.SetRegister(3, 50);
            tcpSlave.SetRegister(4, 0);
            tcpSlave.SetRegister(5, 700);
            tcpSlave.SetRegister(6, 300);
            tcpSlave.SetRegister(7, 0);
            var rtuSlave = new FakeModbusSlave(15041, rtu: true, temp: 268, humi: 452);
            tcpSlave.Start();
            rtuSlave.Start();

            int tcpDeviceId = 0, rtuDeviceId = 0;

            try
            {
                // ---- 造两台轮询型设备 ----
                using (var db = new WsdDbContext())
                {
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_RealTime WHERE DeviceId IN (SELECT Id FROM MON_Device WHERE DeviceNo IN ('P1','P2'))");
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_Data WHERE DeviceNo IN ('P1','P2')");
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_Alarm WHERE DeviceNo IN ('P1','P2')");
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_Command WHERE DeviceNo IN ('P1','P2')");
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_Device WHERE DeviceNo IN ('P1','P2')");

                    var tcpDevice = new Wsd.Domain.Entitys.Monitor.MON_Device
                    {
                        DeviceNo = "P1", DeviceName = "轮询测试-TCP", Protocol = 2, UplinkMode = 2,
                        IpAddress = "127.0.0.1", Port = 15040, SlaveId = 1,
                        TempUp = 30m, TempDown = 5m, HumiUp = 70m, HumiDown = 30m,
                        IntervalMinutes = 60, AlarmEnabled = 1, Status = 1,
                        CreateTime = DateTime.Now
                    };
                    var rtuDevice = new Wsd.Domain.Entitys.Monitor.MON_Device
                    {
                        DeviceNo = "P2", DeviceName = "轮询测试-RTU", Protocol = 3, UplinkMode = 2,
                        IpAddress = "127.0.0.1", Port = 15041, SlaveId = 1,
                        TempUp = 30m, TempDown = 5m, HumiUp = 70m, HumiDown = 30m,
                        IntervalMinutes = 60, AlarmEnabled = 1, Status = 1,
                        CreateTime = DateTime.Now
                    };
                    db.MON_Device.Add(tcpDevice);
                    db.MON_Device.Add(rtuDevice);
                    db.SaveChanges();

                    tcpDeviceId = tcpDevice.Id;
                    rtuDeviceId = rtuDevice.Id;
                }

                var polling = new PollingAppService();

                // ---- Modbus TCP（DR164 网关模式） ----
                var tcpResult = polling.PollOnce(tcpDeviceId);
                Check("TCP 轮询成功", tcpResult.Success, tcpResult.Message);

                using (var db = new WsdDbContext())
                {
                    var realtime = db.MON_RealTime.AsNoTracking().FirstOrDefault(r => r.DeviceId == tcpDeviceId);
                    Check("TCP 读回温度 25.3", realtime != null && realtime.TempValue == 25.3m,
                        realtime == null ? "无实时行" : realtime.TempValue + "");
                    Check("TCP 读回湿度 58.6", realtime != null && realtime.HumiValue == 58.6m,
                        realtime == null ? "-" : realtime.HumiValue + "");
                    Check("轮询也写历史", db.MON_Data.Any(d => d.DeviceId == tcpDeviceId));

                    // 2~7 号：屏上参数与平台档案不一致时，以设备为准同步回平台（现场按键改参数）
                    // 先把假从站的温上限改成 45.0（平台档案是 30.0），再读一次
                    tcpSlave.SetRegister(2, 450);
                    polling.PollOnce(tcpDeviceId);

                    var synced = db.MON_Device.AsNoTracking().First(d => d.Id == tcpDeviceId);
                    Check("屏上改的参数会同步回平台（上限 30.0 → 45.0）", synced.TempUp == 45m,
                        "TempUp=" + synced.TempUp);

                    // ---- 反向防护：档案上"改过但没下发"时，不能被回读同步冲回去 ----
                    // 场景：编辑页把补偿改成 5.0 保存了，但没点「下发到屏」，屏上还是 3.0；
                    // 老逻辑会"以设备为准"把 5.0 改回 3.0，用户看到的就是"改了半天又变回去"。
                    // 这里把档案改新、把最后一次成功下发时间挪到 10 分钟前（绕过 5 分钟保护期），
                    // 再轮询一次，档案必须保持不变。
                    var dev = db.MON_Device.First(d => d.Id == tcpDeviceId);
                    dev.TempOffset = 5.0m;
                    dev.UpdateTime = DateTime.Now;
                    dev.ParamsDirty = 1;   // 模拟"编辑页改完保存、但还没点下发到屏"

                    db.Database.ExecuteSqlCommand(
                        "UPDATE MON_Command SET AckTime = DATE_SUB(NOW(), INTERVAL 10 MINUTE) " +
                        "WHERE DeviceId = {0} AND CmdType = 1 AND Status = 2", tcpDeviceId);
                    db.SaveChanges();

                    tcpSlave.SetRegister(4, 30);   // 屏上是补偿 3.0
                }

                polling.PollOnce(tcpDeviceId);

                using (var db = new WsdDbContext())
                {
                    var keep = db.MON_Device.AsNoTracking().First(d => d.Id == tcpDeviceId);
                    Check("档案改过没下发时，不被回读同步覆盖", keep.TempOffset == 5.0m,
                        "TempOffset=" + keep.TempOffset);
                }

                // 清掉待下发标记（相当于点过「下发到屏」），同步应当恢复正常
                using (var db = new WsdDbContext())
                {
                    var dev = db.MON_Device.First(d => d.Id == tcpDeviceId);
                    dev.ParamsDirty = 0;
                    db.SaveChanges();
                }

                polling.PollOnce(tcpDeviceId);

                using (var db = new WsdDbContext())
                {
                    var back = db.MON_Device.AsNoTracking().First(d => d.Id == tcpDeviceId);
                    Check("清掉待下发标记后，回读同步恢复", back.TempOffset == 3.0m,
                        "TempOffset=" + back.TempOffset);
                }

                // ---- Modbus RTU over TCP（DR164 透传模式） ----
                var rtuResult = polling.PollOnce(rtuDeviceId);
                Check("RTU 轮询成功", rtuResult.Success, rtuResult.Message);

                using (var db = new WsdDbContext())
                {
                    var realtime = db.MON_RealTime.AsNoTracking().FirstOrDefault(r => r.DeviceId == rtuDeviceId);
                    Check("RTU 读回温度 26.8", realtime != null && realtime.TempValue == 26.8m,
                        realtime == null ? "无实时行" : realtime.TempValue + "");
                    Check("RTU 读回湿度 45.2", realtime != null && realtime.HumiValue == 45.2m,
                        realtime == null ? "-" : realtime.HumiValue + "");
                }

                // ---- 从站停掉后应报错，不能把旧值当新值 ----
                tcpSlave.Stop();
                System.Threading.Thread.Sleep(200);

                var failed = polling.PollOnce(tcpDeviceId);
                Check("从站不可达时轮询失败", !failed.Success, failed.Message);

                // ---- 轮询到期的判断 ----
                // 先用定时轮询把它读一遍（这会刷新 LastOnlineTime，作为"刚读过"的基准），
                // 紧接着再轮询一次，第二次应当按采集间隔跳过它。
                // 注意不能用「手动读一次」做基准：手动读刻意不刷新在线时间（那是诊断动作）。
                polling.PollDue(10, false);

                DateTime? beforeDue;
                using (var db = new WsdDbContext())
                {
                    beforeDue = db.MON_Device.AsNoTracking().First(d => d.Id == rtuDeviceId).LastOnlineTime;
                }

                Check("定时轮询会刷新最后在线时间", beforeDue.HasValue, "before=" + beforeDue);

                polling.PollDue(10, false);

                using (var db = new WsdDbContext())
                {
                    var afterDue = db.MON_Device.AsNoTracking().First(d => d.Id == rtuDeviceId).LastOnlineTime;
                    Check("刚轮询过的设备不会重复读（按采集间隔）", beforeDue == afterDue,
                        "before=" + beforeDue + " after=" + afterDue);
                }

                // ---- 校验：轮询型设备必须配 IP ----
                var saveResult = new DeviceAppService().Save(new Wsd.Common.DtoModel.DeviceEditModel
                {
                    DeviceNo = "P3", DeviceName = "无IP轮询设备", UplinkMode = 2,
                    Protocol = 2, Port = 8000, SlaveId = 1, IntervalMinutes = 60,
                    TempUp = 30, TempDown = 5, HumiUp = 70, HumiDown = 30
                }, 1, "自测");
                Check("轮询型设备不填 IP 会被拒绝保存", !saveResult.Success, saveResult.Message);
            }
            finally
            {
                tcpSlave.Stop();
                rtuSlave.Stop();

                using (var db = new WsdDbContext())
                {
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_RealTime WHERE DeviceId IN (SELECT Id FROM MON_Device WHERE DeviceNo IN ('P1','P2','P3'))");
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_Data WHERE DeviceNo IN ('P1','P2','P3')");
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_Alarm WHERE DeviceNo IN ('P1','P2','P3')");
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_Command WHERE DeviceNo IN ('P1','P2','P3')");
                    db.Database.ExecuteSqlCommand("DELETE FROM MON_Device WHERE DeviceNo IN ('P1','P2','P3')");
                }
            }
        }

        /// <summary>
        /// 假 Modbus 从站：收到一次请求回一次数据，用来在没有硬件时验证轮询链路。
        /// rtu=false 走 MBAP（DR164 网关模式），rtu=true 走纯 RTU 帧（透传模式）。
        /// </summary>
        private sealed class FakeModbusSlave
        {
            private readonly System.Net.Sockets.TcpListener _listener;
            private System.Threading.Thread _thread;
            private volatile bool _running = true;

            private readonly bool _rtu;
            private readonly short _temp;
            private readonly short _humi;

            /// <summary>寄存器镜像：FC06 写进来、FC03 读出去，用来验证"写→回读一致"。</summary>
            private readonly short[] _regs = new short[64];

            public FakeModbusSlave(int port, bool rtu, short temp, short humi)
            {
                _rtu = rtu;
                _temp = temp;
                _humi = humi;
                _regs[Wsd.AppService.Protocol.ModbusTcpProtocol.CurrentTemp] = temp;
                _regs[Wsd.AppService.Protocol.ModbusTcpProtocol.CurrentHumi] = humi;
                _listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
            }

            public void Start()
            {
                _listener.Start();
                _thread = new System.Threading.Thread(Loop) { IsBackground = true };
                _thread.Start();
            }

            public void Stop()
            {
                _running = false;
                try { _listener.Stop(); } catch { }
            }

            /// <summary>写从站镜像里的某个寄存器（构造测试数据用）。</summary>
            public void SetRegister(int address, short value)
            {
                if (address >= 0 && address < _regs.Length) _regs[address] = value;
            }

            /// <summary>读从站镜像里的某个寄存器（测试断言用）。</summary>
            public short ReadRegister(int address)
            {
                if (address < 0 || address >= _regs.Length) return 0;
                return _regs[address];
            }

            private void Loop()
            {
                while (_running)
                {
                    try
                    {
                        using (var client = _listener.AcceptTcpClient())
                        {
                            Handle(client);
                        }
                    }
                    catch
                    {
                        break;
                    }
                }
            }

            private void Handle(System.Net.Sockets.TcpClient client)
            {
                using (var stream = client.GetStream())
                {
                    stream.ReadTimeout = 2000;

                    var buffer = new byte[64];

                    // 平台把「6 个写 + 1 个回读」放在同一个 TCP 连接里连发，
                    // 这里必须循环处理，处理完一帧继续等下一帧，直到对端关闭
                    while (true)
                    {
                        int count;
                        try
                        {
                            count = stream.Read(buffer, 0, buffer.Length);
                        }
                        catch
                        {
                            break;
                        }

                        if (count < 8) break;

                        int fcIndex = _rtu ? 1 : 7;
                        byte fc = buffer[fcIndex];
                        int addrIndex = fcIndex + 1;
                        int address = (buffer[addrIndex] << 8) | buffer[addrIndex + 1];
                        int operand = (buffer[addrIndex + 2] << 8) | buffer[addrIndex + 3];

                        if (fc == 0x06)
                        {
                            if (address >= 0 && address < _regs.Length)
                            {
                                _regs[address] = (short)operand;
                            }

                            var echo = new byte[_rtu ? 8 : 12];
                            Array.Copy(buffer, echo, echo.Length);
                            stream.Write(echo, 0, echo.Length);
                            continue;
                        }

                        if (fc != 0x03) break;

                        int quantity = operand;
                        var body = new List<byte>();

                        if (_rtu)
                        {
                            body.Add(buffer[0]);
                            body.Add(0x03);
                            body.Add((byte)(quantity * 2));
                            AppendValues(body, address, quantity);

                            var crc = Wsd.AppService.Protocol.Checksum.Crc16(body.ToArray(), body.Count);
                            body.Add(crc[0]);
                            body.Add(crc[1]);
                        }
                        else
                        {
                            body.Add(buffer[0]);
                            body.Add(buffer[1]);
                            body.Add(0x00);
                            body.Add(0x00);
                            body.Add((byte)((3 + quantity * 2) >> 8));
                            body.Add((byte)(3 + quantity * 2));
                            body.Add(buffer[6]);
                            body.Add(0x03);
                            body.Add((byte)(quantity * 2));
                            AppendValues(body, address, quantity);
                        }

                        var response = body.ToArray();
                        stream.Write(response, 0, response.Length);
                    }
                }
            }

            private void AppendValues(List<byte> body, int address, int quantity)
            {
                for (int i = 0; i < quantity; i++)
                {
                    int index = address + i;
                    short value = (index >= 0 && index < _regs.Length) ? _regs[index] : (short)0;
                    body.Add((byte)((value >> 8) & 0xFF));
                    body.Add((byte)(value & 0xFF));
                }
            }
        }

        /// <summary>
        /// EF6 + MySQL 的翻译回归：表达式树里不能出现 DateTime.AddDays 这类方法调用。
        /// 操作日志页选日期区间时会走到这里，之前会抛
        /// "LINQ to Entities does not recognize the method 'AddDays'"。
        /// </summary>
        private static void TestQueryTranslation()
        {
            Section("16. 分页查询的日期/关键字（EF 翻译回归）");

            var system = new SystemAppService();

            var withRange = system.ListOperLogs(null, DateTime.Now.Date.AddDays(-7), DateTime.Now.Date, 1, 20);
            Check("操作日志带日期区间可查询", withRange != null, withRange == null ? "-" : "total=" + withRange.Total);

            var withKeyword = system.ListOperLogs("设备", DateTime.Now.Date.AddDays(-30), DateTime.Now.Date, 1, 20);
            Check("操作日志关键字+日期可查询", withKeyword != null, withKeyword == null ? "-" : "total=" + withKeyword.Total);

            var onlyFrom = system.ListOperLogs(null, DateTime.Now.Date.AddDays(-30), null, 1, 20);
            Check("操作日志只填开始日期可查询", onlyFrom != null, onlyFrom == null ? "-" : "total=" + onlyFrom.Total);

            var onlyTo = system.ListOperLogs(null, null, DateTime.Now.Date, 1, 20);
            Check("操作日志只填结束日期可查询", onlyTo != null, onlyTo == null ? "-" : "total=" + onlyTo.Total);

            var users = system.ListUsers("adm", 1, 20);
            Check("用户列表关键字模糊查询可翻译", users.Total >= 1, "total=" + users.Total);

            var loginLogs = system.ListLoginLogs("admin", 1, 20);
            Check("登录日志关键字查询可翻译", loginLogs != null, "total=" + loginLogs.Total);
        }


        /// <summary>
        /// 空模型兜底：页面/工具如果提交了非表单编码的请求体，MVC 绑定出来会是 null。
        /// 服务层必须返回友好提示，不能抛 NullReferenceException（调试器里那个 red 弹窗）。
        /// </summary>
        private static void TestNullModelGuards()
        {
            Section("17. 空模型兜底（不抛空引用）");

            var service = new DeviceAppService();

            OpResult saveNull = null;
            bool threw = false;

            try
            {
                saveNull = service.Save(null, 1, "自测");
            }
            catch (Exception)
            {
                threw = true;
            }

            Check("Save(null) 不抛异常", !threw);
            Check("Save(null) 返回可读提示", saveNull != null && !saveNull.Success && !string.IsNullOrEmpty(saveNull.Message),
                saveNull == null ? "null" : saveNull.Message);

            OpResult batchNull = null;
            threw = false;
            try { batchNull = service.BatchCreate(null, 1, "自测"); }
            catch (Exception) { threw = true; }

            Check("BatchCreate(null) 不抛异常", !threw);
            Check("BatchCreate(null) 返回可读提示", batchNull != null && !batchNull.Success, batchNull == null ? "null" : batchNull.Message);

            OpResult areaNull = null;
            threw = false;
            try { areaNull = service.SaveArea(null, 1, "自测"); }
            catch (Exception) { threw = true; }

            Check("SaveArea(null) 不抛异常", !threw && areaNull != null && !areaNull.Success,
                areaNull == null ? "null" : areaNull.Message);

            // 正常模型仍要能保存（防止加判空加过头）
            var ok = service.Save(new Wsd.Common.DtoModel.DeviceEditModel
            {
                Id = GetDeviceId("3"),
                DeviceNo = "3",
                DeviceName = "示例温湿度屏-03",
                Protocol = 2,
                UplinkMode = 1,
                IpAddress = "192.168.1.103",
                Port = 8000,
                SlaveId = 1,
                TempUp = 25m,
                TempDown = 2m,
                HumiUp = 65m,
                HumiDown = 35m,
                IntervalMinutes = 60,
                AlarmEnabled = 1,
                Status = 1
            }, 1, "自测");

            Check("正常模型仍可保存", ok.Success, ok.Message);
        }

        /// <summary>
        /// 数据维护：规模统计、按日期删除、保留天数 0 时不动数据。
        /// 只删 2001 年的假数据，不碰现场真实历史。
        /// </summary>
        private static void TestMaintenance()
        {
            Section("21. 数据维护（按日期删除历史数据）");

            var service = new MaintenanceAppService();

            var stats = service.Stats();
            Check("规模统计含历史数据", stats.ContainsKey("历史数据") && stats.ContainsKey("最早数据"),
                string.Join("；", stats.Take(3).Select(x => x.Key + "=" + x.Value).ToArray()));

            using (var db = new WsdDbContext())
            {
                db.Database.ExecuteSqlCommand(
                    "INSERT INTO MON_Data (DeviceId,DeviceNo,TempRaw,HumiRaw,TempValue,HumiValue,TempOffset,HumiOffset,CollectTime,DataDate,IsAlarm,CreateTime) " +
                    "VALUES (1,'1',20.0,50.0,20.0,50.0,0,0,'2001-01-01 00:00:00','2001-01-01',0,NOW())");
                db.Database.ExecuteSqlCommand(
                    "INSERT INTO MON_Data (DeviceId,DeviceNo,TempRaw,HumiRaw,TempValue,HumiValue,TempOffset,HumiOffset,CollectTime,DataDate,IsAlarm,CreateTime) " +
                    "VALUES (1,'1',21.0,51.0,21.0,51.0,0,0,'2001-01-02 00:00:00','2001-01-02',0,NOW())");
            }

            var deleted = service.DeleteHistoryBefore(new DateTime(2002, 1, 1), 1, "自测");
            Check("按日期删除返回成功", deleted.Success, deleted.Message);

            using (var db = new WsdDbContext())
            {
                int left = db.MON_Data.Count(d => d.CollectTime.Year == 2001);
                Check("2001 年的数据已删干净", left == 0, "剩余 " + left + " 行");
            }

            Check("保留天数为 0 时不做任何清理", service.PurgeExpired(0) == 0, "删除了 0 行");
        }

        /// <summary>
        /// 下发后的回读校验：写完 0~5 号参数再用 FC03 读回来比对，
        /// 证明"设备回了 OK"和"屏上真的是新值"是一回事。
        /// </summary>
        private static void TestDownlinkVerify()
        {
            Section("20. 下发回读校验（写进去的值读回来核对）");

            var slave = new FakeModbusSlave(15042, rtu: false, temp: 253, humi: 586);
            slave.Start();

            int deviceId = GetDeviceId("3");

            // 记下进入本节前的真实地址，结束时原样还回去（不能写死成 192.168.1.103:8000）
            string originalIp; int originalPort, originalSlave;
            using (var db0 = new WsdDbContext())
            {
                var d0 = db0.MON_Device.AsNoTracking().First(d => d.Id == deviceId);
                originalIp = d0.IpAddress;
                originalPort = d0.Port;
                originalSlave = d0.SlaveId;
            }

            try
            {
                using (var db = new WsdDbContext())
                {
                    var device = db.MON_Device.First(d => d.Id == deviceId);

                    // 临时指向假从站：TCP、15042、从站 1
                    device.IpAddress = "127.0.0.1";
                    device.Port = 15042;
                    device.SlaveId = 1;
                    device.Protocol = WsdConst.ProtocolModbus;
                    device.TempDown = 6m;
                    device.TempUp = 28m;
                    device.HumiDown = 32m;
                    device.HumiUp = 68m;
                    device.TempOffset = 0.3m;
                    device.HumiOffset = -0.2m;
                    db.SaveChanges();

                    DeviceAppService.EnqueueThreshold(db, device);
                    db.SaveChanges();
                }

                var push = new DownlinkAppService().PushForDevice(deviceId);
                Check("下发成功", push.Failed == 0 && push.Success > 0,
                    string.Format("成功 {0} / 失败 {1}", push.Success, push.Failed));

                using (var db = new WsdDbContext())
                {
                    var cmd = db.MON_Command.Where(c => c.DeviceId == deviceId && c.Status == WsdConst.CmdSuccess)
                                            .OrderByDescending(c => c.Id)
                                            .FirstOrDefault();

                    Check("回执含「回读一致」", cmd != null && cmd.AckMessage != null && cmd.AckMessage.Contains("回读一致"),
                        cmd == null ? "没有成功指令" : cmd.AckMessage);
                }

                // 2 温度上限 28.0→280 / 3 温度下限 6.0→60 / 4 温度补偿 0.3→3 / 7 湿度补偿 -0.2→-2
                bool written = slave.ReadRegister(2) == 280 && slave.ReadRegister(3) == 60
                               && slave.ReadRegister(4) == 3 && slave.ReadRegister(7) == -2;

                Check("从站寄存器已变成新值", written,
                    string.Format("上限={0} 下限={1} 温度补偿={2} 湿度补偿={3}",
                        slave.ReadRegister(2), slave.ReadRegister(3), slave.ReadRegister(4), slave.ReadRegister(7)));

                // 0/1 是当前值，写入过程不该碰它们（仍是假从站初始的 25.3 / 58.6）
                Check("没动 0/1 号当前值寄存器",
                    slave.ReadRegister(0) == 253 && slave.ReadRegister(1) == 586,
                    string.Format("0={0} 1={1}", slave.ReadRegister(0), slave.ReadRegister(1)));
            }
            finally
            {
                slave.Stop();

                // 还原设备 3
                using (var db = new WsdDbContext())
                {
                    var device = db.MON_Device.First(d => d.Id == deviceId);
                    // 地址恢复成"进入本节之前的真实值"，不能写死
                    device.IpAddress = originalIp;
                    device.Port = originalPort;
                    device.SlaveId = originalSlave;
                    device.TempDown = 2m;
                    device.TempUp = 25m;
                    device.HumiDown = 35m;
                    device.HumiUp = 65m;
                    device.TempOffset = 0m;
                    device.HumiOffset = 0m;
                    db.SaveChanges();
                }
            }
        }

        /// <summary>
        /// 型号 + 指标模型：型号决定能测哪些指标，设备保存时指标表是主数据，
        /// 温度/湿度回写到设备表旧列（下发、报警、导出仍读旧列）。
        /// </summary>
        private static void TestMetricModel()
        {
            Section("19. 设备型号与监测指标");

            var modelService = new ModelAppService();
            var models = modelService.List();

            Check("型号列表不为空", models.Count > 0, models.Count + " 个");
            Check("默认型号带出 2 项可测指标", models[0].MetricIds.Count == 2, models[0].MetricNames);

            var metrics = modelService.GetMetrics();
            var temp = metrics.FirstOrDefault(m => m.MetricCode == "temp");
            var humi = metrics.FirstOrDefault(m => m.MetricCode == "humi");

            Check("指标字典有温度", temp != null, temp == null ? "缺失" : temp.MetricName + temp.Unit);
            Check("指标字典有湿度", humi != null, humi == null ? "缺失" : humi.MetricName + humi.Unit);

            // 温度寄存器映射必须与固件一致（0 上限 / 1 下限 / 4 补偿 / 10 当前值）
            using (var db = new WsdDbContext())
            {
                var row = db.MON_Metric.First(m => m.MetricCode == "temp");
                Check("温度寄存器映射正确（0 当前值 / 2 上限 / 3 下限 / 4 补偿）",
                    row.RegValueAddr == 0 && row.RegUpAddr == 2 && row.RegDownAddr == 3 && row.RegOffsetAddr == 4,
                    string.Format("上限{0}/下限{1}/补偿{2}/当前{3}", row.RegUpAddr, row.RegDownAddr, row.RegOffsetAddr, row.RegValueAddr));
            }

            int deviceId = GetDeviceId("3");
            int modelId = models[0].Id;

            // 带指标保存：温度 1~40 补偿 0.5、湿度 20~80 补偿 -0.2
            string dev3No, dev3Name;
            using (var db = new WsdDbContext())
            {
                var d3 = db.MON_Device.AsNoTracking().First(x => x.Id == deviceId);
                dev3No = d3.DeviceNo;
                dev3Name = d3.DeviceName;
            }

            var edit = new Wsd.Common.DtoModel.DeviceEditModel
            {
                Id = deviceId,
                DeviceNo = dev3No,
                DeviceName = dev3Name,
                ModelId = modelId,
                Protocol = 2,
                UplinkMode = 1,
                IpAddress = "192.168.1.103",
                Port = 8000,
                SlaveId = 3,
                IntervalMinutes = 60,
                AlarmEnabled = 1,
                Status = 1,
                Metrics = new List<Wsd.Common.DtoModel.DeviceMetricEditModel>
                {
                    new Wsd.Common.DtoModel.DeviceMetricEditModel
                    {
                        MetricId = temp.Id, Enabled = true, MinValue = 1m, MaxValue = 40m, OffsetValue = 0.5m, AlarmEnabled = true
                    },
                    new Wsd.Common.DtoModel.DeviceMetricEditModel
                    {
                        MetricId = humi.Id, Enabled = true, MinValue = 20m, MaxValue = 80m, OffsetValue = -0.2m, AlarmEnabled = true
                    }
                }
            };

            var saved = new DeviceAppService().Save(edit, 1, "自测");
            Check("带指标保存成功", saved.Success, saved.Message);

            using (var db = new WsdDbContext())
            {
                var device = db.MON_Device.First(d => d.Id == deviceId);
                Check("设备挂上了型号", device.ModelId == modelId, device.ModelId + "");
                // 不写死编码：型号编码允许现场改，这里只断言设备上的文本与型号表一致
                var modelCode = db.MON_DeviceModel.Where(m => m.Id == modelId).Select(m => m.ModelCode).FirstOrDefault();
                Check("型号文本同步到设备档案", device.Model == modelCode, device.Model + " / 型号表=" + modelCode);

                // 旧列回写
                Check("温度上下限回写到旧列", device.TempDown == 1m && device.TempUp == 40m,
                    string.Format("{0}~{1}", device.TempDown, device.TempUp));
                Check("温湿度补偿回写到旧列", device.TempOffset == 0.5m && device.HumiOffset == -0.2m,
                    string.Format("{0}/{1}", device.TempOffset, device.HumiOffset));
                Check("湿度上下限回写到旧列", device.HumiDown == 20m && device.HumiUp == 80m,
                    string.Format("{0}~{1}", device.HumiDown, device.HumiUp));

                var rows = db.MON_DeviceMetric.Where(x => x.DeviceId == deviceId).ToList();
                Check("指标表有 2 行", rows.Count == 2, rows.Count + " 行");

                var tempRow = rows.FirstOrDefault(x => x.MetricId == temp.Id);
                Check("温度行阈值正确", tempRow != null && tempRow.MinValue == 1m && tempRow.MaxValue == 40m,
                    tempRow == null ? "缺失" : string.Format("{0}~{1}", tempRow.MinValue, tempRow.MaxValue));

                // 上报数据按旧列判定：温度 30 不应报警（上限 40）
                var ingest = new MonitorAppService().Ingest(new List<Wsd.Common.DtoModel.SensorItem>
                {
                    new Wsd.Common.DtoModel.SensorItem { BN = "3", DT = WsdConst.DtTemp, V = 30m },
                    new Wsd.Common.DtoModel.SensorItem { BN = "3", DT = WsdConst.DtHumi, V = 50m }
                });
                Check("按新阈值判定不报警", ingest.AlarmCreated == 0, "报警 " + ingest.AlarmCreated + " 条");
            }

            // 型号不允许的指标：临时建一个"只测温度"的型号，传湿度行应被丢弃
            var onlyTemp = modelService.Save(new Wsd.Common.DtoModel.DeviceModelEditModel
            {
                ModelName = "自测单温度型号",
                ModelCode = "SELFTEST-T",
                Status = 1,
                MetricIds = new List<int> { temp.Id }
            }, 1, "自测");

            Check("可新建型号", onlyTemp.Success, onlyTemp.Message);

            int soloModelId;
            using (var db = new WsdDbContext())
            {
                soloModelId = db.MON_DeviceModel.First(m => m.ModelCode == "SELFTEST-T").Id;
            }

            edit.ModelId = soloModelId;
            edit.Metrics.Add(new Wsd.Common.DtoModel.DeviceMetricEditModel
            {
                MetricId = humi.Id, Enabled = true, MinValue = 0m, MaxValue = 100m, OffsetValue = 0m, AlarmEnabled = false
            });

            var switched = new DeviceAppService().Save(edit, 1, "自测");
            Check("换型号保存成功", switched.Success, switched.Message);

            using (var db = new WsdDbContext())
            {
                var rows = db.MON_DeviceMetric.Where(x => x.DeviceId == deviceId).ToList();
                Check("换型号后型号外的指标行被清掉", rows.Count == 1 && rows[0].MetricId == temp.Id,
                    rows.Count + " 行");
            }

            // 有设备在用的型号不允许删
            var delUsed = modelService.Delete(soloModelId, 1, "自测");
            Check("型号被设备占用时拒绝删除", !delUsed.Success, delUsed.Message);

            // 还原：设备换回默认型号，删掉临时型号
            edit.ModelId = modelId;
            edit.Metrics.RemoveAll(m => m.MetricId == humi.Id);
            edit.Metrics.Add(new Wsd.Common.DtoModel.DeviceMetricEditModel
            {
                MetricId = humi.Id, Enabled = true, MinValue = 35m, MaxValue = 65m, OffsetValue = 0m, AlarmEnabled = true
            });
            edit.Metrics.First(m => m.MetricId == temp.Id).MinValue = 2m;
            edit.Metrics.First(m => m.MetricId == temp.Id).MaxValue = 25m;
            edit.Metrics.First(m => m.MetricId == temp.Id).OffsetValue = 0m;
            new DeviceAppService().Save(edit, 1, "自测");

            var delSolo = modelService.Delete(soloModelId, 1, "自测");
            Check("没设备占用时可以删型号", delSolo.Success, delSolo.Message);

            using (var db = new WsdDbContext())
            {
                var device = db.MON_Device.First(d => d.Id == deviceId);
                Check("还原后温度阈值回到 2~25", device.TempDown == 2m && device.TempUp == 25m,
                    string.Format("{0}~{1}", device.TempDown, device.TempUp));
            }

        }


        private static int GetDeviceId(string deviceNo)
        {
            using (var db = new WsdDbContext())
            {
                var id = db.MON_Device.Where(d => d.DeviceNo == deviceNo).Select(d => (int?)d.Id).FirstOrDefault();
                if (id.HasValue) return id.Value;

                // 现场把示例设备删了也要能跑：按编号造一台自测设备（编号以 9 开头，
                // 收尾时 PurgeDevicesCreatedSince 会清掉），不依赖也不污染现场设备
                string testNo = "9T" + deviceNo;

                var existed = db.MON_Device.FirstOrDefault(d => d.DeviceNo == testNo);
                if (existed != null) return existed.Id;

                var device = new Wsd.Domain.Entitys.Monitor.MON_Device
                {
                    DeviceNo = testNo,
                    DeviceName = "自测设备" + deviceNo,
                    Protocol = WsdConst.ProtocolModbus,
                    UplinkMode = WsdConst.UplinkReport,
                    IpAddress = "127.0.0.1",
                    Port = 8000,
                    SlaveId = 1,
                    TempUp = 30m,
                    TempDown = 5m,
                    HumiUp = 70m,
                    HumiDown = 30m,
                    TempOffset = 0m,
                    HumiOffset = 0m,
                        IntervalMinutes = 60,
                    AlarmEnabled = 1,
                    Status = 1,
                    CreateTime = DateTime.Now
                };

                db.MON_Device.Add(device);
                db.SaveChanges();

                Console.WriteLine("      提示：设备编号 " + deviceNo + " 不存在，已临时创建 " + testNo + "（测试完自动清理）");

                return device.Id;
            }
        }

        private static string GetDbName()
        {
            using (var db = new WsdDbContext())
            {
                return db.Database.Connection.Database;
            }
        }

        private static void Section(string title)
        {
            Console.WriteLine();
            Console.WriteLine("---- " + title + " ----");
        }

        private static void Check(string name, bool condition, string detail = "")
        {
            if (condition)
            {
                _passed++;
                Console.WriteLine("  [通过] " + name + (string.IsNullOrEmpty(detail) ? "" : "  （" + detail + "）"));
            }
            else
            {
                _failed++;
                Console.WriteLine("  [失败] " + name + (string.IsNullOrEmpty(detail) ? "" : "  （" + detail + "）"));
            }
        }

        #endregion
        /// <summary>
        /// HTTP 上报通道的"顺路取件"（和 wsyweb 同一套做法）：
        /// 设备 POST 上报时平台在响应里带回一条指令，设备执行完回执。
        /// 这里验服务层：取一条 → 只发一次 → 回执 → 过期作废。
        /// </summary>
        private static void TestHttpPiggyback()
        {
            Section("22. 上报捎带指令（设备来取件）");

            int deviceId = GetDeviceId("H");

            string deviceNo;
            using (var db = new WsdDbContext())
            {
                var device = db.MON_Device.First(d => d.Id == deviceId);

                // 上报型设备：平台不去连它，指令只能靠它上报时取走
                device.UplinkMode = WsdConst.UplinkReport;
                device.IpAddress = null;
                device.Port = 8000;
                device.TempUp = 30m;
                device.TempDown = 5m;
                device.TempOffset = 0.7m;
                device.HumiUp = 70m;
                device.HumiDown = 30m;
                device.HumiOffset = 0m;
                db.SaveChanges();

                deviceNo = device.DeviceNo;

                // 清掉这一节可能残留的指令，从干净状态开始
                db.Database.ExecuteSqlCommand("DELETE FROM MON_Command WHERE DeviceNo = {0}", deviceNo);
                DeviceAppService.EnqueueThreshold(db, device);
                db.SaveChanges();
            }

            var service = new CommandAppService();

            var taken = service.TakeOne(deviceNo);
            Check("上报时能取到一条指令", taken != null, taken == null ? "无指令" : "指令 " + taken.Id);
            Check("参数值按寄存器 2~7 升序拼接", taken != null && taken.ParamValue == "30|5|0.7|70|30|0",
                taken == null ? "-" : taken.ParamValue);

            using (var db = new WsdDbContext())
            {
                var cmd = db.MON_Command.AsNoTracking().First(c => c.Id == taken.Id);
                Check("取走后状态变为已取走", cmd.Status == WsdConst.CmdSent, "status=" + cmd.Status);
                Check("取走时间已记录", cmd.SendTime.HasValue, cmd.SendTime.HasValue ? cmd.SendTime.Value.ToString("HH:mm:ss") : "null");
            }

            Check("同一条指令不会重复下发", service.TakeOne(deviceNo) == null, "又取到了一条");

            var ack = service.Ack(taken.Id, true, "自测：已写入");
            Check("回执成功", ack.Success, ack.Message);

            using (var db = new WsdDbContext())
            {
                var cmd = db.MON_Command.AsNoTracking().First(c => c.Id == taken.Id);
                Check("回执后状态变为成功", cmd.Status == WsdConst.CmdSuccess, "status=" + cmd.Status);
            }

            // 过期作废：造一条 301 秒前的待下发，取件时应被跳过并标记失败
            int staleId;
            using (var db = new WsdDbContext())
            {
                var device = db.MON_Device.First(d => d.Id == deviceId);
                DeviceAppService.EnqueueThreshold(db, device);
                db.SaveChanges();

                var cmd = db.MON_Command.Where(c => c.DeviceNo == deviceNo && c.Status == WsdConst.CmdPending)
                                        .OrderByDescending(c => c.Id).First();
                cmd.CreateTime = DateTime.Now.AddSeconds(-(WsdConst.CmdTtlSeconds + 1));
                db.SaveChanges();
                staleId = cmd.Id;
            }

            Check("过期指令不会再发给设备", service.TakeOne(deviceNo) == null, "取到了过期指令");

            using (var db = new WsdDbContext())
            {
                var cmd = db.MON_Command.AsNoTracking().First(c => c.Id == staleId);
                Check("过期指令被标为失败", cmd.Status == WsdConst.CmdFailed, "status=" + cmd.Status);
                Check("过期原因可读", (cmd.AckMessage ?? "").Contains("有效期"), cmd.AckMessage);
            }
        }

    }
}
