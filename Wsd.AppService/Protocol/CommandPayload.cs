using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Wsd.Common.DtoModel;

namespace Wsd.AppService.Protocol
{
    /// <summary>
    /// MON_Command.Payload 的解析结果。
    ///
    /// 载荷格式（DownlinkPayloadBuilder 生成）：
    /// {
    ///   "protocol": 1,                       // 1 AA55  2 Modbus
    ///   "ip": "192.168.1.101",
    ///   "port": 8000,
    ///   "slaveId": 19,
    ///   "frame": "AA5501...0A",              // AA55 用
    ///   "writes": [{"addr":29,"value":43605,"name":"写保护解锁"}, ...],   // Modbus 用
    ///   "text": "温度 5.0~30.0℃ 补偿 0.0；..."
    /// }
    /// </summary>
    public class CommandPayload
    {
        public int Protocol { get; set; }

        public string Ip { get; set; }

        public int Port { get; set; }

        public int SlaveId { get; set; }

        public string FrameHex { get; set; }

        public List<RegisterWrite> Writes { get; set; }

        public string Text { get; set; }

        public CommandPayload()
        {
            Writes = new List<RegisterWrite>();
        }

        /// <summary>解析失败返回 null（不抛），调用方按"载荷损坏"处理。</summary>
        public static CommandPayload Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;

            try
            {
                var root = JObject.Parse(json);
                var payload = new CommandPayload
                {
                    Protocol = root.Value<int?>("protocol") ?? 0,
                    Ip = root.Value<string>("ip"),
                    Port = root.Value<int?>("port") ?? 0,
                    SlaveId = root.Value<int?>("slaveId") ?? 0,
                    FrameHex = root.Value<string>("frame"),
                    Text = root.Value<string>("text")
                };

                var writes = root["writes"] as JArray;
                if (writes != null)
                {
                    foreach (var item in writes)
                    {
                        payload.Writes.Add(new RegisterWrite
                        {
                            Addr = item.Value<int?>("addr") ?? 0,
                            Value = item.Value<int?>("value") ?? 0,
                            Name = item.Value<string>("name")
                        });
                    }
                }

                return payload;
            }
            catch
            {
                return null;
            }
        }
    }
}
