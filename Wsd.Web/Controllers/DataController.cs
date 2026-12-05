using System;
using System.Web.Mvc;
using Wsd.AppService.AppServices;
using Wsd.AppService.Settings;

namespace Wsd.Web.Controllers
{
    /// <summary>
    /// 实时数据列表（表格形式，适合设备多时快速扫一遍）。
    /// </summary>
    public class DataController : BaseController
    {
        public ActionResult Realtime()
        {
            var settings = SettingsProvider.Current;
            ViewBag.Rows = new MonitorAppService().GetRealtimeRows(settings.OfflineMinutes);
            ViewBag.OfflineMinutes = settings.OfflineMinutes;
            ViewBag.Title = "实时数据";
            return View();
        }

        /// <summary>表格自动刷新用。</summary>
        [HttpGet]
        public ActionResult RealtimeJson()
        {
            var settings = SettingsProvider.Current;
            var rows = new MonitorAppService().GetRealtimeRows(settings.OfflineMinutes);
            return JsonOk(new { rows, serverTime = DateTime.Now.ToString("HH:mm:ss") });
        }
    }
}
