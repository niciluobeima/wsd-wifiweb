using System;
using System.Collections.Generic;
using System.Linq;
using Wsd.Common.DtoModel;
using Wsd.Common.Result;
using Wsd.Domain.Entitys.Monitor;
using Wsd.Infrastructure.DBUtility;

namespace Wsd.Infrastructure.Repositories
{
    /// <summary>
    /// 数据仓储：实时值覆盖写、历史节流落库、按粒度查询与导出。
    ///
    /// 聚合查询全部走原生 SQL —— MySQL 下 EF 的 GroupBy + 日期函数翻译得很别扭，
    /// 而且我们还要按小时/按天切换粒度，手写 SQL 反而更可控。
    /// </summary>
    public class DataRepository
    {
        private readonly WsdDbContext _db;

        public DataRepository(WsdDbContext db)
        {
            _db = db;
        }

        #region 写入

        /// <summary>批量取实时行（上报时一次查完，避免每台设备一条 SQL）。</summary>
        public List<MON_RealTime> GetRealtimeBatch(List<int> deviceIds)
        {
            if (deviceIds == null || deviceIds.Count == 0) return new List<MON_RealTime>();
            return _db.MON_RealTime.Where(r => deviceIds.Contains(r.DeviceId)).ToList();
        }

        /// <summary>批量取每台设备最后落库时间，用于节流判断。</summary>
        public Dictionary<int, DateTime> GetLastCollectTimes(List<int> deviceIds)
        {
            var dict = new Dictionary<int, DateTime>();
            if (deviceIds == null || deviceIds.Count == 0) return dict;

            var rows = _db.MON_Data
                          .Where(d => deviceIds.Contains(d.DeviceId))
                          .GroupBy(d => d.DeviceId)
                          .Select(g => new { DeviceId = g.Key, Last = g.Max(x => x.CollectTime) })
                          .ToList();

            foreach (var row in rows)
            {
                dict[row.DeviceId] = row.Last;
            }
            return dict;
        }

        public void SaveChanges()
        {
            _db.SaveChanges();
        }

        #endregion

        #region 查询

        /// <summary>
        /// 历史数据查询。raw = 原始明细，hour = 按小时聚合，day = 按天聚合。
        /// 返回的 HistoryRow 在聚合粒度下 Min/Max/Avg/SampleCount 有值。
        /// </summary>
        public PagedResult<HistoryRow> QueryHistory(HistoryQuery query)
        {
            string granularity = string.IsNullOrEmpty(query.Granularity) ? "hour" : query.Granularity;
            int pageIndex = query.PageIndex < 1 ? 1 : query.PageIndex;
            int pageSize = query.PageSize < 1 ? 50 : query.PageSize;
            int offset = (pageIndex - 1) * pageSize;

            string dateFilter = BuildDateFilter(query, "d");
            string deviceFilter = BuildDeviceFilter(query, "d");

            string countSql;
            string dataSql;

            if (granularity == "raw")
            {
                countSql = "SELECT COUNT(1) FROM MON_Data d WHERE " + dateFilter + deviceFilter;

                // 用 string.Format 而不是字符串拼接：SQL 里有大量单引号和百分号，
                // 拼接时很容易把 @"..." 提前截断（踩过一次，编译器报"常量中有换行符"）。
                dataSql = string.Format(@"
SELECT d.Id, d.DeviceId, d.DeviceNo,
       IFNULL(dev.DeviceName, '') AS DeviceName,
       IFNULL(a.AreaName, '未分区') AS AreaName,
       d.CollectTime, d.TempRaw, d.HumiRaw, d.TempValue, d.HumiValue, d.TempOffset, d.HumiOffset, d.IsAlarm,
       0 AS SampleCount,
       CAST(NULL AS DECIMAL(10,1)) AS TempMin, CAST(NULL AS DECIMAL(10,1)) AS TempMax,
       CAST(NULL AS DECIMAL(10,1)) AS HumiMin, CAST(NULL AS DECIMAL(10,1)) AS HumiMax
FROM MON_Data d
LEFT JOIN MON_Device dev ON dev.Id = d.DeviceId
LEFT JOIN MON_Area a ON a.Id = dev.AreaId
WHERE {0}{1}
ORDER BY d.CollectTime DESC, d.DeviceNo ASC, d.Id DESC
LIMIT {2},{3}", dateFilter, deviceFilter, offset, pageSize);
            }
            else
            {
                // 分桶表达式必须与 SELECT 里用的完全一致，否则 MySQL 的 ONLY_FULL_GROUP_BY 会报
                // 「Expression #N ... is not in GROUP BY clause」。这里统一成 STR_TO_DATE(...)，
                // SELECT 和 GROUP BY 用同一个字符串，既分组正确又能让 EF 映射成 DateTime。
                string bucketExpr = granularity == "day"
                    ? "STR_TO_DATE(DATE_FORMAT(d.CollectTime, '%Y-%m-%d'), '%Y-%m-%d %H:%i:%s')"
                    : "STR_TO_DATE(DATE_FORMAT(d.CollectTime, '%Y-%m-%d %H:00:00'), '%Y-%m-%d %H:%i:%s')";

                countSql = string.Format(@"
SELECT COUNT(1) FROM (
    SELECT 1 FROM MON_Data d
    WHERE {0}{1}
    GROUP BY d.DeviceId, {2}
) t", dateFilter, deviceFilter, bucketExpr);

                dataSql = string.Format(@"
SELECT 0 AS Id, d.DeviceId, d.DeviceNo,
       IFNULL(MAX(dev.DeviceName), '') AS DeviceName,
       IFNULL(MAX(a.AreaName), '未分区') AS AreaName,
       {0} AS CollectTime,
       CAST(NULL AS DECIMAL(10,1)) AS TempRaw, CAST(NULL AS DECIMAL(10,1)) AS HumiRaw,
       CAST(NULL AS DECIMAL(10,1)) AS TempValue, CAST(NULL AS DECIMAL(10,1)) AS HumiValue,
       IFNULL(MAX(d.TempOffset), 0) AS TempOffset, IFNULL(MAX(d.HumiOffset), 0) AS HumiOffset,
       MAX(d.IsAlarm) AS IsAlarm,
       COUNT(1) AS SampleCount,
       MIN(d.TempValue) AS TempMin, MAX(d.TempValue) AS TempMax,
       MIN(d.HumiValue) AS HumiMin, MAX(d.HumiValue) AS HumiMax
FROM MON_Data d
LEFT JOIN MON_Device dev ON dev.Id = d.DeviceId
LEFT JOIN MON_Area a ON a.Id = dev.AreaId
WHERE {1}{2}
GROUP BY d.DeviceId, d.DeviceNo, {3}
ORDER BY CollectTime DESC, d.DeviceNo
LIMIT {4},{5}", bucketExpr, dateFilter, deviceFilter, bucketExpr, offset, pageSize);
            }

            var result = new PagedResult<HistoryRow> { PageIndex = pageIndex, PageSize = pageSize };
            result.Total = (int)_db.Database.SqlQuery<long>(countSql).FirstOrDefault();
            result.Items = _db.Database.SqlQuery<HistoryRow>(dataSql).ToList();
            return result;
        }

        /// <summary>
        /// 导出用查询：不分页，但有行数上限（默认 20 万行），防止一次点出几百万行把内存打满。
        /// </summary>
        public List<ExportRow> QueryExport(HistoryQuery query, int maxRows)
        {
            string dateFilter = BuildDateFilter(query, "d");
            string deviceFilter = BuildDeviceFilter(query, "d");

            string sql = @"
SELECT d.DeviceNo, IFNULL(dev.DeviceName, '') AS DeviceName,
       IFNULL(a.AreaName, '未分区') AS AreaName,
       d.CollectTime, d.TempValue, d.HumiValue, d.TempOffset, d.HumiOffset,
       CASE WHEN d.IsAlarm = 1 THEN '超限' ELSE '' END AS AlarmText
FROM MON_Data d
LEFT JOIN MON_Device dev ON dev.Id = d.DeviceId
LEFT JOIN MON_Area a ON a.Id = dev.AreaId
WHERE " + dateFilter + deviceFilter + @"
ORDER BY d.CollectTime, d.DeviceNo
LIMIT " + maxRows;

            return _db.Database.SqlQuery<ExportRow>(sql).ToList();
        }

        /// <summary>首页统计用：历史行数、最早一条时间。</summary>
        public long CountHistory()
        {
            return (long)_db.Database.SqlQuery<long>("SELECT COUNT(1) FROM MON_Data").FirstOrDefault();
        }

        public DateTime? GetEarliestHistoryTime()
        {
            return _db.Database.SqlQuery<DateTime?>("SELECT MIN(CollectTime) FROM MON_Data").FirstOrDefault();
        }

        #endregion

        #region 条件拼装

        /// <summary>
        /// 日期条件。区间语义已改为「精确到分钟」：[from, to]。
        ///
        /// 兼容老的只带日期的链接（?DateFrom=2026-11-25）：结束时间若正好是 00:00:00，
        /// 视为"到当天结束"（+1 天），否则会查不到当天白天的数据。
        /// 时间以字符串常量内联（yyyy-MM-dd HH:mm:ss，不含引号注入风险）。
        /// </summary>
        private static string BuildDateFilter(HistoryQuery query, string alias)
        {
            if (!query.DateFrom.HasValue && !query.DateTo.HasValue)
            {
                // 没传日期默认看最近 12 小时，防止误点「查询」把全表扫一遍
                var to = DateTime.Now;
                var from = to.AddHours(-12);
                return string.Format(" {0}.CollectTime >= '{1:yyyy-MM-dd HH:mm:ss}' AND {0}.CollectTime <= '{2:yyyy-MM-dd HH:mm:ss}' ",
                    alias, from, to);
            }

            var fromTime = query.DateFrom.HasValue ? query.DateFrom.Value : new DateTime(2000, 1, 1);
            var toTime = query.DateTo.HasValue ? query.DateTo.Value : DateTime.Now;

            // 只有日期没有时分（旧链接、收藏夹）：按"整段日期"处理
            if (toTime.TimeOfDay == TimeSpan.Zero) toTime = toTime.AddDays(1).AddSeconds(-1);
            if (fromTime > toTime) fromTime = toTime.Date;

            return string.Format(" {0}.CollectTime >= '{1:yyyy-MM-dd HH:mm:ss}' AND {0}.CollectTime <= '{2:yyyy-MM-dd HH:mm:ss}' ",
                alias, fromTime, toTime);
        }

        /// <summary>设备多选条件。Id 都是 int，直接拼，不存在注入。</summary>
        private static string BuildDeviceFilter(HistoryQuery query, string alias)
        {
            if (query.DeviceIds == null || query.DeviceIds.Count == 0) return "";

            var ids = query.DeviceIds.Where(id => id > 0).Distinct().ToList();
            if (ids.Count == 0) return "";

            return string.Format(" AND {0}.DeviceId IN ({1}) ", alias, string.Join(",", ids));
        }

        #endregion
    }
}
