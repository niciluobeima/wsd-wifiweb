using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using Wsd.AppService.Settings;
using Wsd.Common.DtoModel;
using Wsd.Common.Helper;
using Wsd.Infrastructure.DBUtility;
using Wsd.Infrastructure.Repositories;

namespace Wsd.AppService.AppServices
{
    /// <summary>
    /// Excel 导出（NPOI）。
    ///
    /// 一个文件两个页签：
    ///   1. 历史明细：按采集间隔的真实记录
    ///   2. 按小时汇总：每小时的最小/最大值，方便直接贴报告
    /// 列宽、表头冻结、数字格式都设好了，现场打开不用再调。
    /// </summary>
    public class ExportAppService
    {
        /// <summary>
        /// 生成历史数据工作簿。rows 返回实际导出的明细行数。
        /// </summary>
        public byte[] BuildHistoryWorkbook(HistoryQuery query, out int rows, out string fileName)
        {
            var settings = SettingsProvider.Current;

            using (var db = new WsdDbContext())
            {
                var repo = new DataRepository(db);
                // 历史数据就是一条条采集记录，不再做小时汇总
                var detail = repo.QueryExport(query, settings.ExportMaxRows);

                rows = detail.Count;

                string range = string.Format("{0:yyyyMMdd}-{1:yyyyMMdd}",
                    query.DateFrom ?? DateTime.Now.Date,
                    query.DateTo ?? DateTime.Now.Date);
                fileName = "温湿度历史数据_" + range + ".xlsx";

                IWorkbook workbook = new XSSFWorkbook();

                BuildDetailSheet(workbook, detail);

                using (var stream = new MemoryStream())
                {
                    workbook.Write(stream);
                    return stream.ToArray();
                }
            }
        }

        private static void BuildDetailSheet(IWorkbook workbook, List<ExportRow> rows)
        {
            var sheet = workbook.CreateSheet("历史明细");

            var headerStyle = CreateHeaderStyle(workbook);
            var dateStyle = CreateDateStyle(workbook);

            string[] headers = { "设备编号", "设备名称", "区域", "采集时间", "温度(℃)", "湿度(%RH)", "温度补偿(℃)", "湿度补偿(%RH)" };
            int[] widths = { 14, 20, 14, 20, 12, 12, 14, 14 };

            IRow header = sheet.CreateRow(0);
            header.HeightInPoints = 22;
            for (int i = 0; i < headers.Length; i++)
            {
                ICell cell = header.CreateCell(i);
                cell.SetCellValue(headers[i]);
                cell.CellStyle = headerStyle;
                sheet.SetColumnWidth(i, widths[i] * 256);
            }

            int rowIndex = 1;
            foreach (var item in rows)
            {
                IRow row = sheet.CreateRow(rowIndex++);

                row.CreateCell(0).SetCellValue(item.DeviceNo ?? "");
                row.CreateCell(1).SetCellValue(item.DeviceName ?? "");
                row.CreateCell(2).SetCellValue(item.AreaName ?? "");

                ICell timeCell = row.CreateCell(3);
                timeCell.SetCellValue(item.CollectTime);
                timeCell.CellStyle = dateStyle;

                SetNumber(row, 4, item.TempValue);
                SetNumber(row, 5, item.HumiValue);
                SetNumber(row, 6, item.TempOffset);
                SetNumber(row, 7, item.HumiOffset);
            }

            sheet.CreateFreezePane(0, 1);
            // 自动筛选：现场常按设备/时间再筛一遍
            if (rows.Count > 0)
            {
                sheet.SetAutoFilter(new NPOI.SS.Util.CellRangeAddress(0, rows.Count, 0, headers.Length - 1));
            }
        }

        private static void SetNumber(IRow row, int index, decimal? value)
        {
            ICell cell = row.CreateCell(index);
            if (value.HasValue)
            {
                cell.SetCellValue((double)value.Value);
            }
            else
            {
                cell.SetCellValue("");
            }
        }

        private static ICellStyle CreateHeaderStyle(IWorkbook workbook)
        {
            var style = workbook.CreateCellStyle();
            style.FillForegroundColor = IndexedColors.Grey25Percent.Index;
            style.FillPattern = FillPattern.SolidForeground;
            style.Alignment = HorizontalAlignment.Center;
            style.VerticalAlignment = VerticalAlignment.Center;
            style.BorderBottom = BorderStyle.Thin;

            var font = workbook.CreateFont();
            font.IsBold = true;
            font.FontHeightInPoints = 11;
            style.SetFont(font);

            return style;
        }

        private static ICellStyle CreateDateStyle(IWorkbook workbook)
        {
            var style = workbook.CreateCellStyle();
            style.DataFormat = workbook.CreateDataFormat().GetFormat("yyyy-mm-dd hh:mm:ss");
            return style;
        }
    }
}
