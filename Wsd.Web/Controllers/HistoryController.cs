using System;
using System.Web.Mvc;
using Wsd.AppService.AppServices;
using Wsd.AppService.Settings;
using Wsd.Common.DtoModel;
using Wsd.Web.Helper;

namespace Wsd.Web.Controllers
{
    /// <summary>
    /// 历史数据：按设备 + 时间区间查询明细，导出 Excel。
    ///
    /// 逻辑照 PzProject 的设备监测日志：设备按采集间隔产生多少条记录，这里就列多少条，
    /// 不做样本数 / 最低 / 最高这类聚合。默认查最近 12 小时。
    /// </summary>
    public class HistoryController : BaseController
    {
        private readonly MonitorAppService _monitor = new MonitorAppService();
        private readonly DeviceAppService _deviceService = new DeviceAppService();

        public ActionResult Index(HistoryQuery query)
        {
            if (query == null) query = new HistoryQuery();

            // 默认看最近 12 小时：既不会一进来就拉几十万行，也符合"查刚才出了什么事"的实际用法
            if (!query.DateFrom.HasValue && !query.DateTo.HasValue)
            {
                query.DateTo = DateTime.Now;
                query.DateFrom = query.DateTo.Value.AddHours(-12);
            }
            // 历史数据只出明细：一行就是一次采集记录（按采集间隔入的库），不做小时/天聚合
            query.Granularity = "raw";
            // HistoryQuery 构造里默认 50，这里统一按 100 一页展示采集记录
            query.PageSize = 100;

            var scale = _monitor.GetHistoryScale();

            ViewBag.Query = query;
            ViewBag.Devices = _deviceService.GetDeviceOptions();
            ViewBag.Data = _monitor.QueryHistory(query);
            ViewBag.TotalRows = scale.Item1;
            ViewBag.EarliestTime = scale.Item2;
            ViewBag.Title = "历史数据";
            return View();
        }

        /// <summary>导出 Excel。参数与查询页一致，直接拼在当前 GET 链接上。</summary>
        public ActionResult Export(HistoryQuery query)
        {
            if (query == null) query = new HistoryQuery();
            if (!query.DateFrom.HasValue || !query.DateTo.HasValue)
            {
                return Content("请先选择时间范围再导出。");
            }
            if ((query.DateTo.Value - query.DateFrom.Value).TotalDays > 366)
            {
                return Content("单次导出时间跨度不能超过 366 天，请分段导出。");
            }

            int rows;
            string fileName;
            var bytes = new ExportAppService().BuildHistoryWorkbook(query, out rows, out fileName);

            if (rows == 0)
            {
                return Content("该条件下没有数据，换个机台或日期范围再试。");
            }

            OperLogHelper.Write(CurrentUserId, CurrentUserName, "历史数据", "导出 Excel",
                string.Format("{0} ~ {1}，机台 {2} 个，{3} 行",
                    query.DateFrom.Value.ToString("yyyy-MM-dd"), query.DateTo.Value.ToString("yyyy-MM-dd"),
                    query.DeviceIds == null ? 0 : query.DeviceIds.Count, rows));

            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }
    }
}
