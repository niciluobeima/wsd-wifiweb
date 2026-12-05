using System;
using System.Linq;
using System.Web.Mvc;
using Wsd.AppService.AppServices;
using Wsd.AppService.Settings;
using Wsd.Common.Const;
using Wsd.Common.DtoModel;
using Wsd.Common.Helper;
using Wsd.Domain.Entitys.Monitor;
using Wsd.Web.Helper;

namespace Wsd.Web.Controllers
{
    /// <summary>
    /// 设备管理：增删改查、批量新增、区域维护。
    /// 保存设备时如果上下限或补偿值有变化，服务层会自动生成下发指令。
    /// </summary>
    public class DeviceController : BaseController
    {
        private readonly DeviceAppService _service = new DeviceAppService();

        public ActionResult Index(DeviceQuery query)
        {
            if (query == null) query = new DeviceQuery();
            if (query.PageSize <= 0) query.PageSize = 20;

            var settings = SettingsProvider.Current;

            ViewBag.Query = query;
            ViewBag.Areas = _service.GetAreas();
            ViewBag.Data = _service.Query(query, settings.OfflineMinutes);
            ViewBag.Stat = _service.QueryStats(settings.OfflineMinutes);
            ViewBag.IntervalOptions = WsdConst.IntervalOptions();
            ViewBag.OfflineMinutes = settings.OfflineMinutes;
            ViewBag.Title = "设备管理";
            return View();
        }

        public ActionResult Create()
        {
            if (!CanWrite) return RedirectToAction("Index");

            var settings = SettingsProvider.Current;
            var modelService = new ModelAppService();
            var models = modelService.GetOptions();

            int defaultModelId = models.Count > 0 ? models[0].Id : 0;

            var model = new DeviceEditModel
            {
                IntervalMinutes = settings.DefaultIntervalMinutes,
                ModelId = defaultModelId > 0 ? (int?)defaultModelId : null,
                Metrics = _service.GetDeviceMetrics(0, defaultModelId)
            };

            ViewBag.Models = models;
            ViewBag.MetricDict = modelService.GetMetrics();
            ViewBag.Areas = _service.GetAreas();
            ViewBag.IntervalOptions = WsdConst.IntervalOptions();
            ViewBag.IsNew = true;
            return View("Edit", model);
        }

        public ActionResult Edit(int id)
        {
            if (!CanWrite) return RedirectToAction("Index");

            var entity = _service.Get(id);
            if (entity == null) return RedirectToAction("Index");

            var modelService = new ModelAppService();
            int modelId = entity.ModelId.HasValue ? entity.ModelId.Value : 0;

            var model = new DeviceEditModel
            {
                Id = entity.Id,
                // 打开页面这一刻的版本戳：保存时带回服务端比对，防止拿旧页面覆盖新数据
                RowStamp = entity.UpdateTime.HasValue ? entity.UpdateTime.Value.Ticks.ToString() : null,
                DeviceNo = entity.DeviceNo,
                DeviceName = entity.DeviceName,
                AreaId = entity.AreaId,
                ModelId = entity.ModelId,
                InstallDate = entity.InstallDate,
                Model = entity.Model,
                InstallAddress = entity.InstallAddress,
                TempUp = entity.TempUp,
                TempDown = entity.TempDown,
                HumiUp = entity.HumiUp,
                HumiDown = entity.HumiDown,
                TempOffset = entity.TempOffset,
                HumiOffset = entity.HumiOffset,
                Protocol = entity.Protocol,
                IpAddress = entity.IpAddress,
                Port = entity.Port,
                SlaveId = entity.SlaveId,
                UplinkMode = entity.UplinkMode,
                IntervalMinutes = entity.IntervalMinutes,
                AlarmEnabled = entity.AlarmEnabled,
                Status = entity.Status,
                Remark = entity.Remark,
                Metrics = _service.GetDeviceMetrics(id, modelId)
            };

            ViewBag.Models = modelService.GetOptions();
            ViewBag.MetricDict = modelService.GetMetrics();
            ViewBag.Areas = _service.GetAreas();
            ViewBag.IntervalOptions = WsdConst.IntervalOptions();
            ViewBag.IsNew = false;
            ViewBag.Device = entity;                       // 页头要显示在线/停用/待下发
            ViewBag.Realtime = _service.GetRealtime(id);   // 顶部"当前读数"
            ViewBag.MeasuredInterval = _service.GetMeasuredIntervalMinutes(id);
            ViewBag.OfflineMinutes = SettingsProvider.Current.OfflineMinutes;

            return View(model);
        }

        [HttpPost]
        public ActionResult Save(DeviceEditModel model)
        {
            if (!CanWrite) return JsonFail("当前账号没有编辑权限");

            // 页面提交的是表单编码，工具联调可能发 JSON —— 这里两种情况都接住
            model = RequestModelHelper.ReadIfNull(Request, model);

            // 还是空说明既不是表单也不是合法 JSON，写清原因，别再抛空引用
            if (model == null)
            {
                LogHelper.Warn(string.Format("设备保存收到空模型：ContentType={0}，字段数={1}，字段名={2}，来源={3}",
                    Request.ContentType,
                    Request.Form == null ? 0 : Request.Form.Count,
                    RequestModelHelper.DescribeForm(Request),
                    ClientIp));
                return JsonFail("提交的数据为空或格式不对，请刷新页面重试");
            }

            var result = _service.Save(model, CurrentUserId, CurrentUserName);
            if (!result.Success) return JsonFail(result.Message);

            // 把保存后的新版本戳带回去：同一个页面接着点「下发到屏」时，
            // 它内部还会先调一次 Save，没有新戳就会被自己上一次保存判成"过期表单"
            var payload = new { redirect = "/Device/Index", rowStamp = _service.GetRowStamp(model.Id) };
            return JsonOk(payload, result.Message);
        }

        [HttpPost]
        public ActionResult Delete(int id)
        {
            if (!CanWrite) return JsonFail("当前账号没有删除权限");

            var result = _service.Delete(id, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        public ActionResult Batch()
        {
            if (!CanWrite) return RedirectToAction("Index");

            ViewBag.Areas = _service.GetAreas();
            ViewBag.IntervalOptions = WsdConst.IntervalOptions();
            ViewBag.Title = "批量新增设备";
            return View(new DeviceBatchModel { IntervalMinutes = SettingsProvider.Current.DefaultIntervalMinutes });
        }

        [HttpPost]
        public ActionResult BatchSave(DeviceBatchModel model)
        {
            if (!CanWrite) return JsonFail("当前账号没有编辑权限");
            model = RequestModelHelper.ReadIfNull(Request, model);
            if (model == null) return JsonFail("提交的数据为空或格式不对，请刷新页面重试");

            var result = _service.BatchCreate(model, CurrentUserId, CurrentUserName);
            return JsonResult(result, new { redirect = "/Device/Index" });
        }

        #region 区域

        public ActionResult Areas()
        {
            ViewBag.Areas = _service.GetAreas();
            ViewBag.Title = "区域管理";
            return View();
        }

        [HttpPost]
        public ActionResult SaveArea(AreaView model)
        {
            if (!CanWrite) return JsonFail("当前账号没有编辑权限");
            model = RequestModelHelper.ReadIfNull(Request, model);
            if (model == null) return JsonFail("提交的数据为空或格式不对，请刷新页面重试");

            var result = _service.SaveArea(model, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        [HttpPost]
        public ActionResult DeleteArea(int id)
        {
            if (!CanWrite) return JsonFail("当前账号没有删除权限");

            var result = _service.DeleteArea(id, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        #endregion

        /// <summary>
        /// 把当前档案里的上下限/补偿下发到屏（和"保存"分开的独立动作）。
        /// POST /Device/PushToDevice   id=1
        /// </summary>
        [HttpPost]
        public ActionResult PushToDevice(int id)
        {
            if (!CanWrite) return JsonFail("当前账号没有操作权限");

            var result = _service.PushToDevice(id, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        /// <summary>
        /// 批量下发到屏：只入队，由后台补发定时器逐台推送。
        /// POST /Device/BatchPush   ids=1&amp;ids=2
        /// </summary>
        [HttpPost]
        public ActionResult BatchPush(int[] ids)
        {
            if (!CanWrite) return JsonFail("当前账号没有操作权限");

            var result = _service.BatchPush(ids, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        /// <summary>批量启用 / 停用。POST /Device/BatchSetStatus   ids=1&amp;ids=2&amp;status=1</summary>
        [HttpPost]
        public ActionResult BatchSetStatus(int[] ids, int status)
        {
            if (!CanWrite) return JsonFail("当前账号没有操作权限");

            var result = _service.BatchSetStatus(ids, status, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        /// <summary>立刻读一次（联调轮询链路用，返回本次读到的温度/湿度）。</summary>
        [HttpPost]
        public ActionResult PollOnce(int id)
        {
            if (!CanWrite) return JsonFail("当前账号没有操作权限");

            var result = _service.PollOnce(id);

            // 把读到的值一起回给页面：读一次会更新实时表，页面拿这两个数就地刷新，
            // 不然会出现"页面显示 60.2、读一次说 60.0"这种自相矛盾的画面
            var data = new
            {
                temp = result.Temp,
                humi = result.Humi,
                collectTime = result.CollectTime.HasValue
                    ? result.CollectTime.Value.ToString("yyyy-MM-dd HH:mm:ss")
                    : null
            };

            if (!result.Success) return JsonFail(result.Message);

            return JsonOk(data, result.Message);
        }

        /// <summary>测试设备 TCP 端口是否可达（设备表单上的"测试连接"）。</summary>
        [HttpPost]
        public ActionResult TestConnection(string ip, int port)
        {
            if (!CanWrite) return JsonFail("当前账号没有操作权限");

            var result = _service.TestConnection(ip, port <= 0 ? 8000 : port);
            return JsonResult(result);
        }

        /// <summary>下拉选项（区域），给前端动态填充用。</summary>
        [HttpGet]
        public ActionResult AreaOptions()
        {
            var areas = _service.GetAreas().Select(a => new { id = a.Id, name = a.AreaName }).ToList();
            return JsonOk(areas);
        }
    }
}
