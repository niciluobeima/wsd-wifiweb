using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web;
using Newtonsoft.Json;
using Wsd.Common.Helper;

namespace Wsd.Web.Helper
{
    /// <summary>
    /// 入参兜底读取：表单 / JSON / 手工装配三条路。
    ///
    /// 背景：页面上 fetch 提交的是 application/x-www-form-urlencoded，
    /// 正常情况下 MVC 默认绑定器就能绑出对象。现场实测出现过
    /// “表单里 22 个字段都在（日志有记录），绑定结果却是 null” 的情况，
    /// 接着服务层访问属性就抛 NullReference，报错跟真实原因完全不搭。
    ///
    /// 所以这里不去猜绑定器为什么失手，而是：绑定结果为空时
    ///   1. 请求体是 JSON → 自己反序列化
    ///   2. 请求体是表单 → 按属性名反射装一遍（大小写不敏感）
    /// 两条兜底都不成立才返回 null，由调用方给出可读提示。
    /// </summary>
    public static class RequestModelHelper
    {
        /// <summary>
        /// 绑定结果为空时，按请求体类型自己装一个出来。
        /// 成功返回对象；既不是 JSON 也没有表单字段时返回 null。
        /// </summary>
        public static T Resolve<T>(HttpRequestBase request, T model) where T : class
        {
            if (model != null) return model;
            if (request == null) return null;

            var contentType = request.ContentType ?? string.Empty;
            if (contentType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ReadJson<T>(request);
            }

            return ReadForm<T>(request);
        }

        /// <summary>兼容旧调用名。</summary>
        public static T ReadIfNull<T>(HttpRequestBase request, T model) where T : class
        {
            return Resolve(request, model);
        }

        #region JSON

        private static T ReadJson<T>(HttpRequestBase request) where T : class
        {
            try
            {
                if (request.InputStream.CanSeek) request.InputStream.Position = 0;

                using (var reader = new StreamReader(request.InputStream, Encoding.UTF8))
                {
                    var body = reader.ReadToEnd();
                    if (string.IsNullOrWhiteSpace(body)) return null;

                    return JsonConvert.DeserializeObject<T>(body);
                }
            }
            catch (Exception ex)
            {
                LogHelper.Warn("请求体 JSON 解析失败：" + ex.Message);
                return null;
            }
        }

        #endregion

        #region 表单

        /// <summary>
        /// 按属性名把表单字段装进对象。
        /// 表单里没有的键保留类里的默认值（例如 UplinkMode 默认 1、端口默认 8000）。
        /// </summary>
        private static T ReadForm<T>(HttpRequestBase request) where T : class
        {
            var form = request.Form;
            if (form == null || form.Count == 0) return null;

            T model;
            try
            {
                model = Activator.CreateInstance<T>();
            }
            catch (Exception ex)
            {
                LogHelper.Warn("创建 " + typeof(T).Name + " 失败：" + ex.Message);
                return null;
            }

            bool any = false;

            foreach (var prop in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!prop.CanWrite) continue;

                // NameValueCollection 的索引器本身就是大小写不敏感的
                string raw = form[prop.Name];
                if (raw == null) continue;

                any = true;

                object value;
                if (!TryConvert(raw, prop.PropertyType, out value)) continue;

                try
                {
                    prop.SetValue(model, value, null);
                }
                catch (Exception ex)
                {
                    LogHelper.Warn(string.Format("字段 {0} 赋值失败（原始值「{1}」）：{2}", prop.Name, raw, ex.Message));
                }
            }

            return any ? model : null;
        }

        /// <summary>
        /// 字符串 → 目标类型。空字符串按 MVC 的习惯转成 null（值类型则保持默认值）。
        /// </summary>
        private static bool TryConvert(string raw, Type targetType, out object value)
        {
            value = null;

            var underlying = Nullable.GetUnderlyingType(targetType) ?? targetType;

            if (underlying == typeof(string))
            {
                value = string.IsNullOrWhiteSpace(raw) ? null : raw;
                return true;
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                // 空值给可空类型 → null；给不可空值类型 → 不动，保持类里的默认值
                return Nullable.GetUnderlyingType(targetType) != null;
            }

            raw = raw.Trim();

            try
            {
                if (underlying == typeof(int))
                {
                    value = int.Parse(raw, CultureInfo.InvariantCulture);
                    return true;
                }
                if (underlying == typeof(long))
                {
                    value = long.Parse(raw, CultureInfo.InvariantCulture);
                    return true;
                }
                if (underlying == typeof(decimal))
                {
                    value = decimal.Parse(raw, CultureInfo.InvariantCulture);
                    return true;
                }
                if (underlying == typeof(double))
                {
                    value = double.Parse(raw, CultureInfo.InvariantCulture);
                    return true;
                }
                if (underlying == typeof(bool))
                {
                    value = raw == "1" || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
                    return true;
                }
                if (underlying == typeof(DateTime))
                {
                    value = DateTime.Parse(raw, CultureInfo.InvariantCulture);
                    return true;
                }
                if (underlying.IsEnum)
                {
                    value = Enum.Parse(underlying, raw, true);
                    return true;
                }
            }
            catch (Exception ex)
            {
                LogHelper.Warn(string.Format("字段值「{0}」转成 {1} 失败：{2}", raw, underlying.Name, ex.Message));
                return false;
            }

            // 其它类型（数组、集合）交给默认值，不在这里硬转
            return false;
        }

        /// <summary>排障用：把表单里实际收到的键名列出来，写进日志。</summary>
        public static string DescribeForm(HttpRequestBase request)
        {
            if (request == null) return "(无请求)";

            var form = request.Form;
            if (form == null || form.Count == 0) return "(表单为空)";

            var keys = new List<string>();
            foreach (string key in form.AllKeys) keys.Add(key);

            return string.Join(",", keys.ToArray());
        }

        #endregion
    }
}
