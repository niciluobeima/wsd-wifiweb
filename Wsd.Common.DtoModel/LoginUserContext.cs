using System;

namespace Wsd.Common.DtoModel
{
    /// <summary>
    /// 登录用户上下文。写在 Cookie 票据里的是 UserId，
    /// 这个对象按需从库里装配（含角色），页面靠它判权限。
    /// </summary>
    public class LoginUserContext
    {
        public int Id { get; set; }

        public string UserName { get; set; }

        public string RealName { get; set; }

        /// <summary>Admin / Operator / Viewer</summary>
        public string Role { get; set; }

        public string RoleName { get; set; }

        /// <summary>是否可写操作（管理员 / 值班员）</summary>
        public bool CanWrite
        {
            get { return Role == "Admin" || Role == "Operator"; }
        }

        /// <summary>是否管理员</summary>
        public bool IsAdmin
        {
            get { return Role == "Admin"; }
        }

        public string DisplayName
        {
            get { return string.IsNullOrEmpty(RealName) ? UserName : RealName; }
        }
    }
}
