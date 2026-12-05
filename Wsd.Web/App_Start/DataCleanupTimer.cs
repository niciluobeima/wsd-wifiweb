using System;
using System.Threading;
using Wsd.AppService.AppServices;
using Wsd.AppService.Settings;
using Wsd.Common.Helper;

namespace Wsd.Web.App_Start
{
    /// <summary>
    /// 定时器：按「历史数据保留天数」清理超期数据。
    ///
    /// 默认配置是 0（永久保留），这时定时器每轮进来什么都不做，直接返回。
    /// 只有现场把保留天数改成大于 0，才会真的删——合同要求"数据永久保存"，
    /// 这个开关必须由人显式打开，不能默认就删。
    ///
    /// 每 6 小时跑一轮（与 wsyweb 的 DataCleanupWorker 一致），删除按 5000 行分批，
    /// 避免长时间锁表把采集写入堵住。
    /// </summary>
    public static class DataCleanupTimer
    {
        private static Timer _timer;
        private static int _running;

        public static void Start()
        {
            if (_timer != null) return;

            // 启动后等 2 分钟再跑第一轮，避开站点启动时的初始化高峰
            _timer = new Timer(Tick, null, TimeSpan.FromMinutes(2), TimeSpan.FromHours(6));

            LogHelper.Info("历史数据清理定时器已启动（每 6 小时检查一次保留天数，0 = 永久保留）");
        }

        private static void Tick(object state)
        {
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;

            try
            {
                int keepDays = SettingsProvider.Current.HistoryKeepDays;
                if (keepDays <= 0) return;

                int deleted = new MaintenanceAppService().PurgeExpired(keepDays);

                if (deleted > 0)
                {
                    LogHelper.Info(string.Format("历史数据清理完成：保留 {0} 天，删除 {1} 行", keepDays, deleted));
                }
            }
            catch (Exception ex)
            {
                LogHelper.Error("历史数据清理失败", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        }
    }
}
