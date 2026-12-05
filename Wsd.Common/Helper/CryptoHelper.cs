using System;
using System.Security.Cryptography;
using System.Text;

namespace Wsd.Common.Helper
{
    /// <summary>
    /// 口令散列与登录票据签名。
    ///
    /// 口令用 PBKDF2（Rfc2898DeriveBytes + SHA1，10 万次迭代）：
    /// .NET Framework 4.8 自带实现，不引第三方库；每个账号独立盐值，
    /// 库里泄露也拿不到明文。早年的 MD5 方案不再使用。
    /// </summary>
    public static class CryptoHelper
    {
        private const int SaltSize = 16;
        private const int HashSize = 32;
        private const int Iterations = 100000;

        /// <summary>生成随机盐（Base64）。</summary>
        public static string NewSalt()
        {
            var salt = new byte[SaltSize];
            using (var rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(salt);
            }
            return Convert.ToBase64String(salt);
        }

        /// <summary>按盐值计算口令散列（Base64）。</summary>
        public static string HashPassword(string password, string saltBase64)
        {
            if (password == null) password = string.Empty;
            var salt = Convert.FromBase64String(saltBase64);

            using (var pbkdf2 = new Rfc2898DeriveBytes(password, salt, Iterations))
            {
                var hash = pbkdf2.GetBytes(HashSize);
                return Convert.ToBase64String(hash);
            }
        }

        /// <summary>校验口令。空密码、空散列一律判失败。</summary>
        public static bool VerifyPassword(string password, string saltBase64, string expectedHash)
        {
            if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(saltBase64) || string.IsNullOrEmpty(expectedHash))
            {
                return false;
            }

            try
            {
                var actual = HashPassword(password, saltBase64);
                return SlowEquals(Encoding.UTF8.GetBytes(actual), Encoding.UTF8.GetBytes(expectedHash));
            }
            catch
            {
                // 盐值格式坏了（比如数据库被手工改过）按校验失败处理，不抛给调用方
                return false;
            }
        }

        /// <summary>定长比较，避免按字节提前返回带来的时序差异。</summary>
        private static bool SlowEquals(byte[] a, byte[] b)
        {
            int diff = a.Length ^ b.Length;
            for (int i = 0; i < a.Length && i < b.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }
            return diff == 0;
        }

        /// <summary>HMAC-SHA256 签名，返回 Base64（登录票据防篡改用）。</summary>
        public static string HmacSha256(string text, string secret)
        {
            var key = Encoding.UTF8.GetBytes(secret ?? string.Empty);
            using (var hmac = new HMACSHA256(key))
            {
                var data = Encoding.UTF8.GetBytes(text ?? string.Empty);
                return Convert.ToBase64String(hmac.ComputeHash(data));
            }
        }

        /// <summary>签名比较，同样定长。</summary>
        public static bool VerifyHmac(string text, string sign, string secret)
        {
            if (string.IsNullOrEmpty(sign)) return false;
            var expected = HmacSha256(text, secret);
            return SlowEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(sign));
        }
    }
}
