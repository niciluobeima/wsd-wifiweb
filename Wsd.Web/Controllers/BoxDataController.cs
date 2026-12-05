using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Mvc;
using Newtonsoft.Json;
using Wsd.AppService.AppServices;
using Wsd.Common.Const;
using Wsd.Common.DtoModel;
using Wsd.Common.Helper;
using Wsd.Web.Filter;

namespace Wsd.Web.Controllers
{
    /// <summary>
    /// 硬件上报接口：POST /BoxData
    ///
    /// 请求体（两种写法都认）：
    ///   数组：[{"BN":"1","DT":"3","V":25.3},{"BN":"1","DT":"4","V":53.3}]
    ///   单对象：{"BN":"1","DT":"3","V":25.3}
    ///
    /// 响应有两种，按请求切换：
    ///
    ///   ① 纯文本（默认，兼容上一代固件）
    ///      成功 "0x00" / 失败 "0xFF"
    ///
    ///   ② JSON（带 ?fmt=json，或请求头 Accept: application/json）
    ///      成功：{"success":true}
    ///      成功且有待下发指令：{"success":true,"i":12,"t":"p","v":"30|5|0.7|70|30|0","x":300}
    ///      字段压成单字母，8051 不用 JSON 库也能取值：
    ///        i = 指令 Id（回执时带回来）、t = 类型（p = 参数）、
    ///        v = 参数值（按寄存器 2~7 升序，竖线分隔，空段表示该项不改）、x = 有效秒数
    ///      —— 这就是"设备上报时顺路取件"：平台从不主动连设备，
    ///         设备在线时指令最多延迟一个上报周期生效。
    ///
    /// 状态码约定：
    ///   200 处理完成（个别数据被忽略也算成功）
    ///   503 服务端故障（数据库不可用等），此时设备应缓存后重试
    ///
    /// 指令只在 200 且能定位到唯一设备时才捎带：400/503 设备会重发，
    /// 重发时再带一遍会导致同一条指令被执行多次。
    ///
    /// 这个接口是匿名的：现场固件没有账号体系，靠内网隔离保证安全。
    /// 如果服务器暴露到公网，必须在 IIS 或防火墙上限制来源 IP。
    /// </summary>
    [AllowAnonymous]
    public class BoxDataController : Controller
    {
        /// <summary>接收入口。GET 只给说明，真正收数走 POST。</summary>
        public ActionResult Index()
        {
            if (!string.Equals(Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                Response.StatusCode = 405;
                return Content("数据上报接口：请使用 POST 提交 JSON 数组，例如 " +
                               "[{\"BN\":\"1\",\"DT\":\"3\",\"V\":25.3},{\"BN\":\"1\",\"DT\":\"4\",\"V\":53.3}]。" +
                               "成功返回 0x00，失败返回 0xFF。", "text/plain", Encoding.UTF8);
            }

            try
            {
                string body;
                using (var reader = new StreamReader(Request.InputStream, Encoding.UTF8))
                {
                    body = reader.ReadToEnd();
                }

                if (string.IsNullOrWhiteSpace(body))
                {
                    // 空包也回成功：固件探活时可能发空 body，没必要让它报错重试
                    return PlainText("0x00");
                }

                var items = ParseItems(body);
                if (items == null)
                {
                    LogHelper.Warn("上报报文无法解析：" + ValueHelper.Truncate(body, 200));
                    return PlainText("0x00");
                }

                var result = new MonitorAppService().Ingest(items);

                if (result.Ignored > 0 || result.Details.Count > 0)
                {
                    LogHelper.Info(string.Format("上报完成：接收 {0} 条，忽略 {1} 条；{2}",
                        result.Accepted, result.Ignored, string.Join("；", result.Details)));
                }

                // 老固件/老网桥只认 "0x00"，默认保持原样；要捎带指令才切 JSON
                if (!WantJson())
                {
                    return PlainText("0x00");
                }

                var response = new Dictionary<string, object> { { "success", true } };

                // 只有这一包数据能定位到唯一设备时才捎带指令：
                // 一包混了两台设备就分不清该给谁，宁可让它下次单独上报
                string deviceNo = ResolveSingleDeviceNo(items);
                if (!string.IsNullOrEmpty(deviceNo))
                {
                    var cmd = new CommandAppService().TakeOne(deviceNo);
                    if (cmd != null)
                    {
                        AppendCommand(response, cmd);
                    }
                }

                return Json(response, JsonRequestBehavior.AllowGet);
            }
            catch (Exception ex)
            {
                LogHelper.Error("上报处理失败", ex);
                Response.StatusCode = 503;   // 让设备知道"不是报文的问题，稍后重试"
                return WantJson()
                    ? (ActionResult)Json(new Dictionary<string, object> { { "success", false }, { "msg", "服务端异常，请稍后重试" } }, JsonRequestBehavior.AllowGet)
                    : PlainText("0xFF");
            }
        }

        /// <summary>
        /// 客户端要 JSON 响应吗？
        /// 显式带 ?fmt=json，或者 Accept 里写了 application/json 都算。
        /// 默认 false —— 现场网桥/固件只认 "0x00"，不能因为升级平台就让它全部报错重发。
        /// </summary>
        private bool WantJson()
        {
            string fmt = Request.QueryString["fmt"];
            if (!string.IsNullOrEmpty(fmt) && fmt.Equals("json", StringComparison.OrdinalIgnoreCase)) return true;

            var accepts = Request.AcceptTypes;
            if (accepts != null)
            {
                foreach (var type in accepts)
                {
                    if (type != null && type.IndexOf("application/json", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 这一包数据是不是只属于一台设备？是就返回它的编号，否则 null。
        /// 一包混多台设备时无从判断指令该给谁，宁可这次不带。
        /// </summary>
        private static string ResolveSingleDeviceNo(List<SensorItem> items)
        {
            if (items == null) return null;

            string no = null;
            foreach (var item in items)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.BN)) continue;

                if (no == null) { no = item.BN.Trim(); continue; }
                if (!string.Equals(no, item.BN.Trim(), StringComparison.OrdinalIgnoreCase)) return null;
            }

            return no;
        }

        /// <summary>
        /// 把指令压成 4 个单字母字段塞进响应体。
        ///   i = 指令 Id（回执带回来）、t = 类型（p = 参数）、
        ///   v = 参数值（按寄存器 2~7 升序，竖线分隔）、x = 有效秒数
        /// 没有指令时这四个字段不出现，设备只认 success 就行。
        /// </summary>
        private static void AppendCommand(Dictionary<string, object> body, CommandDto cmd)
        {
            body["i"] = cmd.Id;
            body["t"] = "p";
            body["v"] = cmd.ParamValue ?? string.Empty;
            body["x"] = WsdConst.CmdTtlSeconds;
        }

        /// <summary>
        /// 解析上报报文。兼容三种写法：
        ///   1. 标准数组（推荐）
        ///   2. 单个对象（老固件只发一台设备时常见）
        ///   3. {"data":[...]} 包一层（有的网关会这么包）
        /// 解析不出来返回 null，由调用方当作"空包"处理。
        /// </summary>
        private static List<SensorItem> ParseItems(string body)
        {
            var settings = new JsonSerializerSettings
            {
                // 单个字段类型不对（比如 V 传了 "abc"）时跳过该字段，不要让整包失败
                Error = delegate(object sender, Newtonsoft.Json.Serialization.ErrorEventArgs args)
                {
                    args.ErrorContext.Handled = true;
                }
            };

            body = body.Trim();

            try
            {
                if (body.StartsWith("["))
                {
                    return JsonConvert.DeserializeObject<List<SensorItem>>(body, settings);
                }

                if (body.StartsWith("{"))
                {
                    // 先试 {"data":[...]}
                    var wrapper = JsonConvert.DeserializeObject<SensorWrapper>(body, settings);
                    if (wrapper != null && wrapper.data != null && wrapper.data.Count > 0)
                    {
                        return wrapper.data;
                    }

                    var single = JsonConvert.DeserializeObject<SensorItem>(body, settings);
                    if (single != null) return new List<SensorItem> { single };
                }
            }
            catch (Exception ex)
            {
                LogHelper.Warn("解析上报报文异常：" + ex.Message);
            }

            return null;
        }

        private class SensorWrapper
        {
            public List<SensorItem> data { get; set; }
        }

        /// <summary>返回纯文本 0x00 / 0xFF。固件判的是文本内容，不要改成 JSON。</summary>
        private ContentResult PlainText(string text)
        {
            return Content(text, "text/plain", Encoding.UTF8);
        }
    }
}
