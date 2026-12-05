using System.Linq;
using Wsd.Domain.Entitys.Monitor;
using Wsd.Infrastructure.DBUtility;

namespace Wsd.AppService.AppServices
{
    /// <summary>
    /// 设备阈值/补偿的「一处写、一处派生」规则。
    ///
    /// 后台有两份数据存着同一组阈值：
    ///   · <c>MON_DeviceMetric</c>（按指标分行）—— 主数据，编辑页改的就是它；
    ///   · <c>MON_Device.TempUp/TempDown/... </c>（一列一个）—— 派生缓存，
    ///     下发组帧、报警判定、Excel 导出都读它（改成全链路读指标表改动面太大）。
    ///
    /// 以前两边是各写各的：编辑保存写指标表再回写旧列、回读同步则手写两份，
    /// 任何一处漏写就会出现"页面上 5~30，下发下去却是 0~60"这种自相矛盾。
    /// 现在统一成：**只改指标表，然后调用本类把旧列重新派生一遍**。
    /// </summary>
    public static class DeviceMetricSync
    {
        /// <summary>
        /// 按指标表重新算出设备旧列（温度/湿度上下限、补偿、报警总开关）。
        /// 指标行不存在时保持旧列原样，不会把已有配置清空。
        /// </summary>
        /// <returns>true = 已按指标表派生；false = 该设备没有指标行，旧列没动（调用方可自行兜底）</returns>
        public static bool WriteBackLegacy(WsdDbContext db, MON_Device device)
        {
            if (db == null || device == null) return false;

            // 先把挂起的改动（指标表的修改）提交掉：
            // 下面的投影查询走的是 SQL，读不到内存里还没提交的值，不先提交就会拿旧值派生
            db.SaveChanges();

            var rows = (from dm in db.MON_DeviceMetric
                        join m in db.MON_Metric on dm.MetricId equals m.Id
                        where dm.DeviceId == device.Id
                        select new
                        {
                            m.MetricCode,
                            dm.MinValue,
                            dm.MaxValue,
                            dm.OffsetValue,
                            dm.AlarmEnabled
                        }).ToList();

            if (rows.Count == 0) return false;

            var temp = rows.FirstOrDefault(r => r.MetricCode == "temp");
            var humi = rows.FirstOrDefault(r => r.MetricCode == "humi");

            if (temp != null)
            {
                device.TempDown = temp.MinValue;
                device.TempUp = temp.MaxValue;
                device.TempOffset = temp.OffsetValue;
            }

            if (humi != null)
            {
                device.HumiDown = humi.MinValue;
                device.HumiUp = humi.MaxValue;
                device.HumiOffset = humi.OffsetValue;
            }

            // 设备级报警开关只有一列：任一指标要报警就算开启
            device.AlarmEnabled = rows.Any(r => r.AlarmEnabled == 1) ? 1 : 0;

            db.SaveChanges();
            return true;
        }

        /// <summary>
        /// 把温度/湿度两项的上下限与补偿写进指标表（没有指标行就跳过）。
        /// 回读同步、参数下发这类"整体改一组值"的场景用它，写完记得调 <see cref="WriteBackLegacy"/>。
        /// </summary>
        public static void SetThresholds(WsdDbContext db, MON_Device device,
                                         decimal? tempDown, decimal? tempUp, decimal tempOffset,
                                         decimal? humiDown, decimal? humiUp, decimal humiOffset)
        {
            if (db == null || device == null) return;

            var rows = (from dm in db.MON_DeviceMetric
                        join m in db.MON_Metric on dm.MetricId equals m.Id
                        where dm.DeviceId == device.Id
                        select new { Row = dm, m.MetricCode }).ToList();

            foreach (var item in rows)
            {
                if (item.MetricCode == "temp")
                {
                    item.Row.MinValue = tempDown;
                    item.Row.MaxValue = tempUp;
                    item.Row.OffsetValue = tempOffset;
                }
                else if (item.MetricCode == "humi")
                {
                    item.Row.MinValue = humiDown;
                    item.Row.MaxValue = humiUp;
                    item.Row.OffsetValue = humiOffset;
                }
            }
        }
    }
}
