using System;
using System.Collections.Generic;

namespace Wsd.AppService.Protocol
{
    /// <summary>
    /// Modbus RTU 帧（无 MBAP 头，尾部 CRC16）。
    ///
    /// 用在哪里：USR-DR164 配成 **TCP Server 透传**时，平台连上模块后，
    /// 串口侧收到什么就发什么，所以必须发标准 RTU 帧；
    /// DR164 配成 **Modbus 网关（CONVERT）**时用 ModbusTcpProtocol（带 MBAP 头）。
    ///
    /// 帧结构：
    ///   读 03：从站 03 地址H 地址L 数量H 数量L CRC_L CRC_H
    ///   写 06：从站 06 地址H 地址L 值H 值L       CRC_L CRC_H
    ///   响应 03：从站 03 字节数 数据... CRC_L CRC_H
    ///   响应 06：原样回显 8 字节
    /// </summary>
    public static class ModbusRtuProtocol
    {
        /// <summary>
        /// 温湿度屏把「当前温度 / 当前湿度」放在 0、1 两个保持寄存器（0.1 单位，有符号）。
        /// 这是固件约定：0 = 当前温度×10，1 = 当前湿度×10，FC03 可读，与 2~7 号参数区分离。
        /// </summary>
        public const int RegisterCurrentTemp = ModbusTcpProtocol.CurrentTemp;

        public const int RegisterCurrentHumi = ModbusTcpProtocol.CurrentHumi;

        /// <summary>
        /// 参数区最后一个寄存器（7 号，湿度补偿）。
        /// 屏固件 `Modbus.c` 的两个转换函数只映射了 0~7：0/1 当前值，2~7 上下限与补偿。
        /// 8 号及以上没有绑定任何变量（写进去只是存到一个空寄存器里，屏的行为不变），
        /// 所以平台读到这里为止；屏上的报警是固件自己比较上下限驱动 P4.7 声光，不经过寄存器。
        /// </summary>
        public const int RegisterParamEnd = ModbusTcpProtocol.HumiOffset;

        /// <summary>组装读保持寄存器（FC03）。</summary>
        public static byte[] BuildReadHolding(int slaveId, int address, int quantity)
        {
            var frame = new byte[6];
            frame[0] = (byte)(slaveId & 0xFF);
            frame[1] = 0x03;
            frame[2] = (byte)((address >> 8) & 0xFF);
            frame[3] = (byte)(address & 0xFF);
            frame[4] = (byte)((quantity >> 8) & 0xFF);
            frame[5] = (byte)(quantity & 0xFF);

            return AppendCrc(frame);
        }

        /// <summary>组装写单个寄存器（FC06）。</summary>
        public static byte[] BuildWriteSingle(int slaveId, int address, int value)
        {
            var frame = new byte[6];
            frame[0] = (byte)(slaveId & 0xFF);
            frame[1] = 0x06;
            frame[2] = (byte)((address >> 8) & 0xFF);
            frame[3] = (byte)(address & 0xFF);
            frame[4] = (byte)((value >> 8) & 0xFF);
            frame[5] = (byte)(value & 0xFF);

            return AppendCrc(frame);
        }

        /// <summary>
        /// 解析 FC03 响应，返回 int16 数组（已按有符号解释）。
        /// </summary>
        public static bool TryParseReadResponse(byte[] response, int expectedQuantity, out int[] values, out string error)
        {
            values = null;
            error = null;

            int expectedLength = 5 + expectedQuantity * 2;

            if (response == null || response.Length < 5)
            {
                error = "回包长度不足（" + (response == null ? 0 : response.Length) + " 字节）";
                return false;
            }

            if ((response[1] & 0x80) != 0)
            {
                error = ExceptionText(response.Length > 2 ? response[2] : (byte)0);
                return false;
            }

            if (response[1] != 0x03)
            {
                error = "回包功能码不是 0x03（收到 0x" + response[1].ToString("X2") + "）";
                return false;
            }

            if (response[2] != expectedQuantity * 2)
            {
                error = "回包字节数与请求不符（" + response[2] + " ≠ " + expectedQuantity * 2 + "）";
                return false;
            }

            if (response.Length < expectedLength)
            {
                error = "回包被截断（" + response.Length + " < " + expectedLength + "）";
                return false;
            }

            // 校验 CRC（最后两字节）
            if (!CheckCrc(response, expectedLength - 2))
            {
                error = "回包 CRC 校验失败";
                return false;
            }

            values = new int[expectedQuantity];
            for (int i = 0; i < expectedQuantity; i++)
            {
                int raw = (response[3 + i * 2] << 8) | response[4 + i * 2];
                if (raw > 0x7FFF) raw -= 0x10000;
                values[i] = raw;
            }

            return true;
        }

        /// <summary>校验 FC06 响应（原样回显 8 字节）。</summary>
        public static bool TryParseWriteResponse(byte[] response, out string error)
        {
            error = null;

            if (response == null || response.Length < 8)
            {
                error = "回包长度不足（" + (response == null ? 0 : response.Length) + " 字节，应为 8）";
                return false;
            }

            if ((response[1] & 0x80) != 0)
            {
                error = ExceptionText(response.Length > 2 ? response[2] : (byte)0);
                return false;
            }

            if (response[1] != 0x06)
            {
                error = "回包功能码不是 0x06（收到 0x" + response[1].ToString("X2") + "）";
                return false;
            }

            if (!CheckCrc(response, 6))
            {
                error = "回包 CRC 校验失败";
                return false;
            }

            return true;
        }

        /// <summary>把异常码翻译成人话，现场看回执就知道该查什么。</summary>
        public static string ExceptionText(byte code)
        {
            switch (code)
            {
                case 0x01: return "设备返回异常 01：非法功能码";
                case 0x02: return "设备返回异常 02：非法寄存器地址（固件可能还没有 0/1 号当前值寄存器）";
                case 0x03: return "设备返回异常 03：非法数据值";
                case 0x04: return "设备返回异常 04：从站故障";
                default: return "设备返回异常码 0x" + code.ToString("X2");
            }
        }

        private static byte[] AppendCrc(byte[] body)
        {
            var crc = Checksum.Crc16(body, body.Length);
            var frame = new byte[body.Length + 2];
            Array.Copy(body, frame, body.Length);
            frame[body.Length] = crc[0];      // 低字节在前
            frame[body.Length + 1] = crc[1];
            return frame;
        }

        private static bool CheckCrc(byte[] frame, int bodyLength)
        {
            if (frame.Length < bodyLength + 2) return false;
            var crc = Checksum.Crc16(frame, bodyLength);
            return crc[0] == frame[bodyLength] && crc[1] == frame[bodyLength + 1];
        }
    }
}
