using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Mvc;
using Wsd.AppService.AppServices;
using Wsd.AppService.Protocol;
using Wsd.Common.DtoModel;
using Wsd.Common.Helper;
using Wsd.Common.Result;
using Wsd.Web.Filter;
using Wsd.Web.Helper;

namespace Wsd.Web.Controllers
{
    /// <summary>
    /// 面向现场网关 / 设备固件的接口（匿名访问，内网使用）。
    ///
    /// 下发有两条通道：
    ///   A. 上报捎带（和设备上报同一套，和 wsyweb 一致）：
    ///      设备 POST /BoxData 上报数据时，响应里顺路带回一条待执行指令；
    ///      只上报不回读响应体的设备，可以单独 GET /api/Command/Cmd 来取。
    ///      —— 平台从不主动连设备，设备在线就最多延迟一个上报周期生效。
    ///   B. 直连推送（DownlinkAppService）：服务器与屏同网段时，保存参数就当场写 Modbus 寄存器。
    ///
    /// 两条通道共用同一份指令表（MON_Command），只是"谁来发"不同。
    ///
    /// 直接继承 Controller 而不是 BaseController：
    /// 这里每个请求都可能非常频繁，没必要去查菜单、统计数。
    /// </summary>
    [AllowAnonymous]
    public class ApiController : Controller
    {
        /// <summary>服务自检。浏览器打开能看到 status:running 就说明站点活着。</summary>
        [HttpGet]
        public ActionResult Ping()
        {
            return new JsonNetResult(ApiResult.Ok(new
            {
                status = "running",
                serverTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                version = "1.0"
            }));
        }

        /// <summary>
        /// 单条取指令：给"只上报、不回读响应体"的模块用，也可以高频轮询让参数尽快生效。
        /// GET /api/Command/Cmd?bn=1
        ///
        /// 返回字段压成单字母，8051 不用 JSON 库也能取值：
        ///   {"success":true,"i":12,"t":"p","v":"30|5|0.7|70|30|0","x":300}
        ///   i = 指令 Id（回执带回来）、t = 类型（p = 参数）、
        ///   v = 参数值（按寄存器 2~7 升序，竖线分隔，空段表示该项不改）、x = 有效秒数
        /// 没有待执行指令时只返回 {"success":true}，不会出现 i/t/v/x。
        /// </summary>
        [HttpGet]
        public ActionResult Cmd(string bn)
        {
            if (string.IsNullOrWhiteSpace(bn))
            {
                return new JsonNetResult(ApiResult.Fail("缺少设备编号参数 bn"));
            }

            var cmd = new CommandAppService().TakeOne(bn.Trim());

            var body = new Dictionary<string, object> { { "success", true } };

            if (cmd != null)
            {
                body["i"] = cmd.Id;
                body["t"] = "p";
                body["v"] = cmd.ParamValue ?? string.Empty;
                body["x"] = Wsd.Common.Const.WsdConst.CmdTtlSeconds;
            }

            return new JsonNetResult(body);
        }

        /// <summary>
        /// 网关回执。
        /// POST /api/Command/Ack   id=12&amp;success=true&amp;message=ok
        /// </summary>
        [HttpPost]
        public ActionResult AckCommand(int id, bool success, string message)
        {
            if (id <= 0) return new JsonNetResult(ApiResult.Fail("缺少指令 id"));

            var result = new CommandAppService().Ack(id, success, message);
            return new JsonNetResult(result.Success ? ApiResult.Ok() : ApiResult.Fail(result.Message));
        }

    }
}
