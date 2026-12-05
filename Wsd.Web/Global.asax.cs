using System;
using System.Web;
using System.Web.Mvc;
using System.Web.Routing;
using Wsd.AppService.Settings;
using Wsd.Web.App_Start;
using Wsd.Common.Helper;

namespace Wsd.Web
{
    /// <summary>
    /// 站点入口。
    ///
    /// 这里刻意没有挂着任何"定时任务"：
    ///   - 在线/离线是查询时用 LastOnlineTime 与当前时间比较算出来的，不需要定时刷新状态
    ///   - 报警的恢复是"下一条数据进来时判定"，设备一直不发数据就一直是报警态，这符合现场事实
    /// 所以整套系统只有 IIS 里一个站点，不需要再装 Windows 服务，
    /// 服务器重启、应用池回收都不会影响功能。
    /// </summary>
    public class MvcApplication : HttpApplication
    {
        protected void Application_Start()
        {
            AreaRegistration.RegisterAllAreas();
            RouteConfig.RegisterRoutes(RouteTable.Routes);

            // 日志目录：App_Data\logs\yyyy-MM-dd.log
            try
            {
                LogHelper.SetLogDirectory(Server.MapPath("~/App_Data/logs"));
            }
            catch
            {
                // 拿不到路径时 LogHelper 会退回到程序目录
            }

            // 预热参数缓存，避免第一个请求同时去查配置
            SettingsProvider.Reload();

            // 老数据自愈：早于"指标表"那版建的设备没有 MON_DeviceMetric 行，
            // 打开编辑页就只剩一个空表，上下限/补偿值根本没法填。
            // 按型号（没型号就按指标字典）补一次，只补缺的，已有的不碰。
            try
            {
                new Wsd.AppService.AppServices.DeviceAppService().RepairMissingMetrics();
            }
            catch (Exception ex)
            {
                LogHelper.Warn("补齐设备指标行失败：" + ex.Message);
            }

            // 下发补发定时器：保存参数时已经同步推过一次，这里负责设备掉线/未配 IP 时的重试
            DownlinkDispatcher.Start();

            // 历史数据清理：只有把「历史数据保留天数」设成大于 0 才真正删除（默认 0 = 永久保留）
            DataCleanupTimer.Start();

            LogHelper.Info("温湿度监控平台启动完成");
        }

        protected void Application_Error(object sender, EventArgs e)
        {
            var error = Server.GetLastError();
            if (error == null) return;

            LogHelper.Error("未处理异常：" + Request.RawUrl, error);

            // 静态资源 404 之类不弹错误页
            var httpError = error as HttpException;
            if (httpError != null && httpError.GetHttpCode() == 404) return;

            // 接口/Ajax 请求必须回 JSON。
            // 原来一律 302 到错误页，前端 fetch 拿到的是 HTML，控制台报
            // "Unexpected token <"，真实原因（空引用、SQL 报错）全被吞掉，现场无从排查。
            if (ExpectsJson())
            {
                WriteJsonError(error);
                return;
            }

            Response.Clear();
            Server.ClearError();
            Response.Redirect("/Error/ServerError");
        }

        /// <summary>当前请求是不是要 JSON（Ajax / Accept: json / 请求体是 json）。</summary>
        private bool ExpectsJson()
        {
            var request = Request;
            if (request == null) return false;

            if (string.Equals(request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var accept = request.Headers["Accept"] ?? string.Empty;
            if (accept.IndexOf("application/json", StringComparison.OrdinalIgnoreCase) >= 0) return true;

            var contentType = request.ContentType ?? string.Empty;
            if (contentType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0) return true;

            // /api 开头的接口一律按 JSON 处理
            return request.Path != null && request.Path.StartsWith("/api", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 把未处理异常写成一个正常的 ApiResult（code=500），
        /// 页面提示里带最内层异常的 message，完整堆栈已经进日志。
        /// </summary>
        private void WriteJsonError(Exception error)
        {
            try
            {
                Server.ClearError();
                Response.Clear();
                Response.TrySkipIisCustomErrors = true;
                Response.StatusCode = 500;
                Response.ContentType = "application/json";
                Response.ContentEncoding = System.Text.Encoding.UTF8;

                string message = RootMessage(error);
                Response.Write(Wsd.Web.Helper.JsonNetResult.Serialize(
                    Wsd.Common.Result.ApiResult.Fail("服务器处理出错：" + message + "（详细堆栈已写入 App_Data\\logs）", 500)));

                Response.End();
            }
            catch
            {
                // 连写 JSON 都失败了（连接已断等），交给 IIS 默认处理
            }
        }

        /// <summary>取最内层异常的消息——外层通常是 "调用目标发生了异常" 这种废话。</summary>
        private static string RootMessage(Exception error)
        {
            var current = error;
            while (current.InnerException != null) current = current.InnerException;
            return current.Message;
        }
    }
}
