using System;
using System.Linq;
using System.Web.Mvc;
using Wsd.AppService.AppServices;
using Wsd.Common.DtoModel;
using Wsd.Web.Helper;

namespace Wsd.Web.Controllers
{
    /// <summary>
    /// 设备型号管理。
    ///
    /// 型号 = "这台设备能测哪些指标"的定义处：勾了温度、湿度，建设备时选这个型号就出两行表格。
    /// 指标本身（单位、小数位、默认上下限、寄存器地址）在 MON_Metric 字典里，这里不重复定义。
    /// </summary>
    public class DeviceModelController : BaseController
    {
        private readonly ModelAppService _service = new ModelAppService();

        public ActionResult Index()
        {
            ViewBag.Models = _service.List();
            ViewBag.Metrics = _service.GetMetrics();
            ViewBag.Title = "设备型号";
            return View();
        }

        [HttpPost]
        public ActionResult Save(DeviceModelEditModel model)
        {
            if (!CanWrite) return JsonFail("当前账号没有编辑权限");

            model = RequestModelHelper.ReadIfNull(Request, model);

            // 勾选框是 MetricIds=1&MetricIds=2 这种重复键，MVC 能绑成 List<int>；
            // 但也可能一个都没勾（键名完全不出现），这时按空列表处理，由服务层给出提示。
            if (model == null) model = new DeviceModelEditModel();

            if (model.MetricIds == null) model.MetricIds = new System.Collections.Generic.List<int>();

            var result = _service.Save(model, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        [HttpPost]
        public ActionResult Delete(int id)
        {
            if (!CanWrite) return JsonFail("当前账号没有删除权限");

            var result = _service.Delete(id, CurrentUserId, CurrentUserName);
            return JsonResult(result);
        }

        /// <summary>型号可测指标（设备编辑页切换型号时拉一次）。</summary>
        [HttpGet]
        public ActionResult Metrics(int modelId)
        {
            var metrics = _service.GetMetrics();
            var allowed = _service.GetModelMetricIds(modelId);

            var rows = metrics.Where(m => allowed.Contains(m.Id))
                              .OrderBy(m => m.Sort)
                              .Select(m => new
                              {
                                  id = m.Id,
                                  code = m.MetricCode,
                                  name = m.MetricName,
                                  unit = m.Unit,
                                  min = m.DefaultMin,
                                  max = m.DefaultMax
                              })
                              .ToList();

            return JsonOk(rows);
        }
    }
}
