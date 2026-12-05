using System;
using System.Collections.Generic;

namespace Wsd.Common.DtoModel
{
    /// <summary>
    /// 历史数据查询条件。
    /// </summary>
    public class HistoryQuery
    {
        /// <summary>机台（可多选）。为空表示全部</summary>
        public List<int> DeviceIds { get; set; }

        public DateTime? DateFrom { get; set; }

        public DateTime? DateTo { get; set; }

        /// <summary>粒度：raw 原始 / hour 按小时 / day 按天</summary>
        public string Granularity { get; set; }

        public int PageIndex { get; set; }

        public int PageSize { get; set; }

        public HistoryQuery()
        {
            DeviceIds = new List<int>();
            Granularity = "hour";
            PageIndex = 1;
            PageSize = 50;
        }
    }

    /// <summary>
    /// 历史数据行（明细与聚合共用）。聚合时 Min/Max/Avg 有值。
    /// </summary>
    public class HistoryRow
    {
        public int Id { get; set; }

        public int DeviceId { get; set; }

        public string DeviceNo { get; set; }

        public string DeviceName { get; set; }

        public string AreaName { get; set; }

        public DateTime CollectTime { get; set; }

        public decimal? TempRaw { get; set; }

        public decimal? HumiRaw { get; set; }

        public decimal? TempValue { get; set; }

        public decimal? HumiValue { get; set; }

        public decimal TempOffset { get; set; }

        public decimal HumiOffset { get; set; }

        /// <summary>该行是否有超限（1 有 0 无）</summary>
        public int IsAlarm { get; set; }

        // ---- 聚合列（raw 粒度下不使用） ----
        public int SampleCount { get; set; }

        public decimal? TempMin { get; set; }

        public decimal? TempMax { get; set; }

        public decimal? HumiMin { get; set; }

        public decimal? HumiMax { get; set; }

        public string TimeText
        {
            get { return CollectTime.ToString("yyyy-MM-dd HH:mm"); }
        }

        public string AlarmText
        {
            get { return IsAlarm == 1 ? "超限" : ""; }
        }
    }

    /// <summary>
    /// 实时数据页的一行（全设备列表）。
    /// </summary>
    public class RealtimeRow
    {
        public int DeviceId { get; set; }

        public string DeviceNo { get; set; }

        public string DeviceName { get; set; }

        public string AreaName { get; set; }

        public decimal? TempValue { get; set; }

        public decimal? HumiValue { get; set; }

        public decimal? TempUp { get; set; }

        public decimal? TempDown { get; set; }

        public decimal? HumiUp { get; set; }

        public decimal? HumiDown { get; set; }




        public int OnlineStatus { get; set; }

        public DateTime? CollectTime { get; set; }

        public string CollectTimeText
        {
            get { return CollectTime.HasValue ? CollectTime.Value.ToString("yyyy-MM-dd HH:mm:ss") : "--"; }
        }
    }

    /// <summary>
    /// 导出用的扁平行（Excel 一列一字段）。
    /// </summary>
    public class ExportRow
    {
        public string DeviceNo { get; set; }

        public string DeviceName { get; set; }

        public string AreaName { get; set; }

        public DateTime CollectTime { get; set; }

        public decimal? TempValue { get; set; }

        public decimal? HumiValue { get; set; }

        public decimal TempOffset { get; set; }

        public decimal HumiOffset { get; set; }

        public string AlarmText { get; set; }
    }

    /// <summary>
    /// 首页统计。
    /// </summary>
    public class OverviewStatView
    {
        public int DeviceTotal { get; set; }

        public int DeviceOnline { get; set; }

        public int DeviceOffline { get; set; }

        /// <summary>今天已入库的采集条数</summary>
        public int DataToday { get; set; }

        /// <summary>历史数据总条数</summary>
        public long DataTotal { get; set; }

        public decimal OnlineRate
        {
            get
            {
                if (DeviceTotal <= 0) return 0;
                return Math.Round(DeviceOnline * 100m / DeviceTotal, 1);
            }
        }

    }
}
