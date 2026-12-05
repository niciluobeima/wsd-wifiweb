using System;
using System.Collections.Generic;

namespace Wsd.Common.DtoModel
{
    /// <summary>
    /// 硬件上报的一条数据点。字段名沿用现场报文（BN / DT / V / T），
    /// 不要改成驼峰，否则老固件发上来的包对不上。
    /// </summary>
    public class SensorItem
    {
        /// <summary>设备编号（对应 MON_Device.DeviceNo）</summary>
        public string BN { get; set; }

        /// <summary>指标：3 温度、4 湿度</summary>
        public string DT { get; set; }

        /// <summary>数值</summary>
        public decimal? V { get; set; }

        /// <summary>采集时间（可选）。不传用服务器收到的时间</summary>
        public string T { get; set; }
    }

    /// <summary>
    /// 上报处理结果。返回给设备的仍然是 "0x00"/"0xFF"，
    /// 这份结果用于写日志和接口自检页展示。
    /// </summary>
    public class IngestResult
    {
        public int Accepted { get; set; }

        public int Ignored { get; set; }

        public int DeviceCount { get; set; }

        public int HistoryRows { get; set; }

        public int AlarmCreated { get; set; }

        public List<string> Details { get; set; }

        public IngestResult()
        {
            Details = new List<string>();
        }

        public void AddDetail(string text)
        {
            // 只留前 20 条，避免一个畸形报文把日志刷爆
            if (Details.Count < 20)
            {
                Details.Add(text);
            }
        }
    }

    /// <summary>
    /// 下发指令的对外传输格式（网关取指令、或页面调试时用）。
    /// </summary>
    public class CommandDto
    {
        public int Id { get; set; }

        public string DeviceNo { get; set; }

        /// <summary>1 阈值/补偿 3 采集间隔</summary>
        public int CmdType { get; set; }

        /// <summary>原始 JSON 载荷</summary>
        public string Payload { get; set; }

        /// <summary>
        /// 有序的寄存器写列表（Modbus 协议用）。
        /// 顺序不能乱：第一条必须是 29 号写保护寄存器（0xAA55），否则屏幕拒绝改参数。
        /// </summary>
        public List<RegisterWrite> Writes { get; set; }

        /// <summary>AA55 协议要发送的 26 字节帧（十六进制字符串），Modbus 协议为空</summary>
        public string FrameHex { get; set; }

        /// <summary>1 AA55 私有帧 2 Modbus TCP</summary>
        public int Protocol { get; set; }

        /// <summary>设备 IP。为空表示只能走网关拉取</summary>
        public string Ip { get; set; }

        public int Port { get; set; }

        public int SlaveId { get; set; }

        /// <summary>人类可读的参数摘要，写进日志和回执</summary>
        public string Text { get; set; }

        /// <summary>
        /// HTTP 上报通道用的参数值：按寄存器 2~7 升序、竖线分隔，
        /// 例如 <c>30|5|0.7|70|30|0</c>。设备收到后直接往对应寄存器写，不用解析 JSON。
        /// </summary>
        public string ParamValue { get; set; }

        public DateTime CreateTime { get; set; }

        public CommandDto()
        {
            Writes = new List<RegisterWrite>();
        }
    }

    /// <summary>一条 Modbus 保持寄存器写入。</summary>
    public class RegisterWrite
    {
        public int Addr { get; set; }

        public int Value { get; set; }

        /// <summary>该寄存器的含义，便于日志排查</summary>
        public string Name { get; set; }
    }
}
