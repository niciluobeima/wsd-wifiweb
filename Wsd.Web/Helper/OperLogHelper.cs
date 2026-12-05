using System;
using Wsd.Common.Helper;
using Wsd.Domain.Entitys.System;
using Wsd.Infrastructure.DBUtility;
using Wsd.Infrastructure.Repositories;

namespace Wsd.Web.Helper
{
    /// <summary>
    /// 页面级操作日志。"谁点了导出、导了多大范围"这类记录不该散落在每个控制器里，
    /// 统一走这里；写失败也不影响主流程（导出本身已经完成）。
    /// </summary>
    public static class OperLogHelper
    {
        public static void Write(int userId, string userName, string module, string action, string detail)
        {
            try
            {
                using (var db = new WsdDbContext())
                {
                    new SysRepository(db).AddOperLog(new SYS_OperLog
                    {
                        UserId = userId,
                        UserName = userName,
                        Module = module,
                        Action = action,
                        Detail = detail,
                        CreateTime = DateTime.Now
                    });
                    db.SaveChanges();
                }
            }
            catch (Exception ex)
            {
                LogHelper.Error("写操作日志失败：" + module + "/" + action, ex);
            }
        }
    }
}
