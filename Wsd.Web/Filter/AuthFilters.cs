using System;
using System.Web;
using System.Web.Mvc;
using Wsd.Common.Const;
using Wsd.Common.Result;
using Wsd.Web.Helper;

namespace Wsd.Web.Filter
{
    /// <summary>
    /// 登录校验。挂在 BaseController 上，所有页面自动生效；
    /// 标了 [AllowAnonymous] 的控制器/方法跳过。
    ///
    /// 普通请求跳登录页并带回跳地址；Ajax 请求返回 401 JSON，前端统一处理。
    /// </summary>
    public class CheckLoginAttribute : ActionFilterAttribute
    {
        public override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            var descriptor = filterContext.ActionDescriptor;

            bool allowAnonymous = descriptor.IsDefined(typeof(System.Web.Mvc.AllowAnonymousAttribute), true)
                                  || descriptor.ControllerDescriptor.IsDefined(typeof(System.Web.Mvc.AllowAnonymousAttribute), true);

            if (allowAnonymous) return;

            if (LoginTicketHelper.Validate() > 0)
            {
                // 票据有效，但账号可能已被停用 —— 交给基类去判断并踢出去
                return;
            }

            var request = filterContext.HttpContext.Request;

            bool isAjax = string.Equals(request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase)
                          || (request.AcceptTypes != null && Array.IndexOf(request.AcceptTypes, "application/json") >= 0);

            if (isAjax)
            {
                filterContext.Result = new JsonNetResult(ApiResult.Fail("登录已过期，请重新登录", 401));
            }
            else
            {
                string returnUrl = request.RawUrl;
                filterContext.Result = new RedirectResult("/Account/Login?returnUrl=" + HttpUtility.UrlEncode(returnUrl));
            }
        }
    }

    /// <summary>只允许指定角色访问（多个角色用逗号分隔）。</summary>
    public class RoleAuthorizeAttribute : ActionFilterAttribute
    {
        private readonly string[] _roles;

        public RoleAuthorizeAttribute(params string[] roles)
        {
            _roles = roles ?? new string[0];
        }

        public override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            // 直接从票据取用户，不依赖 ViewBag：
            // 特性过滤器的执行顺序在 Controller.OnActionExecuting 之前，那时 ViewBag 还是空的。
            int userId = LoginTicketHelper.Validate();
            if (userId <= 0)
            {
                filterContext.Result = new RedirectResult("/Account/Login");
                return;
            }

            var user = new Wsd.AppService.AppServices.AuthAppService().GetUserContext(userId);
            if (user == null)
            {
                filterContext.Result = new RedirectResult("/Account/Login");
                return;
            }

            if (_roles.Length == 0) return;

            foreach (var role in _roles)
            {
                if (string.Equals(role, user.Role, StringComparison.OrdinalIgnoreCase)) return;
            }

            // 没权限：页面给出提示，接口返回 JSON
            bool isAjax = string.Equals(filterContext.HttpContext.Request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase);
            if (isAjax)
            {
                filterContext.Result = new JsonNetResult(ApiResult.Fail("没有操作权限", 403));
            }
            else
            {
                filterContext.Result = new ViewResult
                {
                    ViewName = "~/Views/Error/Forbidden.cshtml",
                    ViewData = filterContext.Controller.ViewData,
                    TempData = filterContext.Controller.TempData
                };
            }
        }
    }
}
