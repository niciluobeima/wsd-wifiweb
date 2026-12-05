using System;
using System.Web.Mvc;
using Wsd.AppService.AppServices;

namespace Wsd.Web.Controllers
{
    /// <summary>
    /// 下发记录：看每条指令是否已写进设备、失败原因是什么，可重发。
    /// </summary>
    public class CommandController : BaseController
    {
        private readonly CommandAppService _service = new CommandAppService();

        public ActionResult Index(int? deviceId, int pageIndex = 1)
        {
            if (pageIndex < 1) pageIndex = 1;

            ViewBag.Devices = new DeviceAppService().GetDeviceOptions();
            ViewBag.DeviceId = deviceId;
            ViewBag.Data = _service.Query(deviceId, pageIndex, 20);
            ViewBag.PendingCount = _service.CountPending();
            ViewBag.Title = "下发记录";
            return View();
        }

        /// <summary>立即下发：把队列里的待下发指令直连推给设备。</summary>
        [HttpPost]
        public ActionResult PushNow(int? deviceId)
        {
            if (!CanWrite) return JsonFail("当前账号没有操作权限");

            var result = _service.PushNow(deviceId);
            return JsonResult(result);
        }

        [HttpPost]
        public ActionResult Resend(int id)
        {
            if (!CanWrite) return JsonFail("当前账号没有操作权限");

            var result = _service.Resend(id, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }
    }
}
