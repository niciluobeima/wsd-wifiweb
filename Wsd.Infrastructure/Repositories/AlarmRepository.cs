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
    /// 报警仓储。
    ///
    /// 报警不是「每次超限插一条」——那样 100 台设备一天能刷出几千条，值班员根本看不过来。
    /// 规则是：同设备同指标只维护一条「活跃报警」，持续超限就更新极值和时间，
    /// 回到范围内填 Recovery，值班员处理后才结束。
    /// </summary>
    public class AlarmRepository
    {
        private readonly WsdDbContext _db;

        public AlarmRepository(WsdDbContext db)
        {
            _db = db;
        }

        /// <summary>取一批设备当前活跃的报警（一次查询，避免上报时每台设备各查一次）。</summary>
        public List<MON_Alarm> GetActiveBatch(List<int> deviceIds)
        {
            if (deviceIds == null || deviceIds.Count == 0) return new List<MON_Alarm>();

            return _db.MON_Alarm
                      .Where(a => deviceIds.Contains(a.DeviceId) && a.RecoverTime == null && a.Status == 0)
                      .ToList();
        }

        /// <summary>取一批设备最近一次的报警记录（用于抖动抑制判断）。</summary>
        public List<MON_Alarm> GetLatestBatch(List<int> deviceIds, DateTime since)
        {
            if (deviceIds == null || deviceIds.Count == 0) return new List<MON_Alarm>();

            return _db.MON_Alarm
                      .Where(a => deviceIds.Contains(a.DeviceId) && a.AlarmTime >= since)
                      .OrderByDescending(a => a.Id)
                      .ToList();
        }

    }

}
