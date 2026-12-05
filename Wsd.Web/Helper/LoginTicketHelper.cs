using System;
using System.Configuration;
using System.Web;
using Wsd.Common.Const;
using Wsd.Common.Helper;

namespace Wsd.Web.Helper
{
    /// <summary>
    /// 登录票据。
    ///
    /// 值 = userId|过期时间戳|签名。签名用 Web.config 里的 TicketSecret 做 HMAC-SHA256，
    /// 客户端改不了 userId（改了签名就对不上）。
    ///
    /// 为什么不用 FormsAuthentication：
    /// 那套默认把用户数据塞进加密票据，换密钥要动配置节且不好自定义有效期；
    /// 这里只有一个 int，自己签一下更直观，也不用依赖 machineKey。
    /// </summary>
    public static class LoginTicketHelper
    {
        private const string CookieName = WsdConst.TicketCookie;

        private static string Secret
        {
            get
            {
                var value = ConfigurationManager.AppSettings["TicketSecret"];
                return string.IsNullOrEmpty(value) ? "wsd-fallback-secret" : value;
            }
        }

        private static int ExpireMinutes
        {
            get
            {
                int minutes;
                if (int.TryParse(ConfigurationManager.AppSettings["TicketExpireMinutes"], out minutes) && minutes > 0)
                {
                    return minutes;
                }
                return WsdConst.TicketExpireMinutes;
            }
        }

        /// <summary>签发票据（登录成功后调用）。</summary>
        public static void Issue(int userId, string userName)
        {
            long expire = ToUnix(DateTime.UtcNow.AddMinutes(ExpireMinutes));
            string raw = userId + "|" + expire + "|" + userName;
            string sign = CryptoHelper.HmacSha256(raw, Secret);

            var cookie = new HttpCookie(CookieName, raw + "|" + sign)
            {
                HttpOnly = true,
                Path = "/",
                Expires = DateTime.Now.AddMinutes(ExpireMinutes)
            };

            HttpContext.Current.Response.Cookies.Set(cookie);
        }

        /// <summary>校验票据，返回用户 Id；无效返回 0。</summary>
        public static int Validate()
        {
            var context = HttpContext.Current;
            if (context == null) return 0;

            var cookie = context.Request.Cookies[CookieName];
            if (cookie == null || string.IsNullOrEmpty(cookie.Value)) return 0;

            var parts = cookie.Value.Split('|');
            if (parts.Length != 4) return 0;

            int userId;
            long expire;
            if (!int.TryParse(parts[0], out userId) || userId <= 0) return 0;
            if (!long.TryParse(parts[1], out expire)) return 0;
            if (expire < ToUnix(DateTime.UtcNow)) return 0;   // 已过期

            string raw = parts[0] + "|" + parts[1] + "|" + parts[2];
            if (!CryptoHelper.VerifyHmac(raw, parts[3], Secret)) return 0;

            return userId;
        }

        /// <summary>退出登录。</summary>
        public static void Clear()
        {
            var context = HttpContext.Current;
            if (context == null) return;

            var cookie = new HttpCookie(CookieName, string.Empty)
            {
                HttpOnly = true,
                Path = "/",
                Expires = DateTime.Now.AddDays(-1)
            };
            context.Response.Cookies.Set(cookie);
        }

        private static long ToUnix(DateTime utc)
        {
            return (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }
    }
}
