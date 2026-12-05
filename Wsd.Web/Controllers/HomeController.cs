using System;
using System.Collections.Generic;
using System.Web.Mvc;
using Wsd.AppService.AppServices;
using Wsd.AppService.Settings;
using Wsd.Common.DtoModel;
using Wsd.Common.Result;

namespace Wsd.Web.Controllers
{
    /// <summary>
    /// 首页：统计卡 + 实时看板 + 待处理报警。
    /// </summary>
    public class HomeController : BaseController
    {
        public ActionResult Index()
        {
            var settings = SettingsProvider.Current;
            var monitor = new MonitorAppService();

            ViewBag.Stat = monitor.GetOverview(settings.OfflineMinutes);
            ViewBag.Cards = monitor.GetRealtimeCards(settings.OfflineMinutes);
            ViewBag.OfflineMinutes = settings.OfflineMinutes;
            ViewBag.IntervalOptions = Wsd.Common.Const.WsdConst.IntervalOptions();

            ViewBag.Title = "实时监控";
            return View();
        }

        /// <summary>
        /// 看板轮询：返回最新卡片 + 统计，前端据此刷新首页。
        /// 报警不在这里推：现场报警是屏自己的声光，平台只把采集数据记进库。
        /// </summary>
        [HttpGet]
        public ActionResult Feed()
        {
            var settings = SettingsProvider.Current;
            var monitor = new MonitorAppService();

            var data = new
            {
                stat = monitor.GetOverview(settings.OfflineMinutes),
                cards = monitor.GetRealtimeCards(settings.OfflineMinutes),
                serverTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            };

            return JsonOk(data);
        }
    }
}
