using System;
using System.Collections.Generic;
using Wsd.AppService.Settings;
using Wsd.Common.Const;
using Wsd.Common.DtoModel;
using Wsd.Common.Helper;
using Wsd.Domain.Entitys.Monitor;

namespace Wsd.AppService.Protocol
{
    /// <summary>
    /// 把"设备当前的阈值/补偿"翻译成一条可执行的下发指令。
    ///
    /// 两种协议产出不同：
    ///   AA55   → 一帧 26 字节，9 个参数一次写完（对应上位机 LEDConnect 的做法）
    ///   Modbus → 一串有序的寄存器写（29 号写保护在最前，随后 0~5 号上下限与补偿）
    ///
    /// 平台把结果存进 MON_Command.Payload；后续无论是"平台直连下发"还是"网关来取"，
    /// 都直接用这份载荷，不需要再算一遍，避免两边算法不一致。
    /// </summary>
    public static class DownlinkPayloadBuilder
    {
        /// <summary>
        /// HTTP 上报通道用的参数值：按寄存器升序 2~7 用竖线分隔。
        ///   温上限 | 温下限 | 温补偿 | 湿上限 | 湿下限 | 湿补偿
        /// 例如 <c>30|5|0.7|70|30|0</c>。
        ///
        /// 为什么用寄存器顺序而不是"指标顺序"：固件把第 n 段直接写到第 n+2 号寄存器，
        /// 不用再记一套映射；空段（连续两个竖线）表示"这一项不动"，沿用 wsyweb 的约定。
        /// </summary>
        public static string BuildParamValue(MON_Device device)
        {
            return string.Join("|", new[]
            {
                Fmt(device.TempUp),
                Fmt(device.TempDown),
                Fmt(device.TempOffset),
                Fmt(device.HumiUp),
                Fmt(device.HumiDown),
                Fmt(device.HumiOffset)
            });
        }

        private static string Fmt(decimal? value)
        {
            // 平台没设的值留空：设备收到空段就保持原值不动
            if (!value.HasValue) return string.Empty;

            return value.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>生成指令载荷 JSON。</summary>
        public static string BuildPayload(MON_Device device)
        {
            string frameHex = null;
            List<RegisterWrite> writes = new List<RegisterWrite>();

            if (device.Protocol == WsdConst.ProtocolAa55)
            {
                frameHex = Checksum.ToHex(BuildAa55Frame(device));
            }
            else
            {
                // Modbus 两种帧格式（TCP / RTU）写的内容完全一样，区别只在组帧方式，
                // 由下发时按 protocol 决定，所以载荷里只放"写什么"
                writes = BuildModbusWrites(device);
            }

            var payload = new
            {
                protocol = device.Protocol == WsdConst.ProtocolAa55
                    ? WsdConst.ProtocolAa55
                    : (device.Protocol == WsdConst.ProtocolModbusRtu ? WsdConst.ProtocolModbusRtu : WsdConst.ProtocolModbus),
                ip = device.IpAddress,
                port = device.Port,
                slaveId = device.SlaveId,
                frame = frameHex,
                writes = writes,
                text = BuildText(device)
            };

            return JsonHelper.ToJson(payload);
        }

        /// <summary>AA55 参数帧（26 字节）。</summary>
        public static byte[] BuildAa55Frame(MON_Device device)
        {
            // 本项目只接温湿度屏，AA55 帧里的噪音三个字段固定给 0
            return Aa55Protocol.BuildParameterFrame(
                device.TempUp, device.TempDown, device.TempOffset,
                device.HumiUp, device.HumiDown, device.HumiOffset,
                null, null, 0m);
        }

        /// <summary>Modbus 有序写列表。</summary>
        public static List<RegisterWrite> BuildModbusWrites(MON_Device device)
        {
            return ModbusTcpProtocol.BuildWrites(
                device.SlaveId,
                device.TempUp, device.TempDown, device.TempOffset,
                device.HumiUp, device.HumiDown, device.HumiOffset);
        }

        /// <summary>人类可读摘要，写进日志、回执和下发记录页。</summary>
        public static string BuildText(MON_Device device)
        {
            return string.Format(
                "温度 {0}~{1}℃ 补偿 {2:0.0}；湿度 {3}~{4}%RH 补偿 {5:0.0}",
                device.TempDown.HasValue ? device.TempDown.Value.ToString("0.0") : "-",
                device.TempUp.HasValue ? device.TempUp.Value.ToString("0.0") : "-",
                device.TempOffset,
                device.HumiDown.HasValue ? device.HumiDown.Value.ToString("0.0") : "-",
                device.HumiUp.HasValue ? device.HumiUp.Value.ToString("0.0") : "-",
                device.HumiOffset);
        }
    }
}
