using System;
using System.Web;
using System.Web.Mvc;

namespace Wsd.Web.Filter
{
    /// <summary>
    /// 禁止浏览器缓存后台页面。
    ///
    /// 为什么必须有：MVC 默认只给 `Cache-Control: private`，既没有过期时间也没有
    /// ETag/Last-Modified。这种响应浏览器会自己"猜"能不能复用，后退/前进时还会走
    /// bfcache 把整张页面连同表单内容原样恢复。编辑页一旦被这样恢复，
    /// 输入框里就是打开那一刻的旧值——用户点保存，旧值就写回库了，
    /// 现场看到的现象就是"改完的设备名过一会儿自己变回去"。
    ///
    /// no-store 明确告诉浏览器：这张页面不要存，每次都要重新问服务端。
    /// 代价只是多几次请求，对局域网后台完全无感。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
    public class NoCacheAttribute : ActionFilterAttribute
    {
        public override void OnResultExecuting(ResultExecutingContext filterContext)
        {
            var response = filterContext.HttpContext.Response;

            // 响应已经开始往外写了就不能再改头，晚了就跳过（不影响功能，只是少了这层保护）
            if (!response.HeadersWritten)
            {
                response.Cache.SetCacheability(HttpCacheability.NoCache);   // Cache-Control: no-cache
                response.Cache.SetNoStore();                                //         + no-store
                response.Cache.SetRevalidation(HttpCacheRevalidation.AllCaches);
                response.Cache.SetExpires(DateTime.UtcNow.AddDays(-1));
                response.Cache.SetMaxAge(TimeSpan.Zero);
                response.AppendHeader("Pragma", "no-cache");
            }

            base.OnResultExecuting(filterContext);
        }
    }
}
