using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using Wsd.Common.Result;
using Wsd.Common.Const;
using Wsd.Common.Helper;
using Wsd.Domain.Entitys.System;
using Wsd.Infrastructure.DBUtility;
using Wsd.Infrastructure.Repositories;

namespace Wsd.AppService.AppServices
{
    /// <summary>
    /// 数据维护：统计各表规模、按时间删除历史数据、一键清空。
    ///
    /// 为什么需要它：历史表是增长最快的表（100 台设备 × 每 10 分钟一条 ≈ 每天 1.4 万行，
    /// 一年 500 万行）。合同要求"数据永久保存"，所以默认不自动删；
    /// 但现场排查、验收清库、磁盘吃紧时需要能主动删一段，这个入口就是干这个的。
    ///
    /// 删除一律**分批**（每批 5000 行）：一条 DELETE 删几百万行会长时间锁表，
    /// 采集线程写入会被堵住，表现为"数据突然不入库了"。
    /// </summary>
    public class MaintenanceAppService
    {
        private const int BatchSize = 5000;

        /// <summary>各表当前规模 + 保留策略，供页面显示。</summary>
        public Dictionary<string, string> Stats()
        {
            var result = new Dictionary<string, string>();

            using (var db = new WsdDbContext())
            {
                result["历史数据"] = db.MON_Data.LongCount().ToString("N0") + " 行";
                result["实时数据"] = db.MON_RealTime.Count().ToString("N0") + " 行";
                result["报警记录"] = db.MON_Alarm.LongCount().ToString("N0") + " 行";
                result["下发指令"] = db.MON_Command.LongCount().ToString("N0") + " 行";
                result["操作日志"] = db.SYS_OperLog.LongCount().ToString("N0") + " 行";
                result["登录日志"] = db.SYS_LoginLog.LongCount().ToString("N0") + " 行";

                var earliest = db.Database
                                 .SqlQuery<DateTime?>("SELECT MIN(CollectTime) FROM MON_Data")
                                 .FirstOrDefault();

                result["最早数据"] = earliest.HasValue
                    ? earliest.Value.ToString("yyyy-MM-dd HH:mm")
                    : "暂无";

                result["保留策略"] = "永久保留";
            }

            return result;
        }

        /// <summary>
        /// 删除指定时间之前的历史数据（MON_Data）。before 当天 0 点之前全部删掉。
        /// 返回实际删除行数，失败时返回 -1 并带错误说明。
        /// </summary>
        public OpResult DeleteHistoryBefore(DateTime before, int userId, string userName)
        {
            if (before.Year < 2000 || before > DateTime.Now.AddDays(1))
            {
                return OpResult.Fail("删除时间不合理，请选择 2000 年之后、且不晚于明天的日期");
            }

            int total;
            string error;

            if (!DeleteInBatches(before, out total, out error))
            {
                return OpResult.Fail(string.Format("已删除 {0} 行后中断：{1}", total, error));
            }

            if (total == 0)
            {
                return OpResult.Ok("该日期之前没有数据，无需删除");
            }

            WriteLog(userId, userName, "删除历史数据",
                string.Format("删除 {0:yyyy-MM-dd} 之前的历史数据，共 {1} 行", before, total));

            return OpResult.Ok(string.Format("已删除 {0:yyyy-MM-dd} 之前的 {1} 行历史数据", before, total));
        }

        /// <summary>清空全部历史数据（危险操作，页面要求二次确认）。</summary>
        public OpResult ClearHistory(int userId, string userName)
        {
            int total;
            string error;

            if (!DeleteInBatches(DateTime.Now.AddDays(1), out total, out error))
            {
                return OpResult.Fail(string.Format("已删除 {0} 行后中断：{1}", total, error));
            }

            WriteLog(userId, userName, "清空历史数据", string.Format("清空全部历史数据，共 {0} 行", total));

            return OpResult.Ok(string.Format("已清空 {0} 行历史数据", total));
        }

        /// <summary>
        /// 按保留天数清理（后台定时调用）。keepDays &lt;= 0 直接返回 0，不删任何东西
        /// —— 合同要求永久保存，默认配置就是 0。
        /// </summary>
        public int PurgeExpired(int keepDays)
        {
            if (keepDays <= 0) return 0;

            var before = DateTime.Now.Date.AddDays(-keepDays);

            int total;
            string error;

            if (!DeleteInBatches(before, out total, out error))
            {
                LogHelper.Error(string.Format("按保留天数清理历史数据中断，已删 {0} 行：{1}", total, error));
            }
            else if (total > 0)
            {
                WriteLog(0, "系统", "自动清理历史数据",
                    string.Format("保留 {0} 天，删除 {1:yyyy-MM-dd} 之前的 {2} 行", keepDays, before, total));
            }

            return total;
        }

        /// <summary>分批删除，每批最多 5000 行，删到没有了为止。</summary>
        private static bool DeleteInBatches(DateTime before, out int total, out string error)
        {
            total = 0;
            error = null;

            using (var db = new WsdDbContext())
            {
                // MySQL 的 DELETE ... LIMIT 才支持分批；用 EF 的 RemoveRange 会把整段数据读进内存
                string sql = "DELETE FROM MON_Data WHERE CollectTime < {0} LIMIT " + BatchSize;

                try
                {
                    while (true)
                    {
                        int affected = db.Database.ExecuteSqlCommand(sql, before);

                        total += affected;

                        if (affected < BatchSize) break;

                        // 每批之间歇一下，给采集写入让路
                        System.Threading.Thread.Sleep(50);
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return false;
                }
            }
        }

        private static void WriteLog(int userId, string userName, string action, string detail)
        {
            try
            {
                using (var db = new WsdDbContext())
                {
                    new SysRepository(db).AddOperLog(new SYS_OperLog
                    {
                        UserId = userId,
                        UserName = userName,
                        Module = "数据维护",
                        Action = action,
                        Detail = detail,
                        CreateTime = DateTime.Now
                    });
                }
            }
            catch (Exception ex)
            {
                LogHelper.Error("写数据维护日志失败", ex);
            }
        }
    }
}
