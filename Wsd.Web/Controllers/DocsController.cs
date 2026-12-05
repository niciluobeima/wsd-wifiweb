using System.Web.Mvc;
using Wsd.Web.Filter;

namespace Wsd.Web.Controllers
{
    /// <summary>
    /// 接口文档（Swagger UI）。
    ///
    /// 挂法和站点一致：**不需要单独部署**，就是本 IIS 站点下的一个页面（/swagger）。
    /// 页面加载的是官方 swagger-ui 5.x 静态资源（已放在 Content/swagger，内网无外网也能开），
    /// 规范文件是 Content/swagger/openapi.json。
    ///
    /// 为什么不用 Swashbuckle 自动生成：
    /// 自动生成要求接口写成 WebApi2 的 ApiController，等于给站点再挂一套 HTTP 管道 +
    /// 一个第三方启动钩子；这套系统只有 6 个接口，而现场站点必须尽量少的东西能出问题。
    /// 用静态规范 + Try it out，调试体验一样，站点启动风险最小。
    /// 代价是接口改了要同步改 openapi.json（改完在页面上点一下就能验证）。
    ///
    /// 匿名可访问：接口本身是匿名的（固件没有账号体系），文档没必要再拦一道，
    /// 现场硬件/网关同事拿到地址就能自己试。
    /// </summary>
    [AllowAnonymous]
    public class DocsController : Controller
    {
        public ActionResult Swagger()
        {
            return View();
        }
    }
}
