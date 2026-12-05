using System.Web.Mvc;
using Wsd.Web.Filter;

namespace Wsd.Web.Controllers
{
    /// <summary>
    /// 错误页。全部匿名可访问，避免出错时又被踢去登录页。
    /// </summary>
    [AllowAnonymous]
    public class ErrorController : Controller
    {
        public ActionResult ServerError()
        {
            Response.StatusCode = 500;
            return View();
        }

        public ActionResult Forbidden()
        {
            Response.StatusCode = 403;
            return View();
        }

        public ActionResult NotFound()
        {
            Response.StatusCode = 404;
            return View();
        }
    }
}
