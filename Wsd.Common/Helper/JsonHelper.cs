using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace Wsd.Common.Helper
{
    /// <summary>
    /// JSON 序列化统一出口。camelCase 输出，前端拿到的字段名与 C# 属性名只差首字母大小写。
    /// </summary>
    public static class JsonHelper
    {
        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            DateFormatString = "yyyy-MM-dd HH:mm:ss",
            NullValueHandling = NullValueHandling.Ignore,
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore
        };

        public static string ToJson(object obj)
        {
            return JsonConvert.SerializeObject(obj, Settings);
        }

        /// <summary>反序列化，失败返回 null（不抛）。</summary>
        public static T ToObject<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JsonConvert.DeserializeObject<T>(json);
            }
            catch
            {
                return null;
            }
        }
    }
}
