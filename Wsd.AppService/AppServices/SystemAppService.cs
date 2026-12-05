using System;
using System.Collections.Generic;
using System.Linq;
using Wsd.AppService.Settings;
using Wsd.Common.Const;
using Wsd.Common.DtoModel;
using Wsd.Common.Helper;
using Wsd.Common.Result;
using Wsd.Domain.Entitys.System;
using Wsd.Infrastructure.DBUtility;
using Wsd.Infrastructure.Repositories;

namespace Wsd.AppService.AppServices
{
    /// <summary>
    /// 系统设置：参数配置、用户管理、日志、运行自检。
    /// </summary>
    public class SystemAppService
    {
        #region 参数配置

        /// <summary>读取当前参数（含默认值），供设置页回填。</summary>
        public PlatformSettings GetSettings()
        {
            return SettingsProvider.Current;
        }

        /// <summary>保存参数。采集间隔会被强制收敛到 1~60。</summary>
        public OpResult SaveSettings(PlatformSettings model, int userId, string userName)
        {
            if (model == null) return OpResult.Fail("参数不能为空");

            int interval = model.DefaultIntervalMinutes;
            if (interval < 1) interval = 1;
            if (interval > 60) interval = 60;

            if (model.OfflineMinutes < 1) return OpResult.Fail("离线判定时间至少 1 分钟");
            if (model.OfflineMinutes > 1440) return OpResult.Fail("离线判定时间不能超过 1440 分钟");
            if (model.AlarmSuppressMinutes < 0 || model.AlarmSuppressMinutes > 1440) return OpResult.Fail("报警抑制时间应在 0~1440 分钟之间");
            if (model.ExportMaxRows < 1000 || model.ExportMaxRows > 1000000) return OpResult.Fail("导出上限应在 1000~1000000 行之间");
            if (string.IsNullOrWhiteSpace(model.SystemName)) return OpResult.Fail("平台名称不能为空");

            using (var db = new WsdDbContext())
            {
                var repo = new SysRepository(db);

                repo.SetConfig(WsdConst.ConfigKey.SystemName, model.SystemName.Trim(), "平台名称", "显示在浏览器标题和侧边栏");
                repo.SetConfig(WsdConst.ConfigKey.DefaultInterval, interval.ToString(), "默认采集间隔(分钟)", "新建设备的默认值，范围 1~60");
                repo.SetConfig(WsdConst.ConfigKey.OfflineMinutes, model.OfflineMinutes.ToString(), "离线判定(分钟)", "超过该时间没收到数据即判离线");
                repo.SetConfig(WsdConst.ConfigKey.AlarmSuppressMinutes, model.AlarmSuppressMinutes.ToString(), "报警抑制(分钟)", "同一报警在窗口内反复触发只记一条");
                repo.SetConfig(WsdConst.ConfigKey.AlarmSoundEnabled, model.AlarmSoundEnabled ? "1" : "0", "报警提示音", "1 开启 0 关闭");
                repo.SetConfig(WsdConst.ConfigKey.AutoRegisterDevice, model.AutoRegisterDevice ? "1" : "0", "自动登记新设备", "1 未知编号自动建档 0 直接丢弃");
                repo.SetConfig(WsdConst.ConfigKey.ExportMaxRows, model.ExportMaxRows.ToString(), "导出最大行数", "单次导出上限，防止内存打满");
                repo.SetConfig(WsdConst.ConfigKey.DirectPushEnabled, model.DirectPushEnabled ? "1" : "0", "允许平台直连下发",
                    "1 = 平台直连设备 TCP 下发；0 = 只由现场网关来取指令");
                repo.SetConfig(WsdConst.ConfigKey.HistoryKeepDays, (model.HistoryKeepDays < 0 ? 0 : model.HistoryKeepDays).ToString(),
                    "历史数据保留天数", "0 = 永久保留（默认）；大于 0 时后台每 6 小时清理一次超期数据");

                repo.AddOperLog(new SYS_OperLog
                {
                    UserId = userId,
                    UserName = userName,
                    Module = "系统设置",
                    Action = "保存参数",
                    Detail = string.Format("采集间隔 {0} 分钟，离线 {1} 分钟，报警抑制 {2} 分钟", interval, model.OfflineMinutes, model.AlarmSuppressMinutes),
                    CreateTime = DateTime.Now
                });

                repo.SaveChanges();
            }

            SettingsProvider.Reload();
            return OpResult.Ok("参数已保存，立即生效");
        }

        #endregion

        #region 用户

        public PagedResult<SYS_User> ListUsers(string keyword, int pageIndex, int pageSize)
        {
            using (var db = new WsdDbContext())
            {
                return new SysRepository(db).ListUsers(keyword, pageIndex, pageSize);
            }
        }

        public SYS_User GetUser(int id)
        {
            using (var db = new WsdDbContext())
            {
                return new SysRepository(db).GetUser(id);
            }
        }

        /// <summary>新增用户。不传密码时用默认密码 123456，并提示尽快修改。</summary>
        public OpResult CreateUser(string userName, string realName, string role, string phone, string password, int status, int operatorId, string operatorName)
        {
            if (string.IsNullOrWhiteSpace(userName)) return OpResult.Fail("登录账号不能为空");
            if (userName.Trim().Length < 2) return OpResult.Fail("登录账号至少 2 位");
            if (!IsValidRole(role)) return OpResult.Fail("角色不正确");

            string pwd = string.IsNullOrEmpty(password) ? "123456" : password;
            if (pwd.Length < 6) return OpResult.Fail("密码至少 6 位");

            using (var db = new WsdDbContext())
            {
                var repo = new SysRepository(db);
                if (repo.GetUserByName(userName.Trim()) != null) return OpResult.Fail("该登录账号已存在");

                string salt = CryptoHelper.NewSalt();
                var entity = new SYS_User
                {
                    UserName = userName.Trim(),
                    RealName = realName,
                    Role = role,
                    Phone = phone,
                    PasswordSalt = salt,
                    PasswordHash = CryptoHelper.HashPassword(pwd, salt),
                    Status = status == 1 ? 1 : 0,
                    CreateTime = DateTime.Now,
                    CreateUserId = operatorId
                };

                repo.SaveUser(entity);
                repo.AddOperLog(new SYS_OperLog
                {
                    UserId = operatorId,
                    UserName = operatorName,
                    Module = "用户管理",
                    Action = "新增用户",
                    Detail = string.Format("账号 {0}，角色 {1}", entity.UserName, WsdConst.RoleName(entity.Role)),
                    CreateTime = DateTime.Now
                });
                repo.SaveChanges();

                return OpResult.Ok(string.IsNullOrEmpty(password)
                    ? "用户已创建，初始密码 123456，请提醒本人登录后修改"
                    : "用户已创建");
            }
        }

        /// <summary>编辑用户（不含密码）。</summary>
        public OpResult UpdateUser(int id, string realName, string role, string phone, int status, int operatorId, string operatorName)
        {
            if (!IsValidRole(role)) return OpResult.Fail("角色不正确");

            using (var db = new WsdDbContext())
            {
                var repo = new SysRepository(db);
                var entity = repo.GetUser(id);
                if (entity == null) return OpResult.Fail("用户不存在");

                // 不能把自己降级/停用，否则会把自己锁在门外
                if (entity.Id == operatorId && (status != 1 || role != WsdConst.RoleAdmin))
                {
                    if (entity.Role == WsdConst.RoleAdmin)
                    {
                        return OpResult.Fail("不能停用或降级当前登录的管理员账号");
                    }
                }

                if (entity.Role == WsdConst.RoleAdmin && (status != 1 || role != WsdConst.RoleAdmin) && repo.CountActiveAdmins() <= 1)
                {
                    return OpResult.Fail("系统至少需要保留一个启用状态的超级管理员");
                }

                entity.RealName = realName;
                entity.Role = role;
                entity.Phone = phone;
                entity.Status = status == 1 ? 1 : 0;
                entity.UpdateTime = DateTime.Now;
                entity.UpdateUserId = operatorId;

                repo.AddOperLog(new SYS_OperLog
                {
                    UserId = operatorId,
                    UserName = operatorName,
                    Module = "用户管理",
                    Action = "编辑用户",
                    Detail = string.Format("账号 {0}，角色 {1}，状态 {2}", entity.UserName, WsdConst.RoleName(entity.Role), entity.Status == 1 ? "启用" : "停用"),
                    CreateTime = DateTime.Now
                });

                repo.SaveChanges();
                return OpResult.Ok("用户已保存");
            }
        }

        public OpResult ResetPassword(int id, string newPassword, int operatorId, string operatorName)
        {
            string pwd = string.IsNullOrEmpty(newPassword) ? "123456" : newPassword;
            if (pwd.Length < 6) return OpResult.Fail("密码至少 6 位");

            using (var db = new WsdDbContext())
            {
                var repo = new SysRepository(db);
                var entity = repo.GetUser(id);
                if (entity == null) return OpResult.Fail("用户不存在");

                entity.PasswordSalt = CryptoHelper.NewSalt();
                entity.PasswordHash = CryptoHelper.HashPassword(pwd, entity.PasswordSalt);
                entity.UpdateTime = DateTime.Now;

                repo.AddOperLog(new SYS_OperLog
                {
                    UserId = operatorId,
                    UserName = operatorName,
                    Module = "用户管理",
                    Action = "重置密码",
                    Detail = "账号 " + entity.UserName,
                    CreateTime = DateTime.Now
                });

                repo.SaveChanges();
                return OpResult.Ok("密码已重置为 " + pwd);
            }
        }

        public OpResult DeleteUser(int id, int operatorId, string operatorName)
        {
            if (id == operatorId) return OpResult.Fail("不能删除当前登录账号");

            using (var db = new WsdDbContext())
            {
                var repo = new SysRepository(db);
                var entity = repo.GetUser(id);
                if (entity == null) return OpResult.Fail("用户不存在");

                if (entity.Role == WsdConst.RoleAdmin && repo.CountActiveAdmins() <= 1)
                {
                    return OpResult.Fail("系统至少需要保留一个超级管理员");
                }

                repo.DeleteUser(entity);
                repo.AddOperLog(new SYS_OperLog
                {
                    UserId = operatorId,
                    UserName = operatorName,
                    Module = "用户管理",
                    Action = "删除用户",
                    Detail = "账号 " + entity.UserName,
                    CreateTime = DateTime.Now
                });
                repo.SaveChanges();

                return OpResult.Ok("用户已删除");
            }
        }

        private static bool IsValidRole(string role)
        {
            return role == WsdConst.RoleAdmin || role == WsdConst.RoleOperator || role == WsdConst.RoleViewer;
        }

        #endregion

        #region 日志与自检

        public PagedResult<SYS_OperLog> ListOperLogs(string keyword, DateTime? from, DateTime? to, int pageIndex, int pageSize)
        {
            using (var db = new WsdDbContext())
            {
                return new SysRepository(db).ListOperLogs((keyword ?? string.Empty).Trim(), from, to, pageIndex, pageSize);
            }
        }

        public PagedResult<SYS_LoginLog> ListLoginLogs(string keyword, int pageIndex, int pageSize)
        {
            using (var db = new WsdDbContext())
            {
                return new SysRepository(db).ListLoginLogs(keyword, pageIndex, pageSize);
            }
        }

        /// <summary>运行自检：连库状态、各表行数、服务器时间。部署完先看这一页。</summary>
        public List<KeyValuePair<string, string>> CheckHealth()
        {
            var items = new List<KeyValuePair<string, string>>();

            try
            {
                using (var db = new WsdDbContext())
                {
                    var version = db.Database.SqlQuery<string>("SELECT VERSION()").FirstOrDefault();
                    items.Add(new KeyValuePair<string, string>("数据库连接", "正常"));
                    items.Add(new KeyValuePair<string, string>("MySQL 版本", version ?? "-"));
                    items.Add(new KeyValuePair<string, string>("服务器时间", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
                    items.Add(new KeyValuePair<string, string>("设备数量", db.MON_Device.Count().ToString()));
                    items.Add(new KeyValuePair<string, string>("历史数据行数", db.MON_Data.LongCount().ToString()));
                    items.Add(new KeyValuePair<string, string>("实时数据行数", db.MON_RealTime.Count().ToString()));
                    items.Add(new KeyValuePair<string, string>("报警记录数", db.MON_Alarm.LongCount().ToString()));
                    items.Add(new KeyValuePair<string, string>("待下发指令", db.MON_Command.Count(c => c.Status == 0).ToString()));
                    items.Add(new KeyValuePair<string, string>("用户数量", db.SYS_User.Count().ToString()));
                }
            }
            catch (Exception ex)
            {
                items.Add(new KeyValuePair<string, string>("数据库连接", "失败：" + ex.Message));
                LogHelper.Error("自检失败", ex);
            }

            // 型号/指标四张表是 007 脚本新增的：老库升级时漏跑脚本，这里能直接看出来，
            // 不用等到打开设备编辑页报 500 才发现
            try
            {
                using (var db = new WsdDbContext())
                {
                    items.Add(new KeyValuePair<string, string>("设备型号数", db.MON_DeviceModel.Count().ToString()));
                    items.Add(new KeyValuePair<string, string>("指标阈值行数", db.MON_DeviceMetric.Count().ToString()));
                }
            }
            catch (Exception ex)
            {
                items.Add(new KeyValuePair<string, string>("设备型号/指标", "读取失败：" + ex.Message + "（是否漏跑 007 脚本？）"));
            }

            items.Add(new KeyValuePair<string, string>("程序目录", AppDomain.CurrentDomain.BaseDirectory));
            items.Add(new KeyValuePair<string, string>("运行时版本", Environment.Version.ToString()));
            items.Add(new KeyValuePair<string, string>("操作系统", Environment.OSVersion.ToString()));

            return items;
        }

        #endregion
    }
}
