using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Wsd.AppService.Protocol
{
    /// <summary>
    /// 直连设备的 TCP 短连接收发。
    ///
    /// 为什么不用 Socket.Connect 直接连：
    /// 设备掉线时 Socket.Connect 会阻塞到系统默认超时（20 秒以上），
    /// 用在 Web 请求里会把页面卡死。这里用 BeginConnect + WaitOne 卡住 1 秒左右，
    /// 超时就关连接返回失败，与上位机 LEDConnect 的做法一致。
    /// </summary>
    public static class DeviceTcpClient
    {
        /// <summary>
        /// 发一帧、收一帧。失败抛 InvalidOperationException（消息可直接给现场看）。
        /// </summary>
        public static byte[] Send(string ip, int port, byte[] request, int expectedBytes, int timeoutMs = 1500)
        {
            if (string.IsNullOrWhiteSpace(ip))
            {
                throw new InvalidOperationException("设备没有配置 IP，无法直连下发");
            }
            if (port <= 0 || port > 65535)
            {
                throw new InvalidOperationException("设备端口不合法：" + port);
            }

            IPAddress address;
            if (!IPAddress.TryParse(ip.Trim(), out address))
            {
                throw new InvalidOperationException("设备 IP 格式不正确：" + ip);
            }

            var endpoint = new IPEndPoint(address, port);

            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                socket.ReceiveTimeout = timeoutMs;
                socket.SendTimeout = timeoutMs;
                socket.NoDelay = true;

                try
                {
                    var asyncResult = socket.BeginConnect(endpoint, null, null);
                    bool connected = asyncResult.AsyncWaitHandle.WaitOne(timeoutMs, false);

                    if (!connected || !socket.Connected)
                    {
                        throw new InvalidOperationException(string.Format("连接 {0}:{1} 超时（设备没开机、IP 不对或端口不通）", ip, port));
                    }

                    socket.EndConnect(asyncResult);
                }
                catch (InvalidOperationException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(string.Format("连接 {0}:{1} 失败：{2}", ip, port, ex.Message), ex);
                }

                try
                {
                    socket.Send(request);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("发送指令失败：" + ex.Message, ex);
                }

                var buffer = new byte[Math.Max(expectedBytes, 64)];
                int received = 0;

                try
                {
                    while (received < expectedBytes)
                    {
                        int count = socket.Receive(buffer, received, buffer.Length - received, SocketFlags.None);
                        if (count <= 0) break;
                        received += count;
                    }
                }
                catch (SocketException ex)
                {
                    throw new InvalidOperationException("等待设备应答超时（" + timeoutMs + "ms）：" + ex.SocketErrorCode, ex);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("接收应答失败：" + ex.Message, ex);
                }

                if (received == 0)
                {
                    throw new InvalidOperationException("设备没有应答（连接建立成功但没回数据）");
                }

                var response = new byte[received];
                Array.Copy(buffer, response, received);
                return response;
            }
        }

        /// <summary>
        /// 发一帧、收一帧，并且**校验回包内容**；不通过就把残帧丢掉重来一次。
        ///
        /// 为什么需要它：现场屏偶尔会把上一条请求的迟到响应发回来，表现为
        /// 「回包字节数与请求不符（20 ≠ 4）」「回包功能码不是 0x06（收到 0x03）」这类错位。
        /// 屏不是坏了，是串口那一侧还压着上一帧的尾巴——把那条尾巴读掉丢弃、隔一帧时间再发，
        /// 就能拿到正确回包。第二次仍失败才报错，避免把偶发错位当成通讯中断。
        ///
        /// 连接本身失败（设备没开机、IP 不对）不重试：那种情况等再久也没用。
        /// </summary>
        public static byte[] SendValidated(string ip, int port, byte[] request, int expectedBytes,
                                           Func<byte[], string> validate, int timeoutMs = 1500)
        {
            const int attempts = 2;
            string lastError = null;

            for (int attempt = 1; attempt <= attempts; attempt++)
            {
                byte[] response;

                try
                {
                    response = Send(ip, port, request, expectedBytes, timeoutMs);
                }
                catch (InvalidOperationException ex)
                {
                    // 连不上就别重试：设备没开机 / IP 不对，重试只是白等一个超时
                    if (ex.Message.StartsWith("连接 ", StringComparison.Ordinal)) throw;

                    lastError = ex.Message;

                    if (attempt == attempts)
                    {
                        throw new InvalidOperationException(lastError + "（已重试 1 次）", ex);
                    }

                    Drain(ip, port);
                    continue;
                }

                string error = validate == null ? null : validate(response);

                if (string.IsNullOrEmpty(error))
                {
                    return response;
                }

                lastError = error;

                if (attempt == attempts)
                {
                    throw new InvalidOperationException(error +
                        "（已重试 1 次仍错位：确认没有别的程序/网关在同时访问这台设备）");
                }

                // 关键：不是立刻重发，而是先把设备缓冲里那条"迟到的上一帧"读掉丢掉
                Drain(ip, port);
            }

            throw new InvalidOperationException(lastError ?? "读取失败");
        }

        /// <summary>
        /// 开一条连接，把设备还没发完的残帧读掉丢弃，然后关掉。
        ///
        /// 屏的 Modbus 是"单缓冲 + 主循环处理"：一次超时或被丢弃的请求，它的响应
        /// 还在缓冲里，会在下一次请求时冒出来顶替正确的回包。这里主动读空一次，
        /// 相当于把它"冲掉"。读不到东西（超时）也算正常，静默返回。
        /// </summary>
        public static void Drain(string ip, int port, int waitMs = 120)
        {
            if (string.IsNullOrWhiteSpace(ip)) return;

            IPAddress address;
            if (!IPAddress.TryParse(ip.Trim(), out address)) return;

            try
            {
                using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    socket.ReceiveTimeout = waitMs;
                    socket.SendTimeout = waitMs;
                    socket.NoDelay = true;

                    var asyncResult = socket.BeginConnect(new IPEndPoint(address, port), null, null);
                    if (!asyncResult.AsyncWaitHandle.WaitOne(waitMs, false) || !socket.Connected) return;
                    socket.EndConnect(asyncResult);

                    var junk = new byte[256];
                    for (int i = 0; i < 4; i++)
                    {
                        int count = socket.Receive(junk);
                        if (count <= 0) break;
                    }
                }
            }
            catch
            {
                // 清理动作失败不影响主流程，主流程自己会拿到并报出真实错误
            }
        }

        /// <summary>
        /// 在**同一个 TCP 连接**里依次收发多帧，返回每帧的响应。
        ///
        /// 为什么需要它：现场是「有人网口模块 + 单片机」，模块配的是短连接模式。
        /// 每写一个寄存器都重新建连接时，模块来不及释放上一个会话，
        /// 实测表现为「成功 → 超时 → 成功 → 超时」交替，六次写只能成三次。
        /// Modbus TCP 本来就允许在一个连接里做多个事务，复用连接既避开这个坑，
        /// 也少了 N-1 次三次握手。
        ///
        /// 任一帧失败即抛异常（带帧序号），已成功的帧不回滚——寄存器写是覆盖式，重发即可。
        /// </summary>
        public static System.Collections.Generic.List<byte[]> SendSequence(
            string ip, int port,
            System.Collections.Generic.List<byte[]> requests,
            System.Collections.Generic.List<int> expectedBytes,
            int timeoutMs = 1500,
            int gapMs = 100,
            bool tailMayFail = false)
        {
            if (requests == null || requests.Count == 0)
            {
                throw new InvalidOperationException("没有要发送的指令");
            }
            if (expectedBytes == null || expectedBytes.Count != requests.Count)
            {
                throw new InvalidOperationException("指令与期望长度的数量不一致");
            }

            if (string.IsNullOrWhiteSpace(ip))
            {
                throw new InvalidOperationException("设备没有配置 IP，无法直连下发");
            }
            if (port <= 0 || port > 65535)
            {
                throw new InvalidOperationException("设备端口不合法：" + port);
            }

            IPAddress address;
            if (!IPAddress.TryParse(ip.Trim(), out address))
            {
                throw new InvalidOperationException("设备 IP 格式不正确：" + ip);
            }

            // 注意：这里**不做** Drain。现场模块是短连接模式，每多开一次连接，
            // 它就更可能来不及释放上一个会话（实测会变成"成功/超时"交替）。
            // 残帧清理放在"失败之后重试前"（见 PushModbusCore 的重试分支），
            // 正常路径只建一次连接。

            var results = new System.Collections.Generic.List<byte[]>();

            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                socket.ReceiveTimeout = timeoutMs;
                socket.SendTimeout = timeoutMs;
                socket.NoDelay = true;

                try
                {
                    var asyncResult = socket.BeginConnect(new IPEndPoint(address, port), null, null);
                    bool connected = asyncResult.AsyncWaitHandle.WaitOne(timeoutMs, false);

                    if (!connected || !socket.Connected)
                    {
                        throw new InvalidOperationException(string.Format("连接 {0}:{1} 超时（设备没开机、IP 不对或端口不通）", ip, port));
                    }

                    socket.EndConnect(asyncResult);
                }
                catch (InvalidOperationException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(string.Format("连接 {0}:{1} 失败：{2}", ip, port, ex.Message), ex);
                }

                for (int i = 0; i < requests.Count; i++)
                {
                    // 帧间留空档：现场屏的 Modbus 接收是"单缓冲 + 主循环处理"，
                    // 连续帧挤在一起会互相覆盖。实测 0ms 只有 3/6 成功，100ms 起 6/6 稳定。
                    if (i > 0 && gapMs > 0) Thread.Sleep(gapMs);

                    try
                    {
                        socket.Send(requests[i]);
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(string.Format("第 {0} 帧发送失败：{1}", i + 1, ex.Message), ex);
                    }

                    int expected = expectedBytes[i];
                    var buffer = new byte[Math.Max(expected, 64)];
                    int received = 0;

                    try
                    {
                        while (received < expected)
                        {
                            int count = socket.Receive(buffer, received, buffer.Length - received, SocketFlags.None);
                            if (count <= 0) break;
                            received += count;
                        }
                    }
                    catch (Exception) when (tailMayFail && i == requests.Count - 1)
                    {
                        // 最后一帧（回读）失败不拖累整条指令：前面的写已经成功了。
                        // 塞一个空响应占位，让调用方走"单独重读一次"的兜底逻辑。
                        results.Add(new byte[0]);
                        break;
                    }
                    catch (SocketException ex)
                    {
                        throw new InvalidOperationException(
                            string.Format("第 {0}/{1} 帧等待应答超时（{2}ms）：{3}", i + 1, requests.Count, timeoutMs, ex.SocketErrorCode), ex);
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(string.Format("第 {0} 帧接收失败：{1}", i + 1, ex.Message), ex);
                    }

                    if (received == 0)
                    {
                        if (tailMayFail && i == requests.Count - 1)
                        {
                            results.Add(new byte[0]);
                            break;
                        }

                        throw new InvalidOperationException(string.Format("第 {0}/{1} 帧设备没有应答", i + 1, requests.Count));
                    }

                    var response = new byte[received];
                    Array.Copy(buffer, response, received);
                    results.Add(response);
                }
            }

            return results;
        }

        /// <summary>TCP 端口连通性探测（设备管理页"测试连接"用）。</summary>
        public static bool TestConnect(string ip, int port, out string message, int timeoutMs = 1200)
        {
            try
            {
                IPAddress address;
                if (!IPAddress.TryParse((ip ?? string.Empty).Trim(), out address))
                {
                    message = "IP 格式不正确";
                    return false;
                }

                using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    var asyncResult = socket.BeginConnect(new IPEndPoint(address, port), null, null);
                    bool connected = asyncResult.AsyncWaitHandle.WaitOne(timeoutMs, false);

                    if (!connected || !socket.Connected)
                    {
                        message = string.Format("{0}:{1} 连接超时", ip, port);
                        return false;
                    }

                    socket.EndConnect(asyncResult);
                }

                message = string.Format("{0}:{1} 端口可达", ip, port);
                return true;
            }
            catch (Exception ex)
            {
                message = "连接失败：" + ex.Message;
                return false;
            }
        }
    }
}
