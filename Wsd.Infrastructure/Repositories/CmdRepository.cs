using System;
using System.Collections.Generic;
using System.Linq;
using Wsd.Common.DtoModel;
using Wsd.Common.Result;
using Wsd.Domain.Entitys.Monitor;
using Wsd.Infrastructure.DBUtility;

namespace Wsd.Infrastructure.Repositories
{
    /// <summary>
    /// 下发指令仓储。
    ///
    /// 下发统一走队列：后台写指令 → 平台直连设备写参数（默认），
    /// 或由网关轮询取走（设备在 485 后面时的备用通道）→ 回执。
    /// 好处是平台只需要一个出站 HTTP 接口，防火墙不用为设备侧开任何入站规则。
    /// </summary>
    public class CmdRepository
    {
        private readonly WsdDbContext _db;

        public CmdRepository(WsdDbContext db)
        {
            _db = db;
        }

        public void Add(MON_Command cmd)
        {
            _db.MON_Command.Add(cmd);
        }

        /// <summary>
        /// 待下发指令里，同类型只保留最新一条（避免改三次阈值下发三次）。
        /// 新指令入队前先把旧的未取走指令置为失败/过期，页面上一目了然。
        /// </summary>
        public void SupersedeOld(int deviceId, int cmdType)
        {
            var olds = _db.MON_Command
                          .Where(c => c.DeviceId == deviceId && c.CmdType == cmdType && c.Status == 0)
                          .ToList();

            foreach (var item in olds)
            {
                item.Status = 3;
                item.AckTime = DateTime.Now;
                item.AckMessage = "已被新指令覆盖";
            }
        }

        public MON_Command GetById(int id)
        {
            return _db.MON_Command.FirstOrDefault(c => c.Id == id);
        }

        public void SaveChanges()
        {
            _db.SaveChanges();
        }

        public int CountPending()
        {
            return _db.MON_Command.Count(c => c.Status == 0);
        }

        public PagedResult<CommandListView> Query(int? deviceId, int pageIndex, int pageSize)
        {
            var query = from c in _db.MON_Command
                        join d in _db.MON_Device on c.DeviceId equals d.Id into dd
                        from d in dd.DefaultIfEmpty()
                        select new CommandListView
                        {
                            Id = c.Id,
                            DeviceId = c.DeviceId,
                            DeviceNo = c.DeviceNo,
                            DeviceName = d == null ? "" : d.DeviceName,
                            CmdType = c.CmdType,
                            Payload = c.Payload,
                            Status = c.Status,
                            RetryCount = c.RetryCount,
                            CreateTime = c.CreateTime,
                            SendTime = c.SendTime,
                            AckTime = c.AckTime,
                            AckMessage = c.AckMessage
                        };

            if (deviceId.HasValue && deviceId.Value > 0)
            {
                query = query.Where(c => c.DeviceId == deviceId.Value);
            }

            var result = new PagedResult<CommandListView> { PageIndex = pageIndex, PageSize = pageSize };
            result.Total = query.Count();
            result.Items = query.OrderByDescending(c => c.Id)
                                .Skip((pageIndex - 1) * pageSize)
                                .Take(pageSize)
                                .ToList();
            return result;
        }
    }
}
