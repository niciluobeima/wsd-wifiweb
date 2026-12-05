using System;
using System.Collections.Concurrent;

namespace Wsd.AppService.Protocol
{
    /// <summary>
    /// 按设备（IP:端口）串行化 Modbus 访问。
    ///
    /// 为什么必须有它：现场屏的 Modbus 响应没有事务号校验能力，靠"一问一答"顺序保证对应关系。
    /// 平台有两条独立线程会去连同一台屏——轮询采集（每 N 分钟）和下发补发（每 5 秒检查待办）。
    /// 两边撞在一起时，屏上还压着上一条没发完的应答，下一条请求读到的就是上一条的回包，
    /// 表现为：写寄存器回包功能码是 0x03（本该是 0x06）、回读字节数不对、
    /// 甚至把 2~7 号参数寄存器错当成 0/1 号当前值读回来（页面显示 26.0℃ 这种假读数）。
    /// 这些错误都是"看起来成功了但值是错的"，比直接超时更难查，所以从源头串行化。
    ///
    /// 粒度按设备而不是全局：100 台设备是各连各的，串行化一台不该拖住其他台。
    /// </summary>
    public static class DeviceGate
    {
        private static readonly ConcurrentDictionary<string, object> Locks =
            new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        /// <summary>取某台设备对应的锁对象。</summary>
        public static object For(string ip, int port)
        {
            string key = (ip ?? string.Empty).Trim() + ":" + port;
            return Locks.GetOrAdd(key, k => new object());
        }

        /// <summary>在该设备的独占窗口里执行一段访问。</summary>
        public static T Run<T>(string ip, int port, Func<T> action)
        {
            lock (For(ip, port))
            {
                return action();
            }
        }
    }
}
