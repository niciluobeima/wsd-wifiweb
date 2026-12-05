using System;
using Newtonsoft.Json.Linq;
using Wsd.Common.Const;
using Wsd.Common.Helper;

namespace Wsd.Common.DtoModel
{
    /// <summary>
    /// 「下发记录」列表行。
    ///
    /// 载荷（Payload）是一段 JSON，类型不同结构也不同，所以这里不反序列化成强类型，
    /// 只把列表要显示的两样东西取出来：协议（AA55 / Modbus）和一句参数摘要。
    /// 取不到就算了，列表照样能显示，不会因为一条脏数据整页报错。
    /// </summary>
    public class CommandListView
    {
        public int Id { get; set; }

        public int DeviceId { get; set; }

        public string DeviceNo { get; set; }

        public string DeviceName { get; set; }

        /// <summary>1 阈值/补偿 3 采集间隔</summary>
        public int CmdType { get; set; }

        public string Payload { get; set; }

        /// <summary>0 待下发 1 已取走 2 成功 3 失败</summary>
        public int Status { get; set; }

        public int RetryCount { get; set; }

        public DateTime CreateTime { get; set; }

        public DateTime? SendTime { get; set; }

        public DateTime? AckTime { get; set; }

        public string AckMessage { get; set; }

        public string CmdTypeText
        {
            get { return WsdConst.CmdTypeName(CmdType); }
        }

        /// <summary>载荷里的协议：1 AA55 私有帧 / 2 Modbus；解析不出来返回 0</summary>
        public int Protocol
        {
            get
            {
                var payload = ReadPayload();
                return payload == null ? 0 : payload.Value<int?>("protocol") ?? 0;
            }
        }

        /// <summary>载荷里那句人类可读的参数摘要，例如「温度 0~60℃ 补偿 0」</summary>
        public string Summary
        {
            get
            {
                var payload = ReadPayload();
                if (payload == null) return Payload;

                string text = payload.Value<string>("text");
                return string.IsNullOrEmpty(text) ? Payload : text;
            }
        }

        private JObject ReadPayload()
        {
            if (string.IsNullOrWhiteSpace(Payload)) return null;

            try
            {
                var token = JToken.Parse(Payload);
                return token as JObject;
            }
            catch
            {
                return null;
            }
        }
    }
}
