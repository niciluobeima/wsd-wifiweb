using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Wsd.Domain.Entitys.Base;

namespace Wsd.Domain.Entitys.Monitor
{
    /// <summary>
    /// 区域（车间 / 库房 / 楼层）。设备列表按区域筛选，导出也能按区域分组。
    /// </summary>
    [Table("MON_Area")]
    public class MON_Area : AuditedEntityBase
    {
        [Required]
        [StringLength(50)]
        public string AreaName { get; set; }

        public int Sort { get; set; }

        [StringLength(200)]
        public string Remark { get; set; }
    }

    /// <summary>
    /// 温湿度屏（现场一台显示表 = 一条记录）。
    ///
    /// DeviceNo 就是报文里的 BN，也是 Modbus 的从站地址来源，一旦上线不要改。
    /// 上下限与补偿值都以「正常值」存储（25.3 表示 25.3℃），
    /// 下发到 485 时再乘 10 转成 0.1 单位的整数。
    /// </summary>
    [Table("MON_Device")]
    public class MON_Device : AuditedEntityBase
    {
        /// <summary>设备编号 = 报文 BN，唯一</summary>
        [Required]
        [StringLength(50)]
        public string DeviceNo { get; set; }

        [Required]
        [StringLength(100)]
        public string DeviceName { get; set; }

        public int? AreaId { get; set; }

        /// <summary>所属设备型号（MON_DeviceModel.Id），决定这台设备能测哪些指标</summary>
        public int? ModelId { get; set; }

        /// <summary>型号文本，如 WSD-TH200。列表与导出直接显示，避免每行再关联查一次</summary>
        [StringLength(50)]
        public string Model { get; set; }

        /// <summary>安装位置描述</summary>
        [StringLength(100)]
        public string InstallAddress { get; set; }

        /// <summary>安装日期</summary>
        public DateTime? InstallDate { get; set; }

        /// <summary>温度上限（℃）</summary>
        public decimal? TempUp { get; set; }

        /// <summary>温度下限（℃）</summary>
        public decimal? TempDown { get; set; }

        /// <summary>湿度上限（%RH）</summary>
        public decimal? HumiUp { get; set; }

        /// <summary>湿度下限（%RH）</summary>
        public decimal? HumiDown { get; set; }

        /// <summary>温度补偿值（℃，可负）</summary>
        public decimal TempOffset { get; set; }

        /// <summary>湿度补偿值（%RH，可负）</summary>
        public decimal HumiOffset { get; set; }

        /// <summary>
        /// 通信协议：1 = AA55 私有帧（TCP，温湿度+噪音三合一 LED 屏，与中达上位机一致）
        ///           2 = Modbus TCP/RTU 寄存器写（0 温度上限 … 17 噪音补偿，29 写保护）
        /// </summary>
        public int Protocol { get; set; }

        /// <summary>设备 IP（直连下发用）。为空表示只能走网关拉取</summary>
        [StringLength(50)]
        public string IpAddress { get; set; }

        /// <summary>设备 TCP 端口，现场 LED 屏默认 8000</summary>
        public int Port { get; set; }

        /// <summary>Modbus 从站地址（AA55 帧里是设备号），与屏上设置一致</summary>
        public int SlaveId { get; set; }

        /// <summary>
        /// 数据来源：1 = 屏主动上报（屏/DR164 把 JSON POST 到 /BoxData）
        ///           2 = 平台轮询（平台按采集间隔连 DR164 读 Modbus 寄存器）
        /// 两种可以并存：同一台设备既上报、平台也轮询，谁先到算谁（后到的覆盖实时值，历史按间隔节流）
        /// </summary>
        public int UplinkMode { get; set; }

        /// <summary>采集/落库间隔（分钟），1~60，保证数据密度 ≤1H</summary>
        public int IntervalMinutes { get; set; }

        /// <summary>是否参与报警判定 1/0</summary>
        public int AlarmEnabled { get; set; }

        /// <summary>
        /// 档案里的上下限/补偿"改过但还没成功下发到屏"。
        /// 1 = 待下发（回读同步不得反向覆盖档案，否则刚改的值会被屏上的旧值冲回去）
        /// 0 = 已与屏一致
        /// </summary>
        public int ParamsDirty { get; set; }

        /// <summary>1 启用 0 停用（停用后不判定报警，但仍接收数据）</summary>
        public int Status { get; set; }

        /// <summary>最后上报时间</summary>
        public DateTime? LastOnlineTime { get; set; }

        [StringLength(300)]
        public string Remark { get; set; }
    }

    /// <summary>
    /// 实时值。每台设备一行，上报即覆盖，看板只读这张表。
    /// </summary>
    [Table("MON_RealTime")]
    public class MON_RealTime
    {
        [Key]
        public int Id { get; set; }

        public int DeviceId { get; set; }

        /// <summary>设备上报的原始温度</summary>
        public decimal? TempRaw { get; set; }

        /// <summary>设备上报的原始湿度</summary>
        public decimal? HumiRaw { get; set; }

        /// <summary>补偿后的最终温度（参与显示与判定）</summary>
        public decimal? TempValue { get; set; }

        /// <summary>补偿后的最终湿度</summary>
        public decimal? HumiValue { get; set; }

        /// <summary>温度是否超限 1/0</summary>
        public int TempAlarm { get; set; }

        public int HumiAlarm { get; set; }

        public DateTime? CollectTime { get; set; }

        public DateTime UpdateTime { get; set; }
    }

    /// <summary>
    /// 历史数据。永久保存，不自动清理。
    ///
    /// 同一台设备按 IntervalMinutes 节流写入，所以表里两行之间的间隔就是采集间隔；
    /// 采集间隔上限被卡在 60 分钟，天然满足「数据密度 ≤1H」。
    /// </summary>
    [Table("MON_Data")]
    public class MON_Data
    {
        [Key]
        public int Id { get; set; }

        public int DeviceId { get; set; }

        [Required]
        [StringLength(50)]
        public string DeviceNo { get; set; }

        public decimal? TempRaw { get; set; }

        public decimal? HumiRaw { get; set; }

        public decimal? TempValue { get; set; }

        public decimal? HumiValue { get; set; }

        /// <summary>落库时生效的温度补偿值，留档用</summary>
        public decimal TempOffset { get; set; }

        public decimal HumiOffset { get; set; }

        public DateTime CollectTime { get; set; }

        /// <summary>采集日期（冗余列），按天筛选/分组时避免对时间列做函数运算</summary>
        public DateTime DataDate { get; set; }

        /// <summary>该行是否超限 1/0</summary>
        public int IsAlarm { get; set; }

        public DateTime CreateTime { get; set; }
    }

    /// <summary>
    /// 报警记录。
    ///
    /// 一条报警的生命周期：产生（Status=0）→ 数值回到范围内（填 RecoverTime）
    /// → 值班员处理（Status=1，记处理人和措施）。记录不删除，便于追溯。
    /// </summary>
    [Table("MON_Alarm")]
    public class MON_Alarm
    {
        [Key]
        public int Id { get; set; }

        public int DeviceId { get; set; }

        [StringLength(50)]
        public string DeviceNo { get; set; }

        [StringLength(100)]
        public string DeviceName { get; set; }

        /// <summary>1 温度 2 湿度</summary>
        public int MetricType { get; set; }

        /// <summary>1 高于上限 2 低于下限</summary>
        public int AlarmType { get; set; }

        /// <summary>1 警告 2 严重</summary>
        public int Level { get; set; }

        /// <summary>触发时数值</summary>
        public decimal TriggerValue { get; set; }

        /// <summary>当时的限值（上限或下限）</summary>
        public decimal LimitValue { get; set; }

        public DateTime AlarmTime { get; set; }

        /// <summary>报警持续中的最后上报时间</summary>
        public DateTime? LastTime { get; set; }

        /// <summary>持续期间的最极值（上限取最大、下限取最小）</summary>
        public decimal? PeakValue { get; set; }

        public DateTime? RecoverTime { get; set; }

        public decimal? RecoverValue { get; set; }

        /// <summary>0 待处理 1 已处理 2 已忽略</summary>
        public int Status { get; set; }

        public int? HandleUserId { get; set; }

        [StringLength(50)]
        public string HandleUserName { get; set; }

        public DateTime? HandleTime { get; set; }

        [StringLength(500)]
        public string HandleRemark { get; set; }
    }

    /// <summary>
    /// 下发指令队列。
    ///
    /// 后台把「阈值 + 补偿值」打成一条指令挂在这里（Status=0），
    /// 平台直连下发（默认），或由网关轮询取走（备用）；执行完回执（2 成功 / 3 失败）。
    /// 这样平台不需要反向连设备，现场网络只要设备能上报、服务能出去就行。
    /// </summary>
    [Table("MON_Command")]
    public class MON_Command
    {
        [Key]
        public int Id { get; set; }

        public int DeviceId { get; set; }

        [StringLength(50)]
        public string DeviceNo { get; set; }

        /// <summary>1 阈值/补偿 3 采集间隔</summary>
        public int CmdType { get; set; }

        /// <summary>指令内容 JSON</summary>
        [StringLength(1000)]
        public string Payload { get; set; }

        /// <summary>0 待下发 1 已取走 2 成功 3 失败</summary>
        public int Status { get; set; }

        public int RetryCount { get; set; }

        public DateTime CreateTime { get; set; }

        public DateTime? SendTime { get; set; }

        public DateTime? AckTime { get; set; }

        [StringLength(300)]
        public string AckMessage { get; set; }
    }

    /// <summary>
    /// 监测指标字典（温度/湿度…）。
    ///
    /// 单位、小数位、默认上下限、Modbus 寄存器地址都在这里定义一次，型号与设备都引用它。
    /// 现在只有温度和湿度两行，再加指标（压差、噪音）不用改表结构。
    /// </summary>
    [Table("MON_Metric")]
    public class MON_Metric
    {
        [Key]
        public int Id { get; set; }

        /// <summary>编码，与上报报文 DT 对应：temp / humi</summary>
        [Required]
        [StringLength(30)]
        public string MetricCode { get; set; }

        /// <summary>显示名称：温度 / 湿度</summary>
        [Required]
        [StringLength(50)]
        public string MetricName { get; set; }

        /// <summary>单位：℃ / %RH</summary>
        [StringLength(20)]
        public string Unit { get; set; }

        /// <summary>展示小数位</summary>
        public int DecimalDigits { get; set; }

        /// <summary>默认下限（设备未单独设置时用）</summary>
        public decimal? DefaultMin { get; set; }

        /// <summary>默认上限</summary>
        public decimal? DefaultMax { get; set; }

        /// <summary>当前值寄存器（FC03 读，轮询用）</summary>
        public int? RegValueAddr { get; set; }

        /// <summary>上限寄存器（FC06 写）</summary>
        public int? RegUpAddr { get; set; }

        /// <summary>下限寄存器</summary>
        public int? RegDownAddr { get; set; }

        /// <summary>补偿寄存器</summary>
        public int? RegOffsetAddr { get; set; }

        public int Sort { get; set; }

        /// <summary>1 启用 0 停用</summary>
        public int Status { get; set; }

        [StringLength(300)]
        public string Remark { get; set; }
    }

    /// <summary>
    /// 设备型号：型号名称 + 型号编码 + 品牌，以及这个型号能测哪几项指标。
    ///
    /// 建设备时选型号，页面就按型号的可测指标生成表格行；
    /// 换型号时按新型号的可测指标增删行，已填的阈值按指标编码保留。
    /// </summary>
    [Table("MON_DeviceModel")]
    public class MON_DeviceModel
    {
        [Key]
        public int Id { get; set; }

        /// <summary>型号名称：温湿度看板</summary>
        [Required]
        [StringLength(50)]
        public string ModelName { get; set; }

        /// <summary>型号编码：WSD-TH200</summary>
        [StringLength(50)]
        public string ModelCode { get; set; }

        /// <summary>品牌/厂商</summary>
        [StringLength(50)]
        public string Brand { get; set; }

        /// <summary>1 启用 0 停用</summary>
        public int Status { get; set; }

        [StringLength(300)]
        public string Remark { get; set; }

        public DateTime CreateTime { get; set; }

        public DateTime? UpdateTime { get; set; }
    }

    /// <summary>型号 ↔ 可测指标（多对多）。</summary>
    [Table("MON_DeviceModel_Metric")]
    public class MON_DeviceModelMetric
    {
        [Key]
        public int Id { get; set; }

        public int ModelId { get; set; }

        public int MetricId { get; set; }

        public int Sort { get; set; }
    }

    /// <summary>
    /// 某台设备启用了哪些指标，以及它自己的下限/上限/补偿/是否报警。
    ///
    /// 与 MON_Device 上的 TempUp/TempDown/... 的关系：
    ///   这里是主数据，保存设备后会把温度/湿度两项回写到那些旧列，
    ///   这样下发、报警判定、导出都不必改（它们仍读旧列）。
    /// </summary>
    [Table("MON_DeviceMetric")]
    public class MON_DeviceMetric
    {
        [Key]
        public int Id { get; set; }

        public int DeviceId { get; set; }

        public int MetricId { get; set; }

        /// <summary>1 启用采集 0 不启用</summary>
        public int Enabled { get; set; }

        /// <summary>本设备下限，NULL 用字典默认值</summary>
        public decimal? MinValue { get; set; }

        /// <summary>本设备上限</summary>
        public decimal? MaxValue { get; set; }

        /// <summary>补偿值：显示值 = 采集值 + 补偿</summary>
        public decimal OffsetValue { get; set; }

        /// <summary>1 参与报警 0 只采集不报警</summary>
        public int AlarmEnabled { get; set; }

        public int Sort { get; set; }
    }
}
