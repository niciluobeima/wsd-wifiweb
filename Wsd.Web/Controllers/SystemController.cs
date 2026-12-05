using System;
using System.Web.Mvc;
using Wsd.AppService.AppServices;
using Wsd.AppService.Settings;
using Wsd.Web.Filter;

namespace Wsd.Web.Controllers
{
    /// <summary>
    /// 系统设置（仅管理员）。
    ///
    /// 参数配置改完立即生效：服务层写库后会清掉参数缓存，
    /// 不需要重启站点，也不用到服务器上改 Web.config。
    /// </summary>
    [RoleAuthorize(Wsd.Common.Const.WsdConst.RoleAdmin)]
    public class SystemController : BaseController
    {
        private readonly SystemAppService _service = new SystemAppService();

        public ActionResult Index()
        {
            ViewBag.Settings = _service.GetSettings();
            ViewBag.Title = "参数配置";
            return View();
        }

        [HttpPost]
        public ActionResult SaveSettings(PlatformSettings model)
        {
            var result = _service.SaveSettings(model, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        #region 数据维护

        /// <summary>各表规模统计（页面打开时拉一次）。</summary>
        [HttpGet]
        public ActionResult DataStats()
        {
            var stats = new MaintenanceAppService().Stats();
            return JsonOk(stats);
        }

        /// <summary>删除指定日期之前的历史数据。</summary>
        [HttpPost]
        public ActionResult DeleteDataBefore(DateTime before)
        {
            var result = new MaintenanceAppService().DeleteHistoryBefore(before, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        /// <summary>清空全部历史数据（危险操作）。</summary>
        [HttpPost]
        public ActionResult ClearHistory()
        {
            var result = new MaintenanceAppService().ClearHistory(CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        #endregion

        #region 用户

        public ActionResult Users(string keyword, int pageIndex = 1)
        {
            if (pageIndex < 1) pageIndex = 1;

            ViewBag.Keyword = keyword;
            ViewBag.Data = _service.ListUsers(keyword, pageIndex, 20);
            ViewBag.Title = "用户管理";
            return View();
        }

        [HttpPost]
        public ActionResult CreateUser(string userName, string realName, string role, string phone, string password, int status)
        {
            var result = _service.CreateUser(userName, realName, role, phone, password, status, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        [HttpPost]
        public ActionResult UpdateUser(int id, string realName, string role, string phone, int status)
        {
            var result = _service.UpdateUser(id, realName, role, phone, status, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        [HttpPost]
        public ActionResult DeleteUser(int id)
        {
            var result = _service.DeleteUser(id, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        [HttpPost]
        public ActionResult ResetPassword(int id, string newPassword)
        {
            var result = _service.ResetPassword(id, newPassword, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        /// <summary>编辑弹窗回填用。</summary>
        [HttpGet]
        public ActionResult UserInfo(int id)
        {
            var user = _service.GetUser(id);
            if (user == null) return JsonFail("用户不存在");

            return JsonOk(new
            {
                id = user.Id,
                userName = user.UserName,
                realName = user.RealName,
                role = user.Role,
                phone = user.Phone,
                status = user.Status,
                lastLoginTime = user.LastLoginTime.HasValue ? user.LastLoginTime.Value.ToString("yyyy-MM-dd HH:mm") : ""
            });
        }

        #endregion

        #region 日志与自检

        public ActionResult Logs(string keyword, DateTime? from, DateTime? to, int pageIndex = 1)
        {
            if (pageIndex < 1) pageIndex = 1;

            ViewBag.Keyword = keyword;
            ViewBag.From = from;
            ViewBag.To = to;
            ViewBag.Data = _service.ListOperLogs(keyword, from, to, pageIndex, 30);
            ViewBag.Title = "操作日志";
            return View();
        }

        public ActionResult LoginLogs(string keyword, int pageIndex = 1)
        {
            if (pageIndex < 1) pageIndex = 1;

            ViewBag.Keyword = keyword;
            ViewBag.Data = _service.ListLoginLogs(keyword, pageIndex, 30);
            ViewBag.Title = "登录日志";
            return View();
        }

        public ActionResult Health()
        {
            ViewBag.Items = _service.CheckHealth();
            ViewBag.Title = "运行自检";
            return View();
        }

        #endregion
    }
}
