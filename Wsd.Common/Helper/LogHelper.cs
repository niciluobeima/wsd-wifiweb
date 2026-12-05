using System;
using System.IO;
using System.Text;

namespace Wsd.Common.Helper
{
    /// <summary>
    /// 按天切分的文件日志。写到 App_Data/logs/yyyy-MM-dd.log。
    ///
    /// 为什么不用 log4net/NLog：现场部署是一台内网服务器、一个站点，
    /// 多一个依赖就多一份 dll 版本冲突的风险；这里只需要"出问题能翻到原文"。
    ///
    /// 写日志失败绝不抛异常——日志本身不应该把业务搞挂。
    /// </summary>
    public static class LogHelper
    {
        private static readonly object SyncRoot = new object();

        private static string _logDir;

        /// <summary>
        /// 日志目录。Web 端由 Global.asax 启动时指定（HostingEnvironment.MapPath），
        /// 非 Web 环境（自测工具）自动落到程序目录下 App_Data/logs。
        /// </summary>
        public static void SetLogDirectory(string dir)
        {
            _logDir = dir;
        }

        private static string GetLogDir()
        {
            if (!string.IsNullOrEmpty(_logDir)) return _logDir;

            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var dir = Path.Combine(baseDir, "App_Data", "logs");
            _logDir = dir;
            return dir;
        }

        public static void Info(string message)
        {
            Write("INFO", message, null);
        }

        public static void Warn(string message)
        {
            Write("WARN", message, null);
        }

        public static void Error(string message, Exception ex = null)
        {
            Write("ERROR", message, ex);
        }

        private static void Write(string level, string message, Exception ex)
        {
            try
            {
                var dir = GetLogDir();
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                var file = Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd") + ".log");
                var sb = new StringBuilder();
                sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                  .Append(" [").Append(level).Append("] ")
                  .Append(message);

                if (ex != null)
                {
                    sb.AppendLine();
                    sb.Append(ex.GetType().FullName).Append(": ").Append(ex.Message);
                    sb.AppendLine();
                    sb.Append(ex.StackTrace);
                }

                lock (SyncRoot)
                {
                    File.AppendAllText(file, sb.ToString() + Environment.NewLine, new UTF8Encoding(false));
                }
            }
            catch
            {
                // 磁盘满 / 无权限 都不影响主流程
            }
        }
    }
}
