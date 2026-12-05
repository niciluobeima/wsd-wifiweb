using System;
using System.Globalization;

namespace Wsd.Common.Helper
{
    /// <summary>
    /// 数值/日期解析与格式化。硬件报文里什么脏值都可能有，这里统一做"不抛异常"的解析。
    /// </summary>
    public static class ValueHelper
    {
        /// <summary>字符串转 decimal，失败返回 null。</summary>
        public static decimal? ToDecimal(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;

            decimal value;
            if (decimal.TryParse(text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out value))
            {
                return value;
            }
            return null;
        }

        public static int ToInt(string text, int defaultValue = 0)
        {
            if (string.IsNullOrWhiteSpace(text)) return defaultValue;

            int value;
            if (int.TryParse(text.Trim(), out value)) return value;
            return defaultValue;
        }

        public static DateTime? ToDateTime(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;

            DateTime value;
            if (DateTime.TryParse(text.Trim(), out value)) return value;
            return null;
        }

        /// <summary>保留 1 位小数（温湿度屏的显示精度）。</summary>
        public static decimal Round1(decimal value)
        {
            return Math.Round(value, 1, MidpointRounding.AwayFromZero);
        }

        public static decimal? Round1(decimal? value)
        {
            if (!value.HasValue) return null;
            return Round1(value.Value);
        }

        /// <summary>数值转显示文本，空值显示 --。</summary>
        public static string Display(decimal? value, string unit = "", int decimals = 1)
        {
            if (!value.HasValue) return "--";
            return value.Value.ToString("F" + decimals, CultureInfo.InvariantCulture) + unit;
        }

        /// <summary>把 0.1 单位的整数换算成正常值（250 → 25.0）。</summary>
        public static decimal FromTenths(int tenths)
        {
            return Math.Round(tenths / 10m, 1, MidpointRounding.AwayFromZero);
        }

        /// <summary>把正常值换算成 0.1 单位的整数（25.3 → 253），用于写 Modbus 寄存器。</summary>
        public static int ToTenths(decimal value)
        {
            return (int)Math.Round(value * 10m, 0, MidpointRounding.AwayFromZero);
        }

        /// <summary>安全截断字符串，避免超长写库报错。</summary>
        public static string Truncate(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text)) return text;
            return text.Length <= maxLength ? text : text.Substring(0, maxLength);
        }
    }
}
