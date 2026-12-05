using System;
using System.Collections.Generic;
using System.Linq;
using Wsd.AppService.Protocol;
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
    /// 平台直连下发：把队列里的指令直接发到设备，不等网关。
    ///
    /// 现场两种部署都能用：
    ///   A. 服务器能直连设备（同网段 LED 屏，TCP 8000）→ 平台自己发，发完即知道成败
    ///   B. 设备在 485 后面，只有网关能到 → 关掉直连（参数配置里），由网关来拉指令
    ///
    /// 这个类只负责 C（平台直连）；A/B 由 CommandAppService.TakeOne 负责。
    /// </summary>
    public class DownlinkAppService
    {
        /// <summary>单次最多推几条，避免定时器一轮跑太久。</summary>
        /// <summary>
        /// 单轮最多推几条。定时器每 5 秒跑一轮，每条失败要等满超时（约 1.5 秒），
        /// 20 条一起失败就是 30 秒一轮，远超 5 秒间隔，线程会越堆越多把站点拖死。
        /// 压到 6 条（最坏 9 秒）仍略超间隔，但配合"同一设备只留最新一条"不会长时间堆积。
        /// </summary>
        private const int BatchSize = 6;

        /// <summary>连续失败超过这个次数就不再自动重试，等人去看。</summary>
        private const int MaxRetry = 3;

        /// <summary>
        /// 推送队列里的待下发指令。返回 (成功条数, 失败条数, 跳过条数)。
        /// 定时器每 5 秒调用一次；页面上的"立即下发"也会调一次。
        /// </summary>
        public PushSummary PushPending(int maxCount = BatchSize)
        {
            var summary = new PushSummary();

            if (!SettingsProvider.Current.DirectPushEnabled)
            {
                summary.Skipped = -1;   // -1 表示"直连已关闭"
                return summary;
            }

            List<MON_Command> commands;

            using (var db = new WsdDbContext())
            {
                // 只挑"平台能连上的设备"：上报型设备（UplinkMode=1）根本不响应 Modbus，
                // 平台去连它只有超时；这类设备的指令要留在队列里，等它 POST /BoxData 时顺路取走。
                commands = (from c in db.MON_Command
                            join d in db.MON_Device on c.DeviceId equals d.Id
                            where c.Status == WsdConst.CmdPending
                                  && d.UplinkMode != WsdConst.UplinkReport
                            orderby c.Id
                            select c)
                           .Take(maxCount)
                           .ToList();
            }

            foreach (var command in commands)
            {
                bool ok = PushOne(command.Id);
                if (ok) summary.Success++;
                else summary.Failed++;
            }

            return summary;
        }

        /// <summary>
        /// 只推某台设备的待下发指令（保存设备、调校完成后立刻调用，让操作人马上看到成败）。
        /// </summary>
        public PushSummary PushForDevice(int deviceId)
        {
            var summary = new PushSummary();

            if (!SettingsProvider.Current.DirectPushEnabled)
            {
                summary.Skipped = -1;
                return summary;
            }

            List<int> ids;

            using (var db = new WsdDbContext())
            {
                ids = db.MON_Command
                        .Where(c => c.DeviceId == deviceId && c.Status == WsdConst.CmdPending)
                        .OrderBy(c => c.Id)
                        .Select(c => c.Id)
                        .ToList();
            }

            foreach (var id in ids)
            {
                if (PushOne(id)) summary.Success++;
                else summary.Failed++;
            }

            return summary;
        }

        /// <summary>按指令 Id 推送一条。</summary>
        public bool PushOne(int commandId)
        {
            using (var db = new WsdDbContext())
            {
                var command = db.MON_Command.FirstOrDefault(c => c.Id == commandId);
                if (command == null) return false;
                if (command.Status != WsdConst.CmdPending) return command.Status == WsdConst.CmdSuccess;

                var device = db.MON_Device.FirstOrDefault(d => d.Id == command.DeviceId);
                if (device == null)
                {
                    MarkFailed(db, command, "设备已被删除");
                    return false;
                }

                try
                {
                    var payload = CommandPayload.Parse(command.Payload);
                    if (payload == null)
                    {
                        MarkFailed(db, command, "指令载荷格式不对，无法解析");
                        return false;
                    }

                    // 以设备档案上的当前地址为准：现场改了 IP 之后，队列里的旧指令也能立刻发到新地址，
                    // 不用先删了重建。载荷里的地址只作为兜底（设备档案被清空时用）。
                    string ip = string.IsNullOrWhiteSpace(device.IpAddress) ? payload.Ip : device.IpAddress;
                    int port = device.Port > 0 ? device.Port : payload.Port;

                    if (string.IsNullOrWhiteSpace(ip))
                    {
                        // 没配 IP 不算"失败"：把指令留在队列里，等网关来取。
                        // 只有第一次写说明，否则定时器每 5 秒都会更新一次库（批量建档时很浪费）
                        const string noIpMessage = "设备未配置 IP，留给网关取指令";
                        if (command.AckMessage != noIpMessage)
                        {
                            command.AckMessage = noIpMessage;
                            db.SaveChanges();
                        }
                        return false;
                    }

                    string message;

                    if (payload.Protocol == WsdConst.ProtocolAa55)
                    {
                        message = PushAa55(ip, port, payload);
                    }
                    else
                    {
                        message = PushModbus(ip, port, payload, device.SlaveId, payload.Protocol == WsdConst.ProtocolModbusRtu);
                    }

                    command.Status = WsdConst.CmdSuccess;
                    command.SendTime = DateTime.Now;
                    command.AckTime = DateTime.Now;
                    command.AckMessage = ValueHelper.Truncate(message, 300);
                    db.SaveChanges();

                    LogHelper.Info(string.Format("下发成功 设备 {0} 指令 {1}：{2}", command.DeviceNo, command.Id, message));
                    return true;
                }
                catch (Exception ex)
                {
                    command.RetryCount = command.RetryCount + 1;
                    command.AckMessage = ValueHelper.Truncate(ex.Message, 300);
                    command.AckTime = DateTime.Now;

                    if (command.RetryCount >= MaxRetry)
                    {
                        command.Status = WsdConst.CmdFailed;
                    }
                    // 未到上限的保持"待下发"，下一轮定时器继续试
                    db.SaveChanges();

                    LogHelper.Warn(string.Format("下发失败 设备 {0} 指令 {1}（第 {2} 次）：{3}",
                        command.DeviceNo, command.Id, command.RetryCount, ex.Message));
                    return false;
                }
            }
        }

        /// <summary>AA55：发一帧 26 字节，校验 17 字节回包。</summary>
        private static string PushAa55(string ip, int port, CommandPayload payload)
        {
            if (string.IsNullOrWhiteSpace(payload.FrameHex))
            {
                throw new InvalidOperationException("指令里没有 AA55 帧数据");
            }

            var frame = HexToBytes(payload.FrameHex);
            var response = DeviceTcpClient.Send(ip, port, frame, Aa55Protocol.ResponseLength, 1500);

            string error;
            var reading = Aa55Protocol.ParseResponse(response, out error);
            if (reading == null)
            {
                throw new InvalidOperationException("设备回包校验失败：" + error + "（原始回包 " + Checksum.ToHex(response, true) + "）");
            }

            return "AA55 下发成功，" + reading.ToText();
        }

        /// <summary>
        /// Modbus：逐条写寄存器，每条都校验回包；全部写完后回读参数区比对一次。
        /// useRtu=true 时发 RTU 帧（DR164 透传模式），否则发 TCP 帧（DR164 网关模式）。
        ///
        /// 为什么要回读：FC06 的回包只是"设备收到了这条命令"，不代表它真的改了值
        /// （从站地址写错到别的设备、固件对某些地址静默忽略，都会回一个正常回包）。
        /// 写完用 FC03 再把 0~5 号参数读一遍比对，才能证明屏幕上的上下限/补偿确实变了。
        /// 回读失败或屏固件不支持读参数时，不影响"写入成功"的判定，只在回执里注明。
        /// </summary>
        private static string PushModbus(string ip, int port, CommandPayload payload, int deviceSlaveId, bool useRtu)
        {
            // 和轮询采集抢同一台屏会串包：屏按"一问一答"对号，两边同时连就互相收错回包。
            // 详见 DeviceGate 的注释。
            return DeviceGate.Run(ip, port,
                () => PushModbusCore(ip, port, payload, deviceSlaveId, useRtu));
        }

        private static string PushModbusCore(string ip, int port, CommandPayload payload, int deviceSlaveId, bool useRtu)
        {
            if (payload.Writes == null || payload.Writes.Count == 0)
            {
                throw new InvalidOperationException("指令里没有寄存器写列表");
            }

            int slaveId = payload.SlaveId > 0 ? payload.SlaveId : deviceSlaveId;
            if (slaveId <= 0) slaveId = 1;

            // 参数区（2~7）写完要回读比对；0/1 是当前值，不写也不比
            var paramWrites = payload.Writes
                .Where(w => w.Addr >= ModbusTcpProtocol.TempUp && w.Addr <= ModbusTcpProtocol.HumiOffset)
                .ToList();

            var requests = new List<byte[]>();
            var expected = new List<int>();

            int tid = 1;

            foreach (var write in payload.Writes)
            {
                byte[] frame = useRtu
                    ? ModbusRtuProtocol.BuildWriteSingle(slaveId, write.Addr, write.Value)
                    : ModbusTcpProtocol.BuildWriteSingle(slaveId, write.Addr, write.Value);

                // 同一连接里多帧，事务号逐个递增（部分网关会按 TID 去重）
                if (!useRtu)
                {
                    frame[0] = (byte)(tid >> 8);
                    frame[1] = (byte)(tid & 0xFF);
                    tid++;
                }

                requests.Add(frame);
                expected.Add(useRtu ? 8 : ModbusTcpProtocol.RequestLength);
            }

            int readQty = 0;
            int readMin = 0;

            if (paramWrites.Count > 0)
            {
                readMin = paramWrites.Min(w => w.Addr);
                readQty = paramWrites.Max(w => w.Addr) - readMin + 1;

                byte[] readFrame = useRtu
                    ? ModbusRtuProtocol.BuildReadHolding(slaveId, readMin, readQty)
                    : ModbusTcpProtocol.BuildReadHolding(slaveId, readMin, readQty);

                if (!useRtu)
                {
                    readFrame[0] = (byte)(tid >> 8);
                    readFrame[1] = (byte)(tid & 0xFF);
                }

                requests.Add(readFrame);
                expected.Add(useRtu ? 5 + readQty * 2 : 9 + readQty * 2);
            }

            // 一次连接把所有写 + 一次回读全发完：
            // 现场模块是短连接模式，逐个新建连接会出现「成功/超时」交替，六次写只能成三次
            // 整条序列发两次：第一次若因为残帧顶包失败（写寄存器却收到 0x03 回包），
            // 清掉缓冲再整条重来一次。寄存器写是覆盖式的，重发没有副作用。
            System.Collections.Generic.List<byte[]> responses = null;
            string firstError = null;

            for (int attempt = 1; attempt <= 2; attempt++)
            {
                try
                {
                    // tailMayFail：最后那帧是"回读"，它失败不影响前面的写入结果，
                    // 由下面的 TryReadBack 单独重读一次
                    responses = DeviceTcpClient.SendSequence(ip, port, requests, expected, 1500, 100,
                        tailMayFail: paramWrites.Count > 0);

                    CheckWriteResponses(responses, payload, useRtu);
                    break;
                }
                catch (InvalidOperationException ex)
                {
                    firstError = ex.Message;

                    // 连不上就别重试，等也是白等
                    if (ex.Message.StartsWith("连接 ", StringComparison.Ordinal)) throw;

                    if (attempt == 2)
                    {
                        throw new InvalidOperationException(firstError + "（已重试 1 次）", ex);
                    }

                    DeviceTcpClient.Drain(ip, port);
                    responses = null;
                }
            }

            if (responses == null)
            {
                throw new InvalidOperationException(firstError ?? "下发失败");
            }

            string verify = null;

            if (paramWrites.Count > 0)
            {
                int[] values;
                string error;

                bool parsed = useRtu
                    ? ModbusRtuProtocol.TryParseReadResponse(responses[responses.Count - 1], readQty, out values, out error)
                    : ModbusTcpProtocol.TryParseReadResponse(responses[responses.Count - 1], readQty, out values, out error);

                // 同一连接里的回读帧偶尔拿到的是上一帧的尾巴（"回包字节数与请求不符"）。
                // 这种情况写入其实已经成功，只是读回来对不上——丢掉残帧、重开一条单独再读一次，
                // 还拿不到才认定"屏不支持读参数"，免得回执里永远挂着一句看起来像失败的"回读失败"。
                if (!parsed)
                {
                    int[] retryValues;
                    string retryError;

                    if (TryReadBack(ip, port, slaveId, readMin, readQty, useRtu, out retryValues, out retryError))
                    {
                        values = retryValues;
                        parsed = true;
                    }
                    else if (!string.IsNullOrEmpty(retryError))
                    {
                        error = error + "；重读一次：" + retryError;
                    }
                }

                verify = !parsed
                    ? "回读失败：" + error + "（写入已成功，屏幕可能不支持读参数）"
                    : CompareWritten(values, paramWrites, readMin);
            }

            string message = string.Format("Modbus {0} 下发成功，共写 {1} 个寄存器（从站 {2}）",
                useRtu ? "RTU" : "TCP", payload.Writes.Count, slaveId);

            return string.IsNullOrEmpty(verify) ? message : message + "；" + verify;
        }

        /// <summary>逐帧核对写回包；有一帧不对就抛，由调用方决定要不要重来。</summary>
        private static void CheckWriteResponses(System.Collections.Generic.List<byte[]> responses,
                                                CommandPayload payload, bool useRtu)
        {
            for (int i = 0; i < payload.Writes.Count; i++)
            {
                if (i >= responses.Count)
                {
                    throw new InvalidOperationException(string.Format("第 {0} 帧没有拿到回包", i + 1));
                }

                string error;
                bool ok = useRtu
                    ? ModbusRtuProtocol.TryParseWriteResponse(responses[i], out error)
                    : ModbusTcpProtocol.ParseWriteResponse(responses[i], out error);

                if (!ok)
                {
                    throw new InvalidOperationException(string.Format("写寄存器 {0}（{1}）失败：{2}",
                        payload.Writes[i].Addr, payload.Writes[i].Name, error));
                }
            }
        }

        /// <summary>
        /// 单独重读一次参数区（新开一条连接，内部带"丢掉残帧 + 重试"）。
        /// 只在下发后的回读对不上时调用，用来区分"屏真的不支持读参数"和"只是这一帧错位了"。
        /// </summary>
        private static bool TryReadBack(string ip, int port, int slaveId, int readMin, int readQty,
                                        bool useRtu, out int[] values, out string error)
        {
            values = null;
            error = null;

            int[] parsed = null;

            byte[] frame = useRtu
                ? ModbusRtuProtocol.BuildReadHolding(slaveId, readMin, readQty)
                : ModbusTcpProtocol.BuildReadHolding(slaveId, readMin, readQty);

            int expected = useRtu ? 5 + readQty * 2 : 9 + readQty * 2;

            try
            {
                DeviceTcpClient.SendValidated(ip, port, frame, expected, response =>
                {
                    int[] tmp;
                    string parseError;

                    bool ok = useRtu
                        ? ModbusRtuProtocol.TryParseReadResponse(response, readQty, out tmp, out parseError)
                        : ModbusTcpProtocol.TryParseReadResponse(response, readQty, out tmp, out parseError);

                    if (ok)
                    {
                        parsed = tmp;
                        return null;
                    }

                    return parseError;
                }, 1500);

                values = parsed;
                return parsed != null;
            }
            catch (InvalidOperationException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 比对回读值与写入值。values 是从 readMin 开始连续读回来的一段。
        /// 返回可直接放进回执的说明。
        /// </summary>
        private static string CompareWritten(int[] values, List<RegisterWrite> writes, int readMin)
        {
            var diffs = new List<string>();

            foreach (var write in writes)
            {
                int index = write.Addr - readMin;
                if (index < 0 || index >= values.Length) continue;

                int actual = values[index];
                if (actual != write.Value)
                {
                    diffs.Add(string.Format("{0} 期望 {1} 实际 {2}", write.Name, write.Value, actual));
                }
            }

            return diffs.Count == 0
                ? "回读一致（参数已按新值生效）"
                : "回读不一致：" + string.Join("；", diffs.ToArray());
        }

        private static void MarkFailed(WsdDbContext db, MON_Command command, string message)
        {
            command.Status = WsdConst.CmdFailed;
            command.AckTime = DateTime.Now;
            command.AckMessage = ValueHelper.Truncate(message, 300);
            command.RetryCount = command.RetryCount + 1;
            db.SaveChanges();
        }

        private static byte[] HexToBytes(string hex)
        {
            hex = (hex ?? string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty);
            if (hex.Length % 2 != 0) throw new InvalidOperationException("帧数据长度不是偶数");

            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }
            return bytes;
        }
    }

    /// <summary>推送结果统计。</summary>
    public class PushSummary
    {
        public int Success { get; set; }

        public int Failed { get; set; }

        /// <summary>-1 表示直连已关闭，本次没做任何事</summary>
        public int Skipped { get; set; }

        public bool DirectPushEnabled
        {
            get { return Skipped >= 0; }
        }
    }
}
