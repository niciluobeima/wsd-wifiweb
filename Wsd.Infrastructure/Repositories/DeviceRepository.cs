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
    /// 设备与区域仓储。列表类查询走原生 SQL：
    /// 设备列表要同时带区域名、在线判定、未处理报警数，
    /// 用 EF 拼要么写一堆 Include，要么产生 N+1 查询，100 台设备会明显卡。
    /// </summary>
    public class DeviceRepository
    {
        /// <summary>在线判定 SQL 片段用的参数名（与下面查询保持一致）</summary>
        private const string OnlineParam = "@pOnlineSince";

        private readonly WsdDbContext _db;

        public DeviceRepository(WsdDbContext db)
        {
            _db = db;
        }

        #region 区域

        public List<AreaView> ListAreas()
        {
            const string sql = @"
SELECT a.Id, a.AreaName, a.Sort, a.Remark,
       (SELECT COUNT(1) FROM MON_Device d WHERE d.AreaId = a.Id) AS DeviceCount
FROM MON_Area a
ORDER BY a.Sort, a.Id";

            return _db.Database.SqlQuery<AreaView>(sql).ToList();
        }

        public MON_Area GetArea(int id)
        {
            return _db.MON_Area.FirstOrDefault(a => a.Id == id);
        }

        public void SaveArea(MON_Area area)
        {
            if (area.Id > 0) _db.Entry(area).State = System.Data.Entity.EntityState.Modified;
            else _db.MON_Area.Add(area);
        }

        public void DeleteArea(MON_Area area)
        {
            _db.MON_Area.Remove(area);
        }

        public int CountDevicesInArea(int areaId)
        {
            return _db.MON_Device.Count(d => d.AreaId == areaId);
        }

        #endregion

        #region 设备

        public MON_Device GetDevice(int id)
        {
            return _db.MON_Device.FirstOrDefault(d => d.Id == id);
        }

        public MON_Device GetDeviceByNo(string deviceNo)
        {
            if (string.IsNullOrWhiteSpace(deviceNo)) return null;
            var no = deviceNo.Trim();
            return _db.MON_Device.FirstOrDefault(d => d.DeviceNo == no);
        }

        public List<MON_Device> GetAllDevices(bool onlyEnabled = false)
        {
            var query = _db.MON_Device.AsQueryable();
            if (onlyEnabled) query = query.Where(d => d.Status == 1);
            return query.ToList();
        }

        /// <summary>下拉框用的设备清单（编号 + 名称）。</summary>
        public List<KeyValuePair<int, string>> GetDeviceOptions()
        {
            return _db.MON_Device
                      .OrderBy(d => d.DeviceNo)
                      .Select(d => new { d.Id, d.DeviceNo, d.DeviceName })
                      .ToList()
                      .Select(d => new KeyValuePair<int, string>(d.Id, d.DeviceNo + " · " + d.DeviceName))
                      .ToList();
        }

        public void SaveDevice(MON_Device device)
        {
            if (device.Id > 0)
            {
                _db.Entry(device).State = System.Data.Entity.EntityState.Modified;
            }
            else
            {
                _db.MON_Device.Add(device);
            }
        }

        public void DeleteDevice(MON_Device device)
        {
            _db.MON_Device.Remove(device);
        }

        public void SaveChanges()
        {
            _db.SaveChanges();
        }

        /// <summary>
        /// 分页查设备列表（设备台账）。
        ///
        /// offlineMinutes 是"多久没上报算离线"的全局设置，但它不会小于
        /// 该设备采集间隔的 2 倍（GREATEST 那段）——
        /// 否则阈值等于采集间隔时，每两个周期之间都会闪一下"离线"。
        ///
        /// 结构上分两层：
        ///   内层 SELECT 负责把设备、区域、实时值拼成一行，并把"在线与否"算成 OnlineStatus 列；
        ///   外层 WHERE 只对 OnlineStatus / ParamsDirty 这类派生列做筛选。
        /// 为什么不用一层：在线判定要引用 @p0（离线分钟数），如果 WHERE 里再写一遍这个表达式，
        /// 同一个 SQL 里 @p0 会出现两次，而 EF 的 SqlQuery 是按顺序绑位置参数的，
        /// 很容易错位。包一层之后 @p0 只出现一次，"筛选口径"和"标签口径"物理上就是同一段代码。
        /// </summary>
        public PagedResult<DeviceListView> QueryDevices(DeviceQuery query, int offlineMinutes)
        {
            // 内层筛选：都作用在 MON_Device 上。参数从 @p1 开始，@p0 固定留给离线分钟数。
            var innerWhere = new List<string> { "1=1" };
            var args = new List<object> { offlineMinutes };
            int argIndex = 1;

            if (!string.IsNullOrWhiteSpace(query.Keyword))
            {
                innerWhere.Add("(d.DeviceNo LIKE CONCAT('%', @p" + argIndex + ", '%') OR d.DeviceName LIKE CONCAT('%', @p" + argIndex + ", '%') OR d.InstallAddress LIKE CONCAT('%', @p" + argIndex + ", '%'))");
                args.Add(query.Keyword.Trim());
                argIndex++;
            }
            if (query.AreaId.HasValue && query.AreaId.Value > 0)
            {
                innerWhere.Add("d.AreaId = @p" + argIndex);
                args.Add(query.AreaId.Value);
                argIndex++;
            }
            if (query.Status.HasValue)
            {
                innerWhere.Add("d.Status = @p" + argIndex);
                args.Add(query.Status.Value);
                argIndex++;
            }

            // 外层筛选：作用在派生列上，不需要额外参数
            var outerWhere = new List<string>();
            if (query.OnlineStatus.HasValue)
            {
                outerWhere.Add("t.OnlineStatus = " + (query.OnlineStatus.Value == 1 ? "1" : "0"));
            }
            if (query.PendingOnly)
            {
                outerWhere.Add("t.ParamsDirty = 1");
            }

            string innerWhereSql = string.Join(" AND ", innerWhere);
            string outerWhereSql = outerWhere.Count == 0 ? "" : "WHERE " + string.Join(" AND ", outerWhere);

            int pageIndex = query.PageIndex < 1 ? 1 : query.PageIndex;
            int pageSize = query.PageSize < 1 ? 20 : query.PageSize;

            // 在线判定片段：一处定义，SELECT 的 OnlineStatus 与统计查询共用
            const string onlineCase = @"
CASE WHEN d.LastOnlineTime IS NOT NULL
          AND d.LastOnlineTime >= DATE_SUB(NOW(), INTERVAL GREATEST(@p0, d.IntervalMinutes * 2) MINUTE)
     THEN 1 ELSE 0 END";

            string dataInner = @"
SELECT d.Id, d.DeviceNo, d.DeviceName, d.AreaId,
       IFNULL(a.AreaName, '未分区') AS AreaName,
       d.Model, d.InstallAddress,
       d.TempUp, d.TempDown, d.HumiUp, d.HumiDown,
       d.TempOffset, d.HumiOffset,
       d.Protocol, IFNULL(d.IpAddress, '') AS IpAddress, d.Port, d.SlaveId,
       d.UplinkMode,
       d.IntervalMinutes, d.AlarmEnabled, d.Status, d.ParamsDirty,
       " + onlineCase + @" AS OnlineStatus,
       d.LastOnlineTime, d.Remark,
       r.TempValue, r.HumiValue, r.CollectTime
FROM MON_Device d
LEFT JOIN MON_Area a ON a.Id = d.AreaId
LEFT JOIN MON_RealTime r ON r.DeviceId = d.Id
WHERE " + innerWhereSql;

            // COUNT 用精简内层：不 JOIN 区域和实时表，只需要能支撑外层筛选的两列
            string countInner = @"
SELECT d.Id, d.ParamsDirty, " + onlineCase + @" AS OnlineStatus
FROM MON_Device d
WHERE " + innerWhereSql;

            string countSql = "SELECT COUNT(1) FROM (" + countInner + ") t " + outerWhereSql;

            string dataSql = "SELECT * FROM (" + dataInner + ") t " + outerWhereSql +
                             " ORDER BY LENGTH(t.DeviceNo), t.DeviceNo LIMIT " + ((pageIndex - 1) * pageSize) + "," + pageSize;

            var result = new PagedResult<DeviceListView> { PageIndex = pageIndex, PageSize = pageSize };

            // COUNT 在 MySQL 里是 BIGINT，直接用 long 接再转 int，避免 EF 标量映射报类型转换错误
            result.Total = (int)_db.Database.SqlQuery<long>(countSql, args.ToArray()).FirstOrDefault();
            result.Items = _db.Database.SqlQuery<DeviceListView>(dataSql, args.ToArray()).ToList();

            foreach (var item in result.Items)
            {
                item.LimitSummary = item.RangeText;
            }

            return result;
        }

        /// <summary>
        /// 设备管理页顶部统计条。一条 SQL 出全部数字，避免为了 5 个数字查 5 次。
        ///
        /// 在线口径与列表完全一致（同一个 GREATEST 表达式），否则会出现
        /// "统计说在线 4 台、列表里数出来 5 台"这种没法解释的情况。
        /// 停用的设备不计入离线数——否则一批停用设备会把离线数顶得吓人。
        /// </summary>
        public DeviceStatView QueryDeviceStats(int offlineMinutes)
        {
            const string sql = @"
SELECT COUNT(1) AS Total,
       CAST(IFNULL(SUM(CASE WHEN d.Status = 1 THEN 1 ELSE 0 END), 0) AS SIGNED) AS Enabled,
       CAST(IFNULL(SUM(CASE WHEN d.Status = 1 AND online.OnlineStatus = 1 THEN 1 ELSE 0 END), 0) AS SIGNED) AS Online,
       CAST(IFNULL(SUM(CASE WHEN d.Status = 1 AND online.OnlineStatus = 0 THEN 1 ELSE 0 END), 0) AS SIGNED) AS Offline,
       CAST(IFNULL(SUM(CASE WHEN d.ParamsDirty = 1 THEN 1 ELSE 0 END), 0) AS SIGNED) AS Pending,
       CAST(IFNULL(SUM(CASE WHEN d.Status = 0 THEN 1 ELSE 0 END), 0) AS SIGNED) AS Disabled
FROM MON_Device d
LEFT JOIN (
    SELECT d2.Id,
           CASE WHEN d2.LastOnlineTime IS NOT NULL
                     AND d2.LastOnlineTime >= DATE_SUB(NOW(), INTERVAL GREATEST(@p0, d2.IntervalMinutes * 2) MINUTE)
                THEN 1 ELSE 0 END AS OnlineStatus
    FROM MON_Device d2
) online ON online.Id = d.Id";

            return _db.Database.SqlQuery<DeviceStatView>(sql, offlineMinutes).FirstOrDefault()
                   ?? new DeviceStatView();
        }

        /// <summary>
        /// 单台设备的实时值。编辑页顶部那块"当前读数"用它——
        /// 调补偿、核对限值时能直接看到屏现在报的是多少，不用来回切换页面。
        /// 在线状态不在这里算（编辑页只需要值和采集时间）。
        /// </summary>
        public RealtimeRow GetRealtime(int deviceId)
        {
            const string sql = @"
SELECT d.Id AS DeviceId, d.DeviceNo, d.DeviceName,
       IFNULL(a.AreaName, '未分区') AS AreaName,
       r.TempValue, r.HumiValue,
       d.TempUp, d.TempDown, d.HumiUp, d.HumiDown,
       0 AS OnlineStatus,
       r.CollectTime
FROM MON_Device d
LEFT JOIN MON_Area a ON a.Id = d.AreaId
LEFT JOIN MON_RealTime r ON r.DeviceId = d.Id
WHERE d.Id = @p0";

            return _db.Database.SqlQuery<RealtimeRow>(sql, deviceId).FirstOrDefault();
        }

        /// <summary>
        /// 看板数据：设备 + 实时值 + 区域，一次查完。
        /// </summary>
        public List<RealtimeRow> QueryRealtimeRows(int offlineMinutes)
        {
            string sql = @"
SELECT d.Id AS DeviceId, d.DeviceNo, d.DeviceName,
       IFNULL(a.AreaName, '未分区') AS AreaName,
       r.TempValue, r.HumiValue,
       d.TempUp, d.TempDown, d.HumiUp, d.HumiDown,
       CASE WHEN d.LastOnlineTime IS NOT NULL
                 AND d.LastOnlineTime >= DATE_SUB(NOW(), INTERVAL GREATEST(@p0, d.IntervalMinutes * 2) MINUTE)
            THEN 1 ELSE 0 END AS OnlineStatus,
       r.CollectTime
FROM MON_Device d
LEFT JOIN MON_Area a ON a.Id = d.AreaId
LEFT JOIN MON_RealTime r ON r.DeviceId = d.Id
WHERE d.Status = 1
ORDER BY LENGTH(d.DeviceNo), d.DeviceNo";

            // 传分钟数：判定时在 SQL 里跟每台设备的采集间隔取大
            return _db.Database.SqlQuery<RealtimeRow>(sql, offlineMinutes).ToList();
        }

        #endregion
    }
}
