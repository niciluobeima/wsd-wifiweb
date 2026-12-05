using System;
using Wsd.Common.Helper;

namespace Wsd.AppService.Protocol
{
    /// <summary>
    /// AA55 私有帧（温湿度 + 噪音三合一 LED 屏，TCP 默认 8000）。
    ///
    /// 帧格式完全按现场上位机（ZhongdaNew/TeprAndHum/LEDConnect.cs）实现，26 字节：
    ///
    ///   偏移  长度  含义
    ///   0     2     帧头 AA 55
    ///   2     1     固定 0x01
    ///   3     1     数据长度 0x12（18 = 9 个参数 × 2 字节）
    ///   4     2     温度上限   int16 大端，0.1℃
    ///   6     2     温度下限
    ///   8     2     温度补偿   int16 大端，有符号
    ///   10    2     湿度上限   0.1%RH
    ///   12    2     湿度下限
    ///   14    2     湿度补偿   有符号
    ///   16    2     噪音上限   0.1dB
    ///   18    2     噪音下限
    ///   20    2     噪音补偿   有符号
    ///   22    1     累加和（字节 0~21 之和的低 8 位）
    ///   23    2     CRC16（字节 0~22）低字节在前
    ///   25    1     帧尾 0x0A
    ///
    /// 回包 17 字节：
    ///   4~5 温度（/10）、6~7 湿度（/10）、8~9 噪音（/10）、
    ///   10 温度报警、11 湿度报警、12 噪音报警、13 SUM、14~15 CRC、16 = 0x0A
    /// </summary>
    public static class Aa55Protocol
    {
        public const int FrameLength = 26;

        public const int ResponseLength = 17;

        private const byte Header1 = 0xAA;
        private const byte Header2 = 0x55;
        private const byte FixedCode = 0x01;
        private const byte DataLength = 0x12;
        private const byte Tail = 0x0A;

        /// <summary>
        /// 组装参数下发帧。参数单位统一为"正常值"（25.3℃ → 传 25.3），内部乘 10 转 0.1 单位。
        /// 空值按 0 处理，与原上位机一致（原上位机的 Access 表里没填就是 0）。
        /// </summary>
        public static byte[] BuildParameterFrame(
            decimal? tempUp, decimal? tempDown, decimal tempOffset,
            decimal? humiUp, decimal? humiDown, decimal humiOffset,
            decimal? noiseUp, decimal? noiseDown, decimal noiseOffset)
        {
            var frame = new byte[FrameLength];

            frame[0] = Header1;
            frame[1] = Header2;
            frame[2] = FixedCode;
            frame[3] = DataLength;

            int[] values =
            {
                ToTenths(tempUp), ToTenths(tempDown), ToTenths(tempOffset),
                ToTenths(humiUp), ToTenths(humiDown), ToTenths(humiOffset),
                ToTenths(noiseUp), ToTenths(noiseDown), ToTenths(noiseOffset)
            };

            for (int i = 0; i < values.Length; i++)
            {
                // int16 大端：高字节在前（与上位机 BitConverter 取字节后 [1] 先发一致）
                frame[4 + i * 2] = (byte)((values[i] >> 8) & 0xFF);
                frame[5 + i * 2] = (byte)(values[i] & 0xFF);
            }

            frame[22] = Checksum.Sum8(frame, 22);

            var crc = Checksum.Crc16(frame, 23);
            frame[23] = crc[0];
            frame[24] = crc[1];

            frame[25] = Tail;

            return frame;
        }

        /// <summary>
        /// 解析回包。校验不过返回 null 并给出原因（调用方据此判定下发是否真的生效）。
        /// </summary>
        public static Aa55Reading ParseResponse(byte[] response, out string error)
        {
            error = null;

            if (response == null || response.Length < ResponseLength)
            {
                error = "回包长度不足（收到 " + (response == null ? 0 : response.Length) + " 字节，应为 " + ResponseLength + "）";
                return null;
            }

            if (response[16] != Tail)
            {
                error = "回包帧尾不是 0x0A";
                return null;
            }

            if (Checksum.Sum8(response, 13) != response[13])
            {
                error = "回包累加和校验失败";
                return null;
            }

            var crc = Checksum.Crc16(response, 14);
            if (crc[0] != response[14] || crc[1] != response[15])
            {
                error = "回包 CRC16 校验失败";
                return null;
            }

            return new Aa55Reading
            {
                Temperature = ReadSigned(response, 4) / 10m,
                Humidity = ReadSigned(response, 6) / 10m,
                Noise = ReadSigned(response, 8) / 10m,
                TempAlarm = response[10] == 1,
                HumiAlarm = response[11] == 1,
                NoiseAlarm = response[12] == 1
            };
        }

        /// <summary>把正常值转成 0.1 单位的 int16，并夹在 int16 范围内（防脏数据溢出）。</summary>
        private static int ToTenths(decimal? value)
        {
            if (!value.HasValue) return 0;

            decimal scaled = Math.Round(value.Value * 10m, 0, MidpointRounding.AwayFromZero);
            if (scaled > short.MaxValue) return short.MaxValue;
            if (scaled < short.MinValue) return short.MinValue;
            return (int)scaled;
        }

        private static int ReadSigned(byte[] data, int offset)
        {
            int raw = (data[offset] << 8) | data[offset + 1];
            // 转成有符号 int16（负温度、负补偿）
            if (raw > 0x7FFF) raw -= 0x10000;
            return raw;
        }
    }

    /// <summary>AA55 回包解析结果。</summary>
    public class Aa55Reading
    {
        public decimal Temperature { get; set; }

        public decimal Humidity { get; set; }

        public decimal Noise { get; set; }

        public bool TempAlarm { get; set; }

        public bool HumiAlarm { get; set; }

        public bool NoiseAlarm { get; set; }

        public string ToText()
        {
            return string.Format("屏上读数 温度 {0:0.0}℃ / 湿度 {1:0.0}%RH / 噪音 {2:0.0}dB{3}",
                Temperature, Humidity, Noise,
                (TempAlarm || HumiAlarm || NoiseAlarm) ? "（报警中）" : "");
        }
    }
}
