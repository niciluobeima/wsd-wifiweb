using System;
using System.Web;
using System.Web.Mvc;
using Wsd.AppService.AppServices;
using Wsd.AppService.Settings;
using Wsd.Common.DtoModel;
using Wsd.Common.Result;
using Wsd.Web.Filter;
using Wsd.Web.Helper;

namespace Wsd.Web.Controllers
{
    /// <summary>
    /// 所有后台控制器的基类。
    ///
    /// 承担四件事：
    ///   1. 统一登录校验（[CheckLogin] 继承到所有子类）
    ///   2. 提供 CurrentUserId / CurrentUser / CanWrite，页面和接口共用
    ///   3. 每个请求把菜单、当前用户、平台名、未处理报警数塞进 ViewBag
    ///   4. 统一 JSON 返回，前端只看 code 是否为 0
    ///
    /// 服务层没有用 DI 容器：全部加起来 6 个服务，new 一下就够了，
    /// 引一个容器反而多一层调试负担。
    /// </summary>
    [CheckLogin]
    [NoCache]
    public class BaseController : Controller
    {
        private LoginUserContext _currentUser;
        private bool _userLoaded;

        #region 当前用户

        public int CurrentUserId
        {
            get { return LoginTicketHelper.Validate(); }
        }

        public LoginUserContext CurrentUser
        {
            get
            {
                if (_userLoaded) return _currentUser;
                _userLoaded = true;

                int userId = CurrentUserId;
                if (userId <= 0) return null;

                _currentUser = new AuthAppService().GetUserContext(userId);
                return _currentUser;
            }
        }

        public bool CanWrite
        {
            get
            {
                var user = CurrentUser;
                return user != null && user.CanWrite;
            }
        }

        public bool IsAdmin
        {
            get
            {
                var user = CurrentUser;
                return user != null && user.IsAdmin;
            }
        }

        public string CurrentUserName
        {
            get
            {
                var user = CurrentUser;
                return user == null ? "" : user.DisplayName;
            }
        }

        public string ClientIp
        {
            get
            {
                if (Request == null) return "";
                var forwarded = Request.Headers["X-Forwarded-For"];
                if (!string.IsNullOrWhiteSpace(forwarded)) return forwarded.Split(',')[0].Trim();
                return Request.UserHostAddress ?? "";
            }
        }

        #endregion

        #region 统一返回

        protected JsonNetResult JsonOk(object data = null, string message = "操作成功")
        {
            return new JsonNetResult(ApiResult.Ok(data, message));
        }

        protected JsonNetResult JsonFail(string message, int code = 1)
        {
            return new JsonNetResult(ApiResult.Fail(message, code));
        }

        protected JsonNetResult JsonResult(OpResult result, object data = null)
        {
            if (result != null && result.Success) return JsonOk(data, result.Message);
            return JsonFail(result == null ? "操作失败" : result.Message);
        }

        #endregion

        #region 视图上下文

        protected override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            base.OnActionExecuting(filterContext);

            var user = CurrentUser;

            // 票据有效但账号被停用/删除：清票据并回登录页
            if (user == null && !(filterContext.ActionDescriptor.IsDefined(typeof(AllowAnonymousAttribute), true)
                                  || filterContext.ActionDescriptor.ControllerDescriptor.IsDefined(typeof(AllowAnonymousAttribute), true)))
            {
                LoginTicketHelper.Clear();
                filterContext.Result = new RedirectResult("/Account/Login");
                return;
            }

            ViewBag.CurrentUser = user;
            ViewBag.CurrentUserName = user == null ? "" : user.DisplayName;
            ViewBag.CanWrite = user != null && user.CanWrite;
            ViewBag.Menus = MenuHelper.Build(
                filterContext.RouteData.Values["controller"] as string,
                filterContext.RouteData.Values["action"] as string,
                user != null && user.IsAdmin);

            string group, page, groupUrl;
            MenuHelper.BuildCrumb(ViewBag.Menus as System.Collections.Generic.List<MenuNode>, out group, out page, out groupUrl);
            ViewBag.CrumbGroup = group;
            ViewBag.CrumbPage = page;

            ViewBag.SystemName = SettingsProvider.Current.SystemName;
        }

        #endregion
    }
}
