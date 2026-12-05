using System;
using System.Web.Mvc;
using Wsd.AppService.AppServices;
using Wsd.Common.Result;
using Wsd.Web.Filter;
using Wsd.Web.Helper;

namespace Wsd.Web.Controllers
{
    /// <summary>
    /// 登录、退出、改密码。
    /// </summary>
    public class AccountController : BaseController
    {
        [AllowAnonymous]
        public ActionResult Login(string returnUrl)
        {
            // 已登录就直接回首页，避免重复登录
            if (LoginTicketHelper.Validate() > 0 && new AuthAppService().GetUserContext(LoginTicketHelper.Validate()) != null)
            {
                return Redirect("/Home/Index");
            }

            ViewBag.ReturnUrl = string.IsNullOrEmpty(returnUrl) ? "/Home/Index" : returnUrl;
            return View();
        }

        [HttpPost]
        [AllowAnonymous]
        public ActionResult Login(string userName, string password, string returnUrl)
        {
            var service = new AuthAppService();
            Wsd.Common.DtoModel.LoginUserContext user;
            var result = service.Login(userName, password, ClientIp, out user);

            if (!result.Success)
            {
                return JsonFail(result.Message);
            }

            LoginTicketHelper.Issue(user.Id, user.UserName);

            string target = string.IsNullOrEmpty(returnUrl) || returnUrl.Contains("Account/Login") ? "/Home/Index" : returnUrl;
            return JsonOk(new { redirect = target }, "登录成功");
        }

        [AllowAnonymous]
        public ActionResult Logout()
        {
            LoginTicketHelper.Clear();
            return Redirect("/Account/Login");
        }

        public ActionResult ChangePassword()
        {
            return View();
        }

        [HttpPost]
        public ActionResult ChangePassword(string oldPassword, string newPassword, string confirmPassword)
        {
            if (newPassword != confirmPassword) return JsonFail("两次输入的新密码不一致");

            var result = new AuthAppService().ChangePassword(CurrentUserId, oldPassword, newPassword);
            if (!result.Success) return JsonFail(result.Message);

            // 改完强制重新登录
            LoginTicketHelper.Clear();
            return JsonOk(new { redirect = "/Account/Login" }, result.Message);
        }
    }
}
