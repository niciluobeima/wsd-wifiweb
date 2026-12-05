using System;
using System.Threading;
using Wsd.AppService.AppServices;
using Wsd.AppService.Settings;
using Wsd.Common.Helper;

namespace Wsd.Web.App_Start
{
    /// <summary>
    /// 定时器：下发补发 + 轮询采集。
    ///
    /// 用途：设备当时掉线、IP 没配、或者上次推送失败时，指令留在队列里，
    /// 每 5 秒自动再试一次，不用人去点。用户点保存/调校时会先同步推一次，
    /// 所以这个定时器只是"兜底重试"，不是唯一通道。
    ///
    /// 两个要注意的点：
    /// 1. IIS 应用池默认闲置 20 分钟回收，回收后定时器会停。站点有访问时又会自动起，
    ///    所以不影响正常使用；如果要求"完全无人值守也要持续补发"，
    ///    把应用池「闲置超时」设为 0，或改用页面上的网关拉取通道。
    /// 2. 用 Interlocked 保证同一时刻只有一轮在跑，避免设备多、单轮耗时超过间隔时任务堆叠。
    /// </summary>
    public static class DownlinkDispatcher
    {
        private static Timer _timer;
        private static Timer _pollTimer;
        private static int _running;
        private static int _polling;

        public static void Start()
        {
            if (_timer != null) return;

            _timer = new Timer(Tick, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5));
            LogHelper.Info("下发补发定时器已启动（每 5 秒检查一次待下发指令）");

            // 轮询采集：15 秒看一次哪些设备到期（到期判断在服务里按采集间隔算）
            _pollTimer = new Timer(PollTick, null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(15));
            LogHelper.Info("轮询采集定时器已启动（每 15 秒检查一次到期设备）");
        }

        /// <summary>
        /// 轮询采集。只处理 UplinkMode 为「平台轮询 / 两者」且已配 IP 的设备，
        /// 每轮最多 10 台，避免一次连太多把这一轮拖长。
        /// </summary>
        private static void PollTick(object state)
        {
            if (Interlocked.CompareExchange(ref _polling, 1, 0) != 0) return;

            try
            {
                var summary = new PollingAppService().PollDue(10, false);
                if (summary.Polled > 0)
                {
                    LogHelper.Info(string.Format("轮询采集：到期 {0} 台，读取 {1} 台，成功 {2}，失败 {3}",
                        summary.Due, summary.Polled, summary.Success, summary.Failed));
                }
            }
            catch (Exception ex)
            {
                LogHelper.Error("轮询采集定时器异常", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _polling, 0);
            }
        }

        private static void Tick(object state)
        {
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;

            try
            {
                var settings = SettingsProvider.Current;
                if (!settings.DirectPushEnabled) return;

                // 不传参就用 DownlinkAppService.BatchSize（6 条）。
                // 原来这里写死 20，把服务里的 BatchSize 架空了：20 条 × 每条最多 7 帧 × 1.5 秒超时
                // = 30 秒一轮，远超 5 秒的定时器间隔，失败时会一轮接一轮堆起来把 IIS 拖死。
                var summary = new DownlinkAppService().PushPending();
                if (summary.Success > 0 || summary.Failed > 0)
                {
                    LogHelper.Info(string.Format("下发补发：成功 {0} 条，失败 {1} 条", summary.Success, summary.Failed));
                }
            }
            catch (Exception ex)
            {
                // 定时器里抛异常会静默终止后续回调，必须全部吃掉
                LogHelper.Error("下发补发定时器异常", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        }
    }
}
