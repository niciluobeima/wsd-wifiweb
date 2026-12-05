using System;
using System.Collections.Generic;
using System.Linq;
using Wsd.Common.Const;
using Wsd.Common.Helper;
using Wsd.Common.Result;
using Wsd.Domain.Entitys.Monitor;
using Wsd.Infrastructure.DBUtility;
using Wsd.Infrastructure.Repositories;
using Wsd.AppService.Protocol;

namespace Wsd.AppService.AppServices
{
    /// <summary>
    /// 平台轮询采集。
    ///
    /// 适用场景：设备挂在 USR-DR164 这类"WiFi 转 485"模块后面，屏自己不会往平台推数据，
    /// 只能由平台主动去读。平台按设备的采集间隔，连 DR164 读 0/1 号寄存器（当前温度/湿度）。
    ///
    /// 为什么不保持长连接：一次轮询只有几十毫秒，短连接最省心——
    /// 不用管断线重连、不用管应用池回收，也不会有半开连接卡住。100 台设备按小时轮询，
    /// 平均每分钟不到 2 次连接，完全没压力。
    /// </summary>
    public class PollingAppService
    {
        /// <summary>单轮最多读几台，避免一轮跑太久把定时器拖住。</summary>
        private const int BatchSize = 10;

        /// <summary>单台读取超时（毫秒）。DR164 在局域网里通常 20~50ms 就回了。</summary>
        /// <summary>
        /// 读寄存器等待响应的时间。现场是「网口模块 + 单片机」两段链路：
        /// 9600 波特率下一帧往返约 50ms，但模块建连/串口缓冲会额外占用时间，
        /// 1.5 秒在现场偶发不够（表现为端口可达但读超时），放宽到 2.5 秒。
        /// </summary>
        private const int ReadTimeout = 2500;

        /// <summary>
        /// 读一批到期的设备。返回统计。
        /// force=true 时不看间隔，全部读一遍（页面"全部读一次"用）。
        /// </summary>
        public PollSummary PollDue(int maxDevices = BatchSize, bool force = false)
        {
            var summary = new PollSummary();
            var now = DateTime.Now;

            List<MON_Device> devices;

            using (var db = new WsdDbContext())
            {
                devices = db.MON_Device
                            .Where(d => d.Status == 1
                                        && (d.UplinkMode == WsdConst.UplinkPoll || d.UplinkMode == WsdConst.UplinkBoth)
                                        && d.IpAddress != null && d.IpAddress != "")
                            .OrderBy(d => d.Id)
                            .ToList();

                var due = new List<MON_Device>();

                foreach (var device in devices)
                {
                    int interval = device.IntervalMinutes;
                    if (interval < 1) interval = 1;

                    // 用最后成功采集时间判断是否到期；从没读过就立刻读
                    if (force || !device.LastOnlineTime.HasValue
                        || (now - device.LastOnlineTime.Value).TotalMinutes >= interval)
                    {
                        due.Add(device);
                    }
                }

                summary.Due = due.Count;
                devices = due.Take(maxDevices).ToList();
            }

            foreach (var device in devices)
            {
                var result = PollOne(device.Id, markOnline: true);
                if (result.Success) summary.Success++;
                else summary.Failed++;
            }

            summary.Polled = devices.Count;
            return summary;
        }

        /// <summary>
        /// 读单台设备（页面上的「读一次」）。
        ///
        /// 这是**人工诊断**动作，所以刻意不刷新"最后在线时间"：
        /// 一台离线设备点一下就变在线会误导人——尤其上报型设备，平台能连上它的网口，
        /// 不代表它正在往平台上报数据；定时轮询/主动上报才是判断在线的依据。
        /// 读到的值照样写实时表和历史（那是真实读数），只是不动在线标记。
        /// </summary>
        public PollReadResult PollOnce(int deviceId)
        {
            return PollOne(deviceId, markOnline: false);
        }

        private PollReadResult PollOne(int deviceId, bool markOnline)
        {
            MON_Device device;

            using (var db = new WsdDbContext())
            {
                device = db.MON_Device.FirstOrDefault(d => d.Id == deviceId);
            }

            if (device == null) return PollFail("设备不存在");
            if (string.IsNullOrWhiteSpace(device.IpAddress)) return PollFail("设备没有配置 IP，无法轮询");
            if (device.Status != 1) return PollFail("设备已停用");

            // 页面上的「读一次」不看数据来源：现场排查网络通不通时它最有用。
            // 但要在结果里讲清楚——这类设备平时不会进定时轮询，别让人以为轮询已经在用这些参数。
            string debugTip = device.UplinkMode == WsdConst.UplinkReport
                ? "（数据来源为屏主动上报，本次为手动调试读取，不改变在线状态、也不进入定时轮询）"
                : "（手动调试读取，不改变在线状态；定时轮询仍按采集间隔进行）";

            // 和下发补发抢同一台屏会串包（读到上一条的应答，参数寄存器被当成当前值）。
            // 按设备串行化，详见 DeviceGate 的注释。
            return DeviceGate.Run(device.IpAddress, device.Port, () => PollOneCore(device, debugTip, markOnline));
        }

        private static PollReadResult PollFail(string message)
        {
            return new PollReadResult { Success = false, Message = message };
        }

        private PollReadResult PollOneCore(MON_Device device, string debugTip, bool markOnline)
        {
            try
            {
                int temperature, humidity;
                int[] paramValues;
                string error;

                if (!ReadRegisters(device, out temperature, out humidity, out paramValues, out error))
                {
                    LogHelper.Warn(string.Format("轮询失败 {0}（{1}:{2}）：{3}", device.DeviceNo, device.IpAddress, device.Port, error));
                    return PollFail(error + debugTip);
                }

                // 复用上报那条链：补偿、节流落库都在 Ingest 里。
                // markOnline 决定这次读取算不算"设备在线"（手动读不算）
                new MonitorAppService().Ingest(new List<Common.DtoModel.SensorItem>
                {
                    new Common.DtoModel.SensorItem { BN = device.DeviceNo, DT = WsdConst.DtTemp, V = temperature / 10m },
                    new Common.DtoModel.SensorItem { BN = device.DeviceNo, DT = WsdConst.DtHumi, V = humidity / 10m }
                }, markOnline);

                // 现场有人在屏上按按键改了上下限/补偿时，把改动同步回平台档案
                string syncText = SyncDeviceParameters(device.Id, paramValues);

                // 回给页面的是"刚才真正读到的值"，前端拿它就地刷新读数区，
                // 避免出现"页面显示 60.2、读一次说 60.0"这种自己打自己的情况
                return new PollReadResult
                {
                    Success = true,
                    Message = string.Format("读取成功：温度 {0:0.0}℃ / 湿度 {1:0.0}%RH{2}{3}",
                        temperature / 10m, humidity / 10m, syncText ?? string.Empty, debugTip),
                    Temp = temperature / 10m,
                    Humi = humidity / 10m,
                    CollectTime = DateTime.Now
                };
            }
            catch (Exception ex)
            {
                LogHelper.Warn(string.Format("轮询异常 {0}：{1}", device.DeviceNo, ex.Message));
                return PollFail(ex.Message + debugTip);
            }
        }

        /// <summary>
        /// 现场有人在屏上按按键改了上下限/补偿时，把改动同步回平台档案（以设备为准）。
        ///
        /// 三道防护，缺一不可：
        ///   1) 刚下发 5 分钟内跳过 —— 屏可能还没刷新，读回来的是旧值，同步回来会把刚下发的配置改回去；
        ///   2) 读回全 0、或上限≤下限判为不可信跳过 —— 设备刚上电/固件没实现/通讯中断都会返回全 0，
        ///      没有这道防护会把平台阈值清成 0~0（第一次做这个功能时真踩过）；
        ///   3) 只改档案，不触发重新下发 —— 否则会"设备→平台→设备"来回震荡。
        /// </summary>
        private static string SyncDeviceParameters(int deviceId, int[] paramValues)
        {
            if (paramValues == null || paramValues.Length < 6) return null;

            decimal tempUp = paramValues[0] / 10m;
            decimal tempDown = paramValues[1] / 10m;
            decimal tempOffset = paramValues[2] / 10m;
            decimal humiUp = paramValues[3] / 10m;
            decimal humiDown = paramValues[4] / 10m;
            decimal humiOffset = paramValues[5] / 10m;

            try
            {
                using (var db = new WsdDbContext())
                {
                    var device = db.MON_Device.FirstOrDefault(d => d.Id == deviceId);
                    if (device == null) return null;

                    // 防护 1：刚下发 5 分钟内不比对
                    var lastDownlink = db.MON_Command
                        .Where(c => c.DeviceId == deviceId
                                    && c.CmdType == WsdConst.CmdThreshold
                                    && c.Status == WsdConst.CmdSuccess)
                        .OrderByDescending(c => c.Id)
                        .Select(c => c.AckTime)
                        .FirstOrDefault();

                    if (lastDownlink.HasValue && (DateTime.Now - lastDownlink.Value).TotalMinutes < 5) return null;

                    // 防护 3（主判据）：档案上"改过但还没成功下发到屏"时，不能反向覆盖。
                    // 标记由 DeviceAppService.Save 置 1、PushToDevice 成功后清 0，
                    // 语义明确，不依赖时间戳比较（从没下发过的设备没有下发记录可比）。
                    if (device.ParamsDirty == 1)
                    {
                        HintPendingDownlink(device);
                        return null;
                    }

                    // 防护 3（兜底）：时间比较的判据放在下面"参数是否一致"之后，原因见那处注释。

                    // 防护 2：明显不可信的值不往档案里写
                    bool plausible = !(tempUp == 0m && tempDown == 0m && humiUp == 0m && humiDown == 0m)
                                     && tempUp > tempDown && humiUp > humiDown;

                    if (!plausible)
                    {
                        LogHelper.Warn(string.Format(
                            "设备 {0} 回读参数不可信（温度 {1:0.0}~{2:0.0}，湿度 {3:0.0}~{4:0.0}），本次跳过同步",
                            device.DeviceNo, tempDown, tempUp, humiDown, humiUp));
                        return null;
                    }

                    bool same = device.TempUp == tempUp && device.TempDown == tempDown
                                && device.TempOffset == tempOffset
                                && device.HumiUp == humiUp && device.HumiDown == humiDown
                                && device.HumiOffset == humiOffset;

                    if (same) return null;

                    // 防护 3（兜底）：标记没生效的老数据，退化成时间比较。
                    // 场景：在编辑页把补偿改成 1.5 保存了，但没点「下发到屏」，屏上还是 0；
                    // 这时如果按"以设备为准"同步，刚改的 1.5 会被屏上的旧值冲回 0——
                    // 表现就是"补偿值改了又变回去"。
                    //
                    // 必须放在"参数一致就直接返回"之后：改名称、改区域、改备注同样会推进
                    // UpdateTime，但那不是参数变更。放在前面会把这类保存也报成
                    // "改过参数但还没点下发"，日志里每隔一个采集周期刷一条误导性告警。
                    if (lastDownlink.HasValue && device.UpdateTime.HasValue && device.UpdateTime.Value > lastDownlink.Value)
                    {
                        HintPendingDownlink(device);
                        return null;
                    }

                    string before = DescribeParams(device.TempDown ?? 0m, device.TempUp ?? 0m, device.TempOffset,
                                                   device.HumiDown ?? 0m, device.HumiUp ?? 0m, device.HumiOffset);

                    // 只写指标表（主数据），设备表的旧列交给 DeviceMetricSync 统一派生，
                    // 避免这里手写一遍、别处又写一遍导致两边不一致
                    DeviceMetricSync.SetThresholds(db, device,
                        tempDown, tempUp, tempOffset,
                        humiDown, humiUp, humiOffset);

                    // 注意：这里**不要**刷 device.UpdateTime。
                    // UpdateTime 的语义是"人在编辑页改档案的时间"，同步动作刷新它会让
                    // 防护 3 的判据永远成立/不成立。同步本身有操作日志留痕。

                    if (!DeviceMetricSync.WriteBackLegacy(db, device))
                    {
                        // 没有指标行的设备（自测造的、或指标功能上线前的老数据）：
                        // 直接写旧列，保证"屏上改了参数要同步回来"这件事不因缺指标行而失效
                        device.TempUp = tempUp;
                        device.TempDown = tempDown;
                        device.TempOffset = tempOffset;
                        device.HumiUp = humiUp;
                        device.HumiDown = humiDown;
                        device.HumiOffset = humiOffset;
                        db.SaveChanges();
                    }

                    string after = DescribeParams(tempDown, tempUp, tempOffset, humiDown, humiUp, humiOffset);

                    new SysRepository(db).AddOperLog(new Wsd.Domain.Entitys.System.SYS_OperLog
                    {
                        UserId = 0,
                        UserName = "设备同步",
                        Module = "设备管理",
                        Action = "回读设备参数",
                        Detail = string.Format("设备 {0}（{1}）：{2} → {3}",
                            device.DeviceNo, device.DeviceName, before, after),
                        CreateTime = DateTime.Now
                    });

                    db.SaveChanges();

                    LogHelper.Info(string.Format("设备 {0} 参数回读同步：{1} → {2}", device.DeviceNo, before, after));

                    return " / 已同步屏上参数（" + after + "）";
                }
            }
            catch (Exception ex)
            {
                LogHelper.Warn("回读设备参数失败：" + ex.Message);
                return null;
            }
        }

        /// <summary>已经提示过"档案待下发"的签名，避免每分钟一条日志刷屏</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, string> PendingHint =
            new System.Collections.Concurrent.ConcurrentDictionary<int, string>();

        /// <summary>
        /// 提示"档案改了但没下发"。同一组值只提示一次，改了下一次再提示。
        /// </summary>
        private static void HintPendingDownlink(MON_Device device)
        {
            string sig = string.Format("{0}|{1}|{2}|{3}|{4}|{5}",
                device.TempUp, device.TempDown, device.TempOffset,
                device.HumiUp, device.HumiDown, device.HumiOffset);

            string last;
            if (PendingHint.TryGetValue(device.Id, out last) && last == sig) return;

            PendingHint[device.Id] = sig;

            LogHelper.Warn(string.Format(
                "设备 {0} 的平台档案比屏上新（改过参数但还没点「下发到屏」），本次跳过回读同步：" +
                "平台 温度 {1:0.#}~{2:0.#} 补偿 {3:0.#}；湿度 {4:0.#}~{5:0.#} 补偿 {6:0.#}",
                device.DeviceNo,
                device.TempDown ?? 0m, device.TempUp ?? 0m, device.TempOffset,
                device.HumiDown ?? 0m, device.HumiUp ?? 0m, device.HumiOffset));
        }

        /// <summary>参数摘要，同步日志里用：温度 5~30 补偿 0.7；湿度 30~70 补偿 0.0</summary>
        private static string DescribeParams(decimal tempDown, decimal tempUp, decimal tempOffset,
                                             decimal humiDown, decimal humiUp, decimal humiOffset)
        {
            return string.Format("温度 {0:0.#}~{1:0.#} 补偿 {2:0.#}；湿度 {3:0.#}~{4:0.#} 补偿 {5:0.#}",
                tempDown, tempUp, tempOffset, humiDown, humiUp, humiOffset);
        }

        /// <summary>
        /// 按设备协议读寄存器：一次读 0~7（当前温度、当前湿度、上下限与补偿）。
        /// 固件只实现 0/1 时退回读 2 个，参数同步这一步自动跳过。
        /// 8 号及以上固件没绑定变量（写了也只是存在空寄存器里），平台不读不写；
        /// 屏上的报警是固件自己比较上下限驱动 P4.7 声光，不经过寄存器。
        /// </summary>
        private static bool ReadRegisters(MON_Device device, out int temperature, out int humidity,
                                          out int[] paramValues, out string error)
        {
            temperature = 0;
            humidity = 0;
            paramValues = null;
            error = null;

            int[] values;

            // 正常路径：一次读 0~7，温湿度 + 参数区
            if (TryRead(device, ModbusRtuProtocol.RegisterCurrentTemp, ModbusRtuProtocol.RegisterParamEnd + 1, out values, out error))
            {
                temperature = values[0];
                humidity = values[1];
                paramValues = TakeParams(values);

                return CheckRange(temperature, humidity, ref error);
            }

            // 回退：只读 0~1（老固件只实现当前值）
            if (TryRead(device, ModbusRtuProtocol.RegisterCurrentTemp, 2, out values, out error))
            {
                temperature = values[0];
                humidity = values[1];

                return CheckRange(temperature, humidity, ref error);
            }

            return false;
        }

        /// <summary>从一次读取的结果里取出 2~7 号参数（温上限/温下限/温补偿/湿上限/湿下限/湿补偿）。</summary>
        private static int[] TakeParams(int[] values)
        {
            if (values == null || values.Length < ModbusTcpProtocol.HumiOffset + 1) return null;

            var paramValues = new int[6];
            for (int i = 0; i < 6; i++) paramValues[i] = values[ModbusTcpProtocol.TempUp + i];
            return paramValues;
        }

        /// <summary>脏数据兜底：0xFF 之类说明固件还没实现这些寄存器，别当真值存进去。</summary>
        private static bool CheckRange(int temperature, int humidity, ref string error)
        {
            if (temperature < -400 || temperature > 1200 || humidity < 0 || humidity > 1000)
            {
                error = string.Format("读数超出合理范围（温度 {0:0.0}℃ / 湿度 {1:0.0}%RH），请确认固件 0/1 号寄存器已实现",
                    temperature / 10m, humidity / 10m);
                return false;
            }

            return true;
        }

        /// <summary>读一段保持寄存器（FC03），失败时 error 带原因。</summary>
        private static bool TryRead(MON_Device device, int startAddr, int quantity, out int[] values, out string error)
        {
            values = null;
            error = null;

            int slaveId = device.SlaveId > 0 ? device.SlaveId : 1;
            int port = device.Port > 0 ? device.Port : 8000;

            byte[] request;
            int expectedBytes;

            if (device.Protocol == WsdConst.ProtocolModbusRtu)
            {
                request = ModbusRtuProtocol.BuildReadHolding(slaveId, startAddr, quantity);
                expectedBytes = 5 + quantity * 2;      // 从站+FC+字节数+数据+CRC
            }
            else
            {
                request = ModbusTcpProtocol.BuildReadHolding(slaveId, startAddr, quantity);
                expectedBytes = 9 + quantity * 2;      // MBAP(7)+FC+字节数+数据
            }

            bool useRtu = device.Protocol == WsdConst.ProtocolModbusRtu;

            // 用"校验 + 失败丢掉重来一次"的收发：屏偶尔会把上一条的迟到响应发回来，
            // 表现为"回包字节数与请求不符"，重来一次就能拿到正确回包（见 DeviceTcpClient.SendValidated）
            int[] parsed = null;

            try
            {
                DeviceTcpClient.SendValidated(device.IpAddress, port, request, expectedBytes, response =>
                {
                    string parseError;
                    int[] tmp;

                    bool ok = useRtu
                        ? ModbusRtuProtocol.TryParseReadResponse(response, quantity, out tmp, out parseError)
                        : ModbusTcpProtocol.TryParseReadResponse(response, quantity, out tmp, out parseError);

                    if (ok)
                    {
                        parsed = tmp;
                        return null;
                    }

                    return parseError;
                }, ReadTimeout);

                values = parsed;
                return true;
            }
            catch (InvalidOperationException ex)
            {
                // 连不上 / 两次都错位：把原因原样带出去，日志和页面都能看到
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>一轮轮询的统计。</summary>
    public class PollSummary
    {
        /// <summary>本轮应读（到期）的设备数</summary>
        public int Due { get; set; }

        /// <summary>本轮实际读了几个</summary>
        public int Polled { get; set; }

        public int Success { get; set; }

        public int Failed { get; set; }
    }
}
