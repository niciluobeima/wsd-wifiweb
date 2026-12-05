using System;
using Wsd.Common.Const;
using Wsd.Common.Helper;
using Wsd.Infrastructure.DBUtility;
using Wsd.Infrastructure.Repositories;

namespace Wsd.AppService.Settings
{
    /// <summary>
    /// 平台运行参数（强类型视图）。值来自 SYS_Config，缺项时用这里的默认值兜底，
    /// 所以库是空的时候系统也能跑起来，不会因为少一行配置就报错。
    /// </summary>
    public class PlatformSettings
    {
        /// <summary>默认采集/落库间隔（分钟）</summary>
        public int DefaultIntervalMinutes { get; set; }

        /// <summary>离线判定（分钟）：超过这么久没上报就算离线</summary>
        public int OfflineMinutes { get; set; }

        /// <summary>报警抑制（分钟）</summary>
        public int AlarmSuppressMinutes { get; set; }

        /// <summary>报警提示音开关</summary>
        public bool AlarmSoundEnabled { get; set; }

        /// <summary>未登记设备是否自动建档</summary>
        public bool AutoRegisterDevice { get; set; }

        public string SystemName { get; set; }

        /// <summary>单次导出最大行数</summary>
        public int ExportMaxRows { get; set; }

        /// <summary>是否允许平台直连设备下发（关掉则只由网关来取指令）</summary>
        public bool DirectPushEnabled { get; set; }

        /// <summary>
        /// 历史数据保留天数。0 = 永久保留（默认，按合同要求"数据永久保存"）。
        /// 设成大于 0 时，后台每 6 小时删一次超过该天数的记录。
        /// </summary>
        public int HistoryKeepDays { get; set; }

        public PlatformSettings()
        {
            DefaultIntervalMinutes = 60;
            OfflineMinutes = 15;
            AlarmSuppressMinutes = 10;
            AlarmSoundEnabled = true;
            AutoRegisterDevice = true;
            SystemName = "温湿度监控平台";
            ExportMaxRows = 200000;
            DirectPushEnabled = true;
            HistoryKeepDays = 0;
        }
    }

    /// <summary>
    /// 参数读取入口。带 15 秒内存缓存：
    /// 上报接口每秒可能来好几包，每次都查库太浪费；改配置后 15 秒内生效，现场体验上等于立即生效。
    /// </summary>
    public static class SettingsProvider
    {
        private static readonly object SyncRoot = new object();
        private static PlatformSettings _cached;
        private static DateTime _cachedAt = DateTime.MinValue;
        private static readonly TimeSpan CacheTime = TimeSpan.FromSeconds(15);

        public static PlatformSettings Current
        {
            get
            {
                lock (SyncRoot)
                {
                    if (_cached != null && DateTime.Now - _cachedAt < CacheTime)
                    {
                        return _cached;
                    }

                    _cached = Load();
                    _cachedAt = DateTime.Now;
                    return _cached;
                }
            }
        }

        /// <summary>保存配置后调用，立即失效缓存。</summary>
        public static void Reload()
        {
            lock (SyncRoot)
            {
                _cachedAt = DateTime.MinValue;
            }
        }

        private static PlatformSettings Load()
        {
            var settings = new PlatformSettings();

            try
            {
                using (var db = new WsdDbContext())
                {
                    var repo = new SysRepository(db);
                    var dict = repo.GetConfigs();

                    settings.DefaultIntervalMinutes = ReadInt(dict, WsdConst.ConfigKey.DefaultInterval, settings.DefaultIntervalMinutes);
                    settings.OfflineMinutes = ReadInt(dict, WsdConst.ConfigKey.OfflineMinutes, settings.OfflineMinutes);
                    settings.AlarmSuppressMinutes = ReadInt(dict, WsdConst.ConfigKey.AlarmSuppressMinutes, settings.AlarmSuppressMinutes);
                    settings.AlarmSoundEnabled = ReadBool(dict, WsdConst.ConfigKey.AlarmSoundEnabled, settings.AlarmSoundEnabled);
                    settings.AutoRegisterDevice = ReadBool(dict, WsdConst.ConfigKey.AutoRegisterDevice, settings.AutoRegisterDevice);
                    settings.ExportMaxRows = ReadInt(dict, WsdConst.ConfigKey.ExportMaxRows, settings.ExportMaxRows);
                    settings.DirectPushEnabled = ReadBool(dict, WsdConst.ConfigKey.DirectPushEnabled, settings.DirectPushEnabled);
                    settings.HistoryKeepDays = ReadInt(dict, WsdConst.ConfigKey.HistoryKeepDays, settings.HistoryKeepDays);

                    string name;
                    if (dict.TryGetValue(WsdConst.ConfigKey.SystemName, out name) && !string.IsNullOrWhiteSpace(name))
                    {
                        settings.SystemName = name;
                    }
                }
            }
            catch (Exception ex)
            {
                // 库连不上时用默认值，让页面还能显示错误提示而不是 500
                LogHelper.Error("读取平台参数失败，使用默认值", ex);
            }

            // 兜底纠正：采集间隔必须落在 1~60，否则「数据密度 ≤1H」这条要求就守不住了
            if (settings.DefaultIntervalMinutes < 1) settings.DefaultIntervalMinutes = 1;
            if (settings.DefaultIntervalMinutes > 60) settings.DefaultIntervalMinutes = 60;
            if (settings.OfflineMinutes < 1) settings.OfflineMinutes = 1;
            if (settings.AlarmSuppressMinutes < 0) settings.AlarmSuppressMinutes = 0;
            if (settings.ExportMaxRows < 1000) settings.ExportMaxRows = 1000;
            if (settings.HistoryKeepDays < 0) settings.HistoryKeepDays = 0;

            return settings;
        }

        private static int ReadInt(System.Collections.Generic.Dictionary<string, string> dict, string key, int defaultValue)
        {
            string text;
            if (dict.TryGetValue(key, out text))
            {
                int value;
                if (int.TryParse(text, out value)) return value;
            }
            return defaultValue;
        }

        private static bool ReadBool(System.Collections.Generic.Dictionary<string, string> dict, string key, bool defaultValue)
        {
            string text;
            if (dict.TryGetValue(key, out text))
            {
                return text == "1" || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase);
            }
            return defaultValue;
        }
    }
}
