using System;
using System.Collections.Generic;
using System.Linq;
using Wsd.Common.DtoModel;
using Wsd.Common.Helper;
using Wsd.Common.Result;
using Wsd.Domain.Entitys.System;
using Wsd.Infrastructure.DBUtility;

namespace Wsd.Infrastructure.Repositories
{
    /// <summary>
    /// 系统域仓储：用户、参数配置、日志。
    ///
    /// 仓储只做数据访问，不做业务判断（比如"最后一个管理员不能删"在服务层判断），
    /// 这样换页面、换接口都不用改这里。
    /// </summary>
    public class SysRepository
    {
        private readonly WsdDbContext _db;

        public SysRepository(WsdDbContext db)
        {
            _db = db;
        }

        #region 用户

        public SYS_User GetUser(int id)
        {
            return _db.SYS_User.FirstOrDefault(u => u.Id == id);
        }

        public SYS_User GetUserByName(string userName)
        {
            if (string.IsNullOrWhiteSpace(userName)) return null;
            return _db.SYS_User.FirstOrDefault(u => u.UserName == userName);
        }

        public PagedResult<SYS_User> ListUsers(string keyword, int pageIndex, int pageSize)
        {
            var query = _db.SYS_User.AsQueryable();

            if (!string.IsNullOrWhiteSpace(keyword))
            {
                var kw = keyword.Trim();
                query = query.Where(u => u.UserName.Contains(kw) || u.RealName.Contains(kw));
            }

            var result = new PagedResult<SYS_User> { PageIndex = pageIndex, PageSize = pageSize };
            result.Total = query.Count();
            result.Items = query.OrderBy(u => u.Id)
                                .Skip((pageIndex - 1) * pageSize)
                                .Take(pageSize)
                                .ToList();
            return result;
        }

        public void SaveUser(SYS_User user)
        {
            if (user.Id > 0)
            {
                _db.Entry(user).State = System.Data.Entity.EntityState.Modified;
            }
            else
            {
                _db.SYS_User.Add(user);
            }
        }

        public void DeleteUser(SYS_User user)
        {
            _db.SYS_User.Remove(user);
        }

        public int CountActiveAdmins()
        {
            return _db.SYS_User.Count(u => u.Role == "Admin" && u.Status == 1);
        }

        public void SaveChanges()
        {
            _db.SaveChanges();
        }

        #endregion

        #region 参数配置

        /// <summary>一次性取出全部配置，服务层再按默认值兜底。</summary>
        public Dictionary<string, string> GetConfigs()
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in _db.SYS_Config.ToList())
            {
                if (!dict.ContainsKey(item.ConfigKey))
                {
                    dict[item.ConfigKey] = item.ConfigValue;
                }
            }
            return dict;
        }

        public void SetConfig(string key, string value, string name = null, string remark = null)
        {
            var entity = _db.SYS_Config.FirstOrDefault(c => c.ConfigKey == key);
            if (entity == null)
            {
                entity = new SYS_Config
                {
                    ConfigKey = key,
                    ConfigName = name ?? key,
                    Remark = remark,
                    ConfigValue = value,
                    UpdateTime = DateTime.Now
                };
                _db.SYS_Config.Add(entity);
            }
            else
            {
                entity.ConfigValue = value;
                entity.UpdateTime = DateTime.Now;
                if (!string.IsNullOrEmpty(name)) entity.ConfigName = name;
            }
        }

        #endregion

        #region 日志

        public void AddOperLog(SYS_OperLog log)
        {
            if (log.CreateTime == default(DateTime)) log.CreateTime = DateTime.Now;
            log.Detail = ValueHelper.Truncate(log.Detail, 1000);
            _db.SYS_OperLog.Add(log);
        }

        public PagedResult<SYS_OperLog> ListOperLogs(string keyword, DateTime? from, DateTime? to, int pageIndex, int pageSize)
        {
            var query = _db.SYS_OperLog.AsQueryable();

            if (!string.IsNullOrWhiteSpace(keyword))
            {
                var kw = keyword.Trim();
                query = query.Where(l => l.UserName.Contains(kw) || l.Module.Contains(kw) || l.Action.Contains(kw));
            }
            if (from.HasValue)
            {
                // 先取到局部变量再进表达式：EF6 + MySQL Provider 只能翻译列与参数比较，
                // 翻译不了 DateTime.AddDays 这类方法调用（会抛 NotSupportedException）。
                var fromTime = from.Value;
                query = query.Where(l => l.CreateTime >= fromTime);
            }
            if (to.HasValue)
            {
                // 用「< 次日 0 点」做半开区间，同样把计算提到表达式外面
                var toExclusive = to.Value.Date.AddDays(1);
                query = query.Where(l => l.CreateTime < toExclusive);
            }

            var result = new PagedResult<SYS_OperLog> { PageIndex = pageIndex, PageSize = pageSize };
            result.Total = query.Count();
            result.Items = query.OrderByDescending(l => l.Id)
                                .Skip((pageIndex - 1) * pageSize)
                                .Take(pageSize)
                                .ToList();
            return result;
        }

        public void AddLoginLog(string userName, string ip, bool success, string message)
        {
            _db.SYS_LoginLog.Add(new SYS_LoginLog
            {
                UserName = ValueHelper.Truncate(userName, 50),
                Ip = ValueHelper.Truncate(ip, 50),
                Result = success ? 1 : 0,
                Message = ValueHelper.Truncate(message, 200),
                CreateTime = DateTime.Now
            });
        }

        /// <summary>统计最近 N 分钟内同一账号的连续失败次数（登录限流用）。</summary>
        public int CountRecentLoginFailures(string userName, int minutes)
        {
            var since = DateTime.Now.AddMinutes(-minutes);
            return _db.SYS_LoginLog.Count(l => l.UserName == userName && l.Result == 0 && l.CreateTime >= since);
        }

        public PagedResult<SYS_LoginLog> ListLoginLogs(string keyword, int pageIndex, int pageSize)
        {
            var query = _db.SYS_LoginLog.AsQueryable();
            if (!string.IsNullOrWhiteSpace(keyword))
            {
                var kw = keyword.Trim();
                query = query.Where(l => l.UserName.Contains(kw) || l.Ip.Contains(kw));
            }

            var result = new PagedResult<SYS_LoginLog> { PageIndex = pageIndex, PageSize = pageSize };
            result.Total = query.Count();
            result.Items = query.OrderByDescending(l => l.Id)
                                .Skip((pageIndex - 1) * pageSize)
                                .Take(pageSize)
                                .ToList();
            return result;
        }

        #endregion
    }
}
