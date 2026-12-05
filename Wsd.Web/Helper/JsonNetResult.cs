using System;
using System.Web.Mvc;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace Wsd.Web.Helper
{
    /// <summary>
    /// 用 Newtonsoft 输出 JSON 的 ActionResult。
    /// MVC 自带的 Json() 走 JavaScriptSerializer，日期格式和大小写都不好控制，
    /// 统一换成这个：camelCase + yyyy-MM-dd HH:mm:ss，前端拿到的字段名规则一致。
    /// </summary>
    public class JsonNetResult : JsonResult
    {
        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            DateFormatString = "yyyy-MM-dd HH:mm:ss",
            NullValueHandling = NullValueHandling.Ignore,
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
            MaxDepth = 32
        };

        public JsonNetResult()
        {
            JsonRequestBehavior = JsonRequestBehavior.AllowGet;
        }

        public JsonNetResult(object data) : this()
        {
            Data = data;
        }

        /// <summary>
        /// 与页面输出完全一致的序列化入口。
        /// 全局异常处理里也用它，保证"出错时的 JSON"和"正常时的 JSON"字段规则一样。
        /// </summary>
        public static string Serialize(object data)
        {
            return data == null ? "null" : JsonConvert.SerializeObject(data, Settings);
        }

        public override void ExecuteResult(ControllerContext context)
        {
            if (context == null) throw new ArgumentNullException("context");

            var response = context.HttpContext.Response;
            response.ContentType = "application/json";
            response.ContentEncoding = System.Text.Encoding.UTF8;

            if (Data != null)
            {
                response.Write(Serialize(Data));
            }
        }
    }
}
