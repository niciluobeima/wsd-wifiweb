using System;
using System.Collections.Generic;

namespace Wsd.Common.DtoModel
{
    /// <summary>
    /// 设备查询条件。
    /// </summary>
    public class DeviceQuery
    {
        public string Keyword { get; set; }

        public int? AreaId { get; set; }

        /// <summary>1 启用 0 停用，null 全部</summary>
        public int? Status { get; set; }

        /// <summary>
        /// 在线状态筛选：1 只看在线，0 只看离线，null 全部。
        /// 判定口径与列表里的在线标签完全一致（超过 max(系统设置, 采集间隔×2) 分钟无数据算离线），
        /// 所以筛选结果跟肉眼看到的一致，不会出现"筛在线却混进离线设备"。
        /// </summary>
        public int? OnlineStatus { get; set; }

        /// <summary>只看"改过档案但还没成功下发到屏"的设备（ParamsDirty = 1）</summary>
        public bool PendingOnly { get; set; }

        public int PageIndex { get; set; }

        public int PageSize { get; set; }

        public DeviceQuery()
        {
            PageIndex = 1;
            PageSize = 20;
        }
    }

    /// <summary>
    /// 设备列表行。
    /// </summary>
    public class DeviceListView
    {
        public int Id { get; set; }

        public string DeviceNo { get; set; }

        public string DeviceName { get; set; }

        public int? AreaId { get; set; }

        public string AreaName { get; set; }

        public string Model { get; set; }

        public string InstallAddress { get; set; }

        public decimal? TempUp { get; set; }

        public decimal? TempDown { get; set; }

        public decimal? HumiUp { get; set; }

        public decimal? HumiDown { get; set; }

        public decimal TempOffset { get; set; }

        public decimal HumiOffset { get; set; }

        /// <summary>1 AA55 私有帧 2 Modbus TCP</summary>
        public int Protocol { get; set; }

        public string IpAddress { get; set; }

        public int Port { get; set; }

        public int SlaveId { get; set; }

        /// <summary>数据来源：1 屏主动上报 2 平台轮询</summary>
        public int UplinkMode { get; set; }

        /// <summary>补偿值生效位置：1 设备端（固件已修正） 2 平台端</summary>
        public int IntervalMinutes { get; set; }

        public int AlarmEnabled { get; set; }

        public int Status { get; set; }

        public int OnlineStatus { get; set; }

        public DateTime? LastOnlineTime { get; set; }

        /// <summary>实时温度（MON_RealTime.TempValue），没有数据时为 null</summary>
        public decimal? TempValue { get; set; }

        /// <summary>实时湿度（MON_RealTime.HumiValue），没有数据时为 null</summary>
        public decimal? HumiValue { get; set; }

        /// <summary>最近一次采集时间；列表里跟实时值一起显示，用来判断"值是不是新的"</summary>
        public DateTime? CollectTime { get; set; }

        /// <summary>1 = 档案改过但还没成功下发到屏，列表里打个「待下发」标记</summary>
        public int ParamsDirty { get; set; }

        public string Remark { get; set; }

        /// <summary>限值摘要，列表里一行显示（如 "温度 5~30 / 湿度 30~70"）</summary>
        public string LimitSummary { get; set; }

        /// <summary>数据来源 + 协议 + 地址摘要，列表里一列展示</summary>
        public string UplinkText
        {
            get { return Wsd.Common.Const.WsdConst.UplinkName(UplinkMode); }
        }

        /// <summary>协议 + 地址摘要，列表里一列展示</summary>
        public string EndpointText
        {
            get
            {
                string protocol = Protocol == Wsd.Common.Const.WsdConst.ProtocolAa55
                    ? "AA55"
                    : (Protocol == Wsd.Common.Const.WsdConst.ProtocolModbusRtu ? "RTU" : "TCP");
                string address = string.IsNullOrEmpty(IpAddress) ? "未配置 IP" : IpAddress + ":" + Port;
                return protocol + " · " + address + " · 从站 " + SlaveId;
            }
        }

        public string RangeText
        {
            get
            {
                string t = (TempDown.HasValue || TempUp.HasValue)
                    ? string.Format("{0}~{1}℃", TempDown.HasValue ? TempDown.Value.ToString("0.#") : "-∞", TempUp.HasValue ? TempUp.Value.ToString("0.#") : "+∞")
                    : "温度未设";
                string h = (HumiDown.HasValue || HumiUp.HasValue)
                    ? string.Format("{0}~{1}%RH", HumiDown.HasValue ? HumiDown.Value.ToString("0.#") : "-∞", HumiUp.HasValue ? HumiUp.Value.ToString("0.#") : "+∞")
                    : "湿度未设";
                return t + " / " + h;
            }
        }
    }

    /// <summary>
    /// 设备管理页顶部的统计条。
    ///
    /// 口径统一在这里说明，避免页面和数据库各算一套：
    ///   Total    全部设备（含停用）
    ///   Enabled  启用的设备
    ///   Online   启用且"最近有数据"的设备
    ///   Offline  启用但"最近没数据"的设备（停用的不参与，否则停用设备会把离线数顶得很吓人）
    ///   Pending  档案改过、还没成功下发到屏的设备（含停用）
    ///   Disabled 停用的设备
    /// </summary>
    public class DeviceStatView
    {
        public int Total { get; set; }

        public int Enabled { get; set; }

        public int Online { get; set; }

        public int Offline { get; set; }

        public int Pending { get; set; }

        public int Disabled { get; set; }

        /// <summary>在线率（%），启用设备为 0 时返回 0 而不是除零</summary>
        public int OnlineRate
        {
            get { return Enabled <= 0 ? 0 : (int)Math.Round(Online * 100.0 / Enabled); }
        }
    }

    /// <summary>
    /// 单个指标的实时读数（看板卡片里的一格）。
    /// </summary>
    public class MetricView
    {
        public int MetricType { get; set; }

        public string TypeName { get; set; }

        public string Unit { get; set; }

        public decimal? Value { get; set; }

        public decimal? Up { get; set; }

        public decimal? Down { get; set; }

        public string DisplayValue
        {
            get { return Value.HasValue ? Value.Value.ToString("0.0") : "--"; }
        }

        public string LimitText
        {
            get
            {
                if (!Up.HasValue && !Down.HasValue) return "未设限";
                return string.Format("{0} ~ {1}", Down.HasValue ? Down.Value.ToString("0.#") : "-", Up.HasValue ? Up.Value.ToString("0.#") : "-");
            }
        }
    }

    /// <summary>
    /// 看板上的一个设备卡片。
    /// </summary>
    public class DeviceRealtimeView
    {
        public int DeviceId { get; set; }

        public string DeviceNo { get; set; }

        public string DeviceName { get; set; }

        public string AreaName { get; set; }

        public string InstallAddress { get; set; }

        public int OnlineStatus { get; set; }

        public DateTime? CollectTime { get; set; }


        public int IntervalMinutes { get; set; }

        public List<MetricView> Items { get; set; }

        public DeviceRealtimeView()
        {
            Items = new List<MetricView>();
        }

        /// <summary>最近采集时间显示，空值给 --</summary>
        public string CollectTimeText
        {
            get { return CollectTime.HasValue ? CollectTime.Value.ToString("MM-dd HH:mm:ss") : "--"; }
        }
    }

    /// <summary>
    /// 保存设备的入参（新建/编辑共用）。
    /// </summary>
    public class DeviceEditModel
    {
        public int Id { get; set; }

        /// <summary>
        /// 打开编辑页时这台设备的 UpdateTime（.Ticks 字符串），保存时原样回传。
        ///
        /// 用途：防"拿着旧页面覆盖新数据"。浏览器后退、或标签页挂久了不刷新，
        /// 表单里还是老名称，此时点保存就会把别人（或自己上一次）的修改冲掉——
        /// 现场表现就是"改完的设备名过一会儿又变回示例名称"。
        /// 服务端拿这个值和库里的 UpdateTime 比，不一致就拒绝并提示刷新。
        /// 新建设备时为空，不做校验。
        /// </summary>
        public string RowStamp { get; set; }

        public string DeviceNo { get; set; }

        public string DeviceName { get; set; }

        /// <summary>所属设备型号（MON_DeviceModel.Id），决定能测哪些指标</summary>
        public int? ModelId { get; set; }

        /// <summary>安装日期</summary>
        public DateTime? InstallDate { get; set; }

        /// <summary>
        /// 监测指标行的阈值配置。页面按型号可测指标生成行，
        /// 服务层写进 MON_DeviceMetric，并把温度/湿度回写到设备表旧列。
        /// </summary>
        public List<DeviceMetricEditModel> Metrics { get; set; }

        public int? AreaId { get; set; }

        public string Model { get; set; }

        public string InstallAddress { get; set; }

        public decimal? TempUp { get; set; }

        public decimal? TempDown { get; set; }

        public decimal? HumiUp { get; set; }

        public decimal? HumiDown { get; set; }

        public decimal TempOffset { get; set; }

        public decimal HumiOffset { get; set; }

        /// <summary>1 AA55 私有帧 2 Modbus TCP</summary>
        public int Protocol { get; set; }

        public string IpAddress { get; set; }

        public int Port { get; set; }

        public int SlaveId { get; set; }

        /// <summary>数据来源：1 屏主动上报 2 平台轮询</summary>
        public int UplinkMode { get; set; }

        /// <summary>1 设备端生效 2 平台端补算</summary>
        public int IntervalMinutes { get; set; }

        public int AlarmEnabled { get; set; }

        public int Status { get; set; }

        public string Remark { get; set; }

        public DeviceEditModel()
        {
            IntervalMinutes = 60;
            AlarmEnabled = 1;
            Status = 1;
            // 默认按 DR164 网关模式：Modbus TCP、端口 8000、从站 1
            Protocol = Wsd.Common.Const.WsdConst.ProtocolModbus;
            Port = 8000;
            SlaveId = 1;
            UplinkMode = Wsd.Common.Const.WsdConst.UplinkReport;
        }
    }

    /// <summary>
    /// 批量新增入参：编号前缀 + 起止序号，一次建几十上百台。
    /// </summary>
    public class DeviceBatchModel
    {
        public string Prefix { get; set; }

        public int StartNo { get; set; }

        public int Count { get; set; }

        public string NamePrefix { get; set; }

        public int? AreaId { get; set; }

        public int IntervalMinutes { get; set; }

        public decimal? TempUp { get; set; }

        public decimal? TempDown { get; set; }

        public decimal? HumiUp { get; set; }

        public decimal? HumiDown { get; set; }

        /// <summary>1 AA55 私有帧 2 Modbus TCP</summary>
        public int Protocol { get; set; }

        /// <summary>端口，默认 8000</summary>
        public int Port { get; set; }

        public DeviceBatchModel()
        {
            StartNo = 1;
            Count = 10;
            IntervalMinutes = 60;
            Protocol = Wsd.Common.Const.WsdConst.ProtocolAa55;
            Port = 8000;
            TempUp = 30;
            TempDown = 5;
            HumiUp = 70;
            HumiDown = 30;
        }
    }

    /// <summary>区域（车间/库房）</summary>
    public class AreaView
    {
        public int Id { get; set; }

        public string AreaName { get; set; }

        public int Sort { get; set; }

        public string Remark { get; set; }

        public int DeviceCount { get; set; }
    }
}
