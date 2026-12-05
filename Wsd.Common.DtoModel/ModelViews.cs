using System.Collections.Generic;

namespace Wsd.Common.DtoModel
{
    /// <summary>型号列表行。</summary>
    public class DeviceModelView
    {
        public int Id { get; set; }

        public string ModelName { get; set; }

        public string ModelCode { get; set; }

        public string Brand { get; set; }

        public int Status { get; set; }

        public string Remark { get; set; }

        /// <summary>可测指标名称，逗号拼接：温度、湿度（页面直接显示）</summary>
        public string MetricNames { get; set; }

        /// <summary>可测指标 Id，编辑时回填勾选状态</summary>
        public List<int> MetricIds { get; set; }

        /// <summary>挂在这个型号下的设备数量，删除前提示用</summary>
        public int DeviceCount { get; set; }

        public DeviceModelView()
        {
            MetricIds = new List<int>();
        }
    }

    /// <summary>型号保存入参。</summary>
    public class DeviceModelEditModel
    {
        public int Id { get; set; }

        public string ModelName { get; set; }

        public string ModelCode { get; set; }

        public string Brand { get; set; }

        public int Status { get; set; }

        public string Remark { get; set; }

        /// <summary>勾选的可测指标</summary>
        public List<int> MetricIds { get; set; }

        public DeviceModelEditModel()
        {
            Status = 1;
            MetricIds = new List<int>();
        }
    }

    /// <summary>指标下拉/表格用的一行。</summary>
    public class MetricOptionView
    {
        public int Id { get; set; }

        public string MetricCode { get; set; }

        public string MetricName { get; set; }

        public string Unit { get; set; }

        public int DecimalDigits { get; set; }

        public decimal? DefaultMin { get; set; }

        public decimal? DefaultMax { get; set; }

        public int Sort { get; set; }
    }

    /// <summary>设备编辑页「监测指标」表格的一行。</summary>
    public class DeviceMetricEditModel
    {
        /// <summary>指标 Id（对应 MON_Metric）</summary>
        public int MetricId { get; set; }

        public bool Enabled { get; set; }

        public decimal? MinValue { get; set; }

        public decimal? MaxValue { get; set; }

        public decimal OffsetValue { get; set; }

        public bool AlarmEnabled { get; set; }
    }
}
