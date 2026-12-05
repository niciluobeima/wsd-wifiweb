using System;
using System.Collections.Generic;
using System.Linq;
using Wsd.Common.DtoModel;
using Wsd.Common.Result;
using Wsd.Domain.Entitys.Monitor;
using Wsd.Domain.Entitys.System;
using Wsd.Infrastructure.DBUtility;
using Wsd.Infrastructure.Repositories;

namespace Wsd.AppService.AppServices
{
    /// <summary>
    /// 设备型号与指标字典。
    ///
    /// 型号决定"这台设备能测哪些指标"：建型号时勾选指标，建设备时选型号就按勾选集生成表格行。
    /// 指标字典（温度/湿度）带单位、小数位、默认上下限和 Modbus 寄存器地址，
    /// 以后加指标不用改表结构，也不用改下发代码（温湿度两条仍走固定的 0~5 号寄存器）。
    /// </summary>
    public class ModelAppService
    {
        /// <summary>型号列表（含可测指标与挂载设备数）。</summary>
        public List<DeviceModelView> List()
        {
            using (var db = new WsdDbContext())
            {
                var models = db.MON_DeviceModel.OrderBy(m => m.Id).ToList();
                var links = db.MON_DeviceModel_Metric.ToList();
                var metrics = db.MON_Metric.OrderBy(m => m.Sort).ToList();

                var metricDict = metrics.ToDictionary(m => m.Id, m => m);

                var deviceCounts = db.MON_Device
                                     .Where(d => d.ModelId != null)
                                     .GroupBy(d => d.ModelId.Value)
                                     .Select(g => new { ModelId = g.Key, Count = g.Count() })
                                     .ToList()
                                     .ToDictionary(x => x.ModelId, x => x.Count);

                var result = new List<DeviceModelView>();

                foreach (var model in models)
                {
                    var ids = links.Where(l => l.ModelId == model.Id)
                                   .OrderBy(l => l.Sort)
                                   .Select(l => l.MetricId)
                                   .ToList();

                    var view = new DeviceModelView
                    {
                        Id = model.Id,
                        ModelName = model.ModelName,
                        ModelCode = model.ModelCode,
                        Brand = model.Brand,
                        Status = model.Status,
                        Remark = model.Remark,
                        MetricIds = ids,
                        MetricNames = string.Join("、", ids
                            .Where(id => metricDict.ContainsKey(id))
                            .Select(id => metricDict[id].MetricName).ToArray())
                    };

                    int count;
                    view.DeviceCount = deviceCounts.TryGetValue(model.Id, out count) ? count : 0;

                    result.Add(view);
                }

                return result;
            }
        }

        /// <summary>启用的型号，供设备编辑页下拉。</summary>
        public List<DeviceModelView> GetOptions()
        {
            return List().Where(m => m.Status == 1).ToList();
        }

        /// <summary>启用的指标字典，按 Sort 排序。</summary>
        public List<MetricOptionView> GetMetrics()
        {
            using (var db = new WsdDbContext())
            {
                return db.MON_Metric
                         .Where(m => m.Status == 1)
                         .OrderBy(m => m.Sort)
                         .Select(m => new MetricOptionView
                         {
                             Id = m.Id,
                             MetricCode = m.MetricCode,
                             MetricName = m.MetricName,
                             Unit = m.Unit,
                             DecimalDigits = m.DecimalDigits,
                             DefaultMin = m.DefaultMin,
                             DefaultMax = m.DefaultMax,
                             Sort = m.Sort
                         })
                         .ToList();
            }
        }

        /// <summary>某型号可测的指标 Id 列表。</summary>
        public List<int> GetModelMetricIds(int modelId)
        {
            if (modelId <= 0) return new List<int>();

            using (var db = new WsdDbContext())
            {
                return db.MON_DeviceModel_Metric
                         .Where(l => l.ModelId == modelId)
                         .OrderBy(l => l.Sort)
                         .Select(l => l.MetricId)
                         .ToList();
            }
        }

        /// <summary>新增/编辑型号。</summary>
        public OpResult Save(DeviceModelEditModel model, int userId, string userName)
        {
            if (model == null) return OpResult.Fail("提交的数据为空，请刷新页面重试");
            if (string.IsNullOrWhiteSpace(model.ModelName)) return OpResult.Fail("型号名称不能为空");
            if (model.MetricIds == null || model.MetricIds.Count == 0)
            {
                return OpResult.Fail("至少要勾选一项可测指标，否则建设备时没有指标可选");
            }

            using (var db = new WsdDbContext())
            {
                // 型号编码唯一：现场靠它和设备上的丝印对号
                string code = (model.ModelCode ?? string.Empty).Trim();
                if (code.Length > 0)
                {
                    bool duplicate = db.MON_DeviceModel.Any(m => m.ModelCode == code && m.Id != model.Id);
                    if (duplicate) return OpResult.Fail("型号编码「" + code + "」已存在");
                }

                MON_DeviceModel entity;

                if (model.Id > 0)
                {
                    entity = db.MON_DeviceModel.FirstOrDefault(m => m.Id == model.Id);
                    if (entity == null) return OpResult.Fail("型号不存在或已被删除");
                }
                else
                {
                    entity = new MON_DeviceModel { CreateTime = DateTime.Now };
                    db.MON_DeviceModel.Add(entity);
                }

                entity.ModelName = model.ModelName.Trim();
                entity.ModelCode = code.Length == 0 ? null : code;
                entity.Brand = (model.Brand ?? string.Empty).Trim();
                entity.Status = model.Status == 1 ? 1 : 0;
                entity.Remark = model.Remark;
                entity.UpdateTime = DateTime.Now;

                db.SaveChanges();

                // 重建 型号-指标 关联
                var oldLinks = db.MON_DeviceModel_Metric.Where(l => l.ModelId == entity.Id).ToList();
                foreach (var link in oldLinks) db.MON_DeviceModel_Metric.Remove(link);
                db.SaveChanges();

                int sort = 1;
                foreach (var metricId in model.MetricIds.Distinct())
                {
                    db.MON_DeviceModel_Metric.Add(new MON_DeviceModelMetric
                    {
                        ModelId = entity.Id,
                        MetricId = metricId,
                        Sort = sort++
                    });
                }
                db.SaveChanges();

                // 设备档案上的型号文本同步（列表与导出直接显示，不用每次关联）
                var devices = db.MON_Device.Where(d => d.ModelId == entity.Id).ToList();
                foreach (var device in devices) device.Model = entity.ModelCode;

                WriteLog(db, userId, userName, model.Id > 0 ? "编辑设备型号" : "新增设备型号",
                    string.Format("{0}（{1}），可测指标 {2} 项",
                        model.ModelName.Trim(), code, model.MetricIds.Count));

                return OpResult.Ok(model.Id > 0 ? "型号已保存" : "型号已新增");
            }
        }

        /// <summary>删除型号。还有设备在用就拒绝，避免设备失去指标定义。</summary>
        public OpResult Delete(int id, int userId, string userName)
        {
            using (var db = new WsdDbContext())
            {
                var entity = db.MON_DeviceModel.FirstOrDefault(m => m.Id == id);
                if (entity == null) return OpResult.Fail("型号不存在或已被删除");

                int used = db.MON_Device.Count(d => d.ModelId == id);
                if (used > 0) return OpResult.Fail(string.Format("还有 {0} 台设备在用这个型号，先改掉设备型号再删", used));

                var links = db.MON_DeviceModel_Metric.Where(l => l.ModelId == id).ToList();
                foreach (var link in links) db.MON_DeviceModel_Metric.Remove(link);

                db.MON_DeviceModel.Remove(entity);
                db.SaveChanges();

                WriteLog(db, userId, userName, "删除设备型号", entity.ModelName);
                return OpResult.Ok("型号已删除");
            }
        }

        private static void WriteLog(WsdDbContext db, int userId, string userName, string action, string detail)
        {
            new SysRepository(db).AddOperLog(new SYS_OperLog
            {
                UserId = userId,
                UserName = userName,
                Module = "设备型号",
                Action = action,
                Detail = detail,
                CreateTime = DateTime.Now
            });
        }
    }
}
