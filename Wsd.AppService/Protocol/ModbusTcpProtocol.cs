using System;
using System.Collections.Generic;
using Wsd.Common.DtoModel;

namespace Wsd.AppService.Protocol
{
    /// <summary>
    /// Modbus TCP 单寄存器写（功能码 06），与上位机 `SendRegisterAddressOne` 等价。
    ///
    /// 12 字节报文：
    ///   01 00 | 00 00 | 00 06 | UID | 06 | 地址高 地址低 | 值高 值低
    ///   └TID┘ └PID┘  └长度┘  └从站┘ └FC┘
    ///
    /// 寄存器映射（现场屏固件约定，2026-11-25 按用户提供的固件表对齐）：
    ///   0  当前温度（只读）      1  当前湿度（只读）
    ///   2  温度上限              3  温度下限           4  温度补偿
    ///   5  湿度上限              6  湿度下限           7  湿度补偿
    ///   其余地址固件不允许系统改写，平台不读也不写。
    ///
    /// 值统一 0.1 单位、有符号 int16（补偿为负时按补码写，例如 -0.5℃ → 0xFFFB）。
    /// </summary>
    public static class ModbusTcpProtocol
    {
        /// <summary>当前温度（0.1℃，只读，轮询用）</summary>
        public const int CurrentTemp = 0;

        /// <summary>当前湿度（0.1%RH，只读，轮询用）</summary>
        public const int CurrentHumi = 1;

        public const int TempUp = 2;
        public const int TempDown = 3;
        public const int TempOffset = 4;
        public const int HumiUp = 5;
        public const int HumiDown = 6;
        public const int HumiOffset = 7;

        /// <summary>
        /// 写保护寄存器（0xAA55 解锁）。本现场屏固件没有这个寄存器，
        /// 且明确"其他地址系统软件不可改"，所以平台不写 29 号，仅保留常量备查。
        /// </summary>
        public const int WriteProtect = 29;

        public const int WriteProtectValue = 0xAA55;

        public const int RequestLength = 12;

        /// <summary>组装读保持寄存器（FC03）。DR164 网关模式下平台轮询用。</summary>
        public static byte[] BuildReadHolding(int slaveId, int address, int quantity)
        {
            var frame = new byte[12];
            frame[0] = 0x01;
            frame[1] = 0x00;
            frame[2] = 0x00;
            frame[3] = 0x00;
            frame[4] = 0x00;
            frame[5] = 0x06;
            frame[6] = (byte)(slaveId & 0xFF);
            frame[7] = 0x03;
            frame[8] = (byte)((address >> 8) & 0xFF);
            frame[9] = (byte)(address & 0xFF);
            frame[10] = (byte)((quantity >> 8) & 0xFF);
            frame[11] = (byte)(quantity & 0xFF);
            return frame;
        }

        /// <summary>解析 FC03 响应（MBAP 头 + 字节数 + 数据）。</summary>
        public static bool TryParseReadResponse(byte[] response, int expectedQuantity, out int[] values, out string error)
        {
            values = null;
            error = null;

            if (response == null || response.Length < 9)
            {
                error = "回包长度不足（" + (response == null ? 0 : response.Length) + " 字节）";
                return false;
            }

            if ((response[7] & 0x80) != 0)
            {
                error = ModbusRtuProtocol.ExceptionText(response.Length > 8 ? response[8] : (byte)0);
                return false;
            }

            if (response[7] != 0x03)
            {
                error = "回包功能码不是 0x03（收到 0x" + response[7].ToString("X2") + "）";
                return false;
            }

            int byteCount = response[8];
            if (byteCount != expectedQuantity * 2)
            {
                error = "回包字节数与请求不符（" + byteCount + " ≠ " + expectedQuantity * 2 + "）";
                return false;
            }

            if (response.Length < 9 + byteCount)
            {
                error = "回包被截断（" + response.Length + " < " + (9 + byteCount) + "）";
                return false;
            }

            values = new int[expectedQuantity];
            for (int i = 0; i < expectedQuantity; i++)
            {
                int raw = (response[9 + i * 2] << 8) | response[10 + i * 2];
                if (raw > 0x7FFF) raw -= 0x10000;
                values[i] = raw;
            }

            return true;
        }

        /// <summary>组装单寄存器写报文。</summary>
        public static byte[] BuildWriteSingle(int slaveId, int address, int value)
        {
            var frame = new byte[RequestLength];

            frame[0] = 0x01;   // 事务号高
            frame[1] = 0x00;   // 事务号低
            frame[2] = 0x00;   // 协议号
            frame[3] = 0x00;
            frame[4] = 0x00;   // 后续字节数 = 6
            frame[5] = 0x06;
            frame[6] = (byte)(slaveId & 0xFF);
            frame[7] = 0x06;   // 写单个寄存器
            frame[8] = (byte)((address >> 8) & 0xFF);
            frame[9] = (byte)(address & 0xFF);
            frame[10] = (byte)((value >> 8) & 0xFF);
            frame[11] = (byte)(value & 0xFF);

            return frame;
        }

        /// <summary>
        /// 校验写寄存器回包。成功回包是原样回显 12 字节；
        /// 异常回包功能码最高位置 1（0x86），后跟异常码。
        /// </summary>
        public static bool ParseWriteResponse(byte[] response, out string error)
        {
            error = null;

            if (response == null || response.Length < 9)
            {
                error = "回包长度不足（收到 " + (response == null ? 0 : response.Length) + " 字节）";
                return false;
            }

            if ((response[7] & 0x80) != 0)
            {
                error = "设备返回异常码 0x" + response[8].ToString("X2");
                return false;
            }

            if (response[7] != 0x06)
            {
                error = "回包功能码不是 0x06（收到 0x" + response[7].ToString("X2") + "）";
                return false;
            }

            return true;
        }

        /// <summary>
        /// 生成完整的有序写列表。
        ///
        /// withWriteProtect=true 时先写 29 号寄存器（0xAA55）解锁——只有部分屏有这道保护
        /// （例如中达的三合一屏）。本项目的温湿度屏固件没有这个寄存器，
        /// 默认不写：发过去要么被忽略、要么被严格的固件回异常码 02，导致整条下发失败。
        /// </summary>
        public static List<RegisterWrite> BuildWrites(
            int slaveId,
            decimal? tempUp, decimal? tempDown, decimal tempOffset,
            decimal? humiUp, decimal? humiDown, decimal humiOffset)
        {
            var writes = new List<RegisterWrite>();

            // 按固件表的地址升序写：2 温度上限 / 3 温度下限 / 4 温度补偿
            //                      5 湿度上限 / 6 湿度下限 / 7 湿度补偿
            // 不写 29 号写保护：本现场固件没有这个寄存器，且明确其余地址不允许系统改写。
            Add(writes, TempUp, tempUp, "温度上限(0.1℃)");
            Add(writes, TempDown, tempDown, "温度下限(0.1℃)");

            // 温度补偿为 0 也要写：现场可能刚从非 0 改回 0，不写就清不掉
            writes.Add(new RegisterWrite { Addr = TempOffset, Value = ToTenths(tempOffset), Name = "温度补偿(0.1℃)" });

            Add(writes, HumiUp, humiUp, "湿度上限(0.1%RH)");
            Add(writes, HumiDown, humiDown, "湿度下限(0.1%RH)");
            writes.Add(new RegisterWrite { Addr = HumiOffset, Value = ToTenths(humiOffset), Name = "湿度补偿(0.1%RH)" });

            return writes;
        }

        /// <summary>正常值 → 0.1 单位 int16（返回有符号 int，写帧时取低 16 位）。</summary>
        public static int ToTenths(decimal value)
        {
            decimal scaled = Math.Round(value * 10m, 0, MidpointRounding.AwayFromZero);
            if (scaled > short.MaxValue) return short.MaxValue;
            if (scaled < short.MinValue) return short.MinValue;
            return (int)scaled;
        }

        private static void Add(List<RegisterWrite> writes, int address, decimal? value, string name)
        {
            if (!value.HasValue) return;
            writes.Add(new RegisterWrite { Addr = address, Value = ToTenths(value.Value), Name = name });
        }
    }
}
