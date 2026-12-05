using System;
using System.Linq;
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
    /// 账号与登录。
    ///
    /// 安全策略按现场实际能力定：
    /// - 口令 PBKDF2 + 独立盐，不存明文
    /// - 同一账号 10 分钟内失败 5 次锁定 10 分钟（内网暴力破解的主要形态就是脚本重试）
    /// - 登录票据是签名 Cookie，服务端不存会话，IIS 重启不掉线
    /// </summary>
    public class AuthAppService
    {
        private const int MaxFailures = 5;
        private const int LockMinutes = 10;

        /// <summary>登录。成功时返回带角色的用户上下文。</summary>
        public OpResult Login(string userName, string password, string ip, out LoginUserContext user)
        {
            user = null;

            if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password))
            {
                return OpResult.Fail("请输入账号和密码");
            }

            userName = userName.Trim();

            using (var db = new WsdDbContext())
            {
                var repo = new SysRepository(db);

                if (repo.CountRecentLoginFailures(userName, LockMinutes) >= MaxFailures)
                {
                    repo.AddLoginLog(userName, ip, false, "失败次数过多，已临时锁定");
                    repo.SaveChanges();
                    return OpResult.Fail(string.Format("该账号 {0} 分钟内失败超过 {1} 次，请稍后再试", LockMinutes, MaxFailures));
                }

                var entity = repo.GetUserByName(userName);

                if (entity == null || !CryptoHelper.VerifyPassword(password, entity.PasswordSalt, entity.PasswordHash))
                {
                    repo.AddLoginLog(userName, ip, false, "账号或密码错误");
                    repo.SaveChanges();
                    return OpResult.Fail("账号或密码错误");
                }

                if (entity.Status != 1)
                {
                    repo.AddLoginLog(userName, ip, false, "账号已停用");
                    repo.SaveChanges();
                    return OpResult.Fail("该账号已停用，请联系管理员");
                }

                entity.LastLoginTime = DateTime.Now;
                repo.AddLoginLog(userName, ip, true, "登录成功");
                repo.SaveChanges();

                user = new LoginUserContext
                {
                    Id = entity.Id,
                    UserName = entity.UserName,
                    RealName = entity.RealName,
                    Role = entity.Role,
                    RoleName = WsdConst.RoleName(entity.Role)
                };

                return OpResult.Ok("登录成功");
            }
        }

        /// <summary>按 Id 取登录用户上下文（票据校验通过后调用）。</summary>
        public LoginUserContext GetUserContext(int userId)
        {
            using (var db = new WsdDbContext())
            {
                var entity = new SysRepository(db).GetUser(userId);
                if (entity == null || entity.Status != 1) return null;

                return new LoginUserContext
                {
                    Id = entity.Id,
                    UserName = entity.UserName,
                    RealName = entity.RealName,
                    Role = entity.Role,
                    RoleName = WsdConst.RoleName(entity.Role)
                };
            }
        }

        /// <summary>修改自己的密码。</summary>
        public OpResult ChangePassword(int userId, string oldPassword, string newPassword)
        {
            if (string.IsNullOrEmpty(newPassword) || newPassword.Length < 6)
            {
                return OpResult.Fail("新密码至少 6 位");
            }

            using (var db = new WsdDbContext())
            {
                var repo = new SysRepository(db);
                var entity = repo.GetUser(userId);
                if (entity == null) return OpResult.Fail("用户不存在");

                if (!CryptoHelper.VerifyPassword(oldPassword, entity.PasswordSalt, entity.PasswordHash))
                {
                    return OpResult.Fail("原密码不正确");
                }

                entity.PasswordSalt = CryptoHelper.NewSalt();
                entity.PasswordHash = CryptoHelper.HashPassword(newPassword, entity.PasswordSalt);
                entity.UpdateTime = DateTime.Now;
                repo.SaveChanges();

                return OpResult.Ok("密码已修改，请重新登录");
            }
        }
    }
}
