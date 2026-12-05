using System;

namespace Wsd.AppService.Protocol
{
    /// <summary>
    /// 现场两种校验：累加和（低字节）+ Modbus CRC16。
    ///
    /// 与中达上位机 `CheckSum.cs` / `CRC.cs` 逐字节等价：
    ///   SUM  = 所有字节相加，取低 8 位
    ///   CRC16 = 多项式 0xA001、初值 0xFFFF 的反序 CRC，返回 [低字节, 高字节]
    /// </summary>
    public static class Checksum
    {
        /// <summary>累加和，取低 8 位。</summary>
        public static byte Sum8(byte[] data, int length)
        {
            if (data == null) return 0;

            int sum = 0;
            for (int i = 0; i < length && i < data.Length; i++)
            {
                sum += data[i];
            }
            return (byte)(sum & 0xFF);
        }

        /// <summary>Modbus CRC16，返回 [低字节, 高字节]。</summary>
        public static byte[] Crc16(byte[] data, int length)
        {
            int crc = 0xFFFF;

            for (int i = 0; i < length && i < data.Length; i++)
            {
                crc ^= data[i];
                for (int j = 0; j < 8; j++)
                {
                    int temp = crc & 1;
                    crc = crc >> 1;
                    crc = crc & 0x7FFF;
                    if (temp == 1) crc = crc ^ 0xA001;
                    crc = crc & 0xFFFF;
                }
            }

            return new byte[] { (byte)(crc & 0xFF), (byte)((crc >> 8) & 0xFF) };
        }

        /// <summary>把字节数组转成大写十六进制（空格分隔），便于日志与页面展示。</summary>
        public static string ToHex(byte[] data, bool withSpace = false)
        {
            if (data == null) return string.Empty;

            var builder = new System.Text.StringBuilder(data.Length * 3);
            for (int i = 0; i < data.Length; i++)
            {
                if (withSpace && i > 0) builder.Append(' ');
                builder.Append(data[i].ToString("X2"));
            }
            return builder.ToString();
        }
    }
}
