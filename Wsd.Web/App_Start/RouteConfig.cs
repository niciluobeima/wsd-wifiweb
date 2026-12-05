using System.Web.Mvc;
using System.Web.Routing;

namespace Wsd.Web
{
    /// <summary>
    /// 路由表。
    ///
    /// 硬件/网关用的接口单独写死路由，不走 {controller}/{action} 的约定：
    /// /BoxData 是现场固件里已经写死的地址，改不了；
    /// /api/Command/Cmd 这类地址要让对接的人一眼看懂。
    /// </summary>
    public static class RouteConfig
    {
        public static void RegisterRoutes(RouteCollection routes)
        {
            routes.IgnoreRoute("{resource}.axd/{*pathInfo}");

            // 硬件上报（固件里写死的路径，必须保持在根路径）
            routes.MapRoute(
                name: "BoxData",
                url: "BoxData",
                defaults: new { controller = "BoxData", action = "Index" });

            // 网关回执（备用通道）
            routes.MapRoute(
                name: "ApiCommandAck",
                url: "api/Command/Ack",
                defaults: new { controller = "Api", action = "AckCommand" });

            // 单条取指令（上报捎带之外的第二选择：只上报不回读响应体的模块走这里）
            routes.MapRoute(
                name: "ApiCommandCmd",
                url: "api/Command/Cmd",
                defaults: new { controller = "Api", action = "Cmd" });

            // 接口自检（浏览器直接打开看服务是否活着）
            routes.MapRoute(
                name: "ApiPing",
                url: "api/Ping",
                defaults: new { controller = "Api", action = "Ping" });

            // 接口文档（Swagger UI）。就是本站点下的一个页面，不需要单独部署服务
            routes.MapRoute(
                name: "SwaggerUi",
                url: "swagger",
                defaults: new { controller = "Docs", action = "Swagger" });

            routes.MapRoute(
                name: "SwaggerUiSlash",
                url: "swagger/",
                defaults: new { controller = "Docs", action = "Swagger" });

            routes.MapRoute(
                name: "Default",
                url: "{controller}/{action}/{id}",
                defaults: new { controller = "Home", action = "Index", id = UrlParameter.Optional });
        }
    }
}
