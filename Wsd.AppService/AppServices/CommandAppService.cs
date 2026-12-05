using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Wsd.AppService.Protocol;
using Wsd.Common.Const;
using Wsd.Common.DtoModel;
using Wsd.Common.Helper;
using Wsd.Common.Result;
using Wsd.Infrastructure.DBUtility;
using Wsd.Infrastructure.Repositories;

namespace Wsd.AppService.AppServices
{
    /// <summary>
    /// 下发指令的对外服务。
    ///
    /// 两条通道共用同一份指令表（MON_Command），区别只在"谁来发"：
    ///   1) 上报捎带（HTTP 通道，和 wsyweb 一致）：设备 POST 上报数据时，
    ///      平台在响应里顺路把一条待下发指令带回去，设备执行完回执。
    ///      —— 平台从不主动连设备，设备在线就最多延迟一个上报周期生效。
    ///   2) 直连推送（Modbus 通道）：保存参数时平台连设备的 502 端口写寄存器（DownlinkAppService）。
    ///
    /// 报文约定（与《硬件对接说明》一致）：
    ///   GET  /api/Command/Pending?bn=1   → 取走该设备的待下发指令（取走即置为"已取走"，网关用）
    ///   GET  /api/Command/Cmd?bn=1       → 取走一条，字段压成 i/t/v/x（8051 直接解析用）
    ///   POST /api/Command/Ack            → 回执 id、success、message
    /// </summary>
    public class CommandAppService
    {
        private static readonly Dictionary<string, string> RegisterNames = new Dictionary<string, string>
        {
            { "0", "温度上限(0.1℃)" },
            { "1", "温度下限(0.1℃)" },
            { "2", "湿度上限(0.1%RH)" },
            { "3", "湿度下限(0.1%RH)" },
            { "4", "温度补偿(0.1℃)" },
            { "5", "湿度补偿(0.1%RH)" }
        };

        /// <summary>
        /// 设备上报时"顺路取件"：取该设备最早一条待下发指令，并置为已取走。
        ///
        /// 只发一次是刻意的：设备每次上报都会来问，同一条指令反复下发，
        /// 设备就会不停重放（管理员其实只操作了一次）。没取走或取走了没回执，
        /// 在「下发记录」里都看得出来。
        /// </summary>
        public CommandDto TakeOne(string deviceNo)
        {
            if (string.IsNullOrWhiteSpace(deviceNo)) return null;

            string no = deviceNo.Trim();

            using (var db = new WsdDbContext())
            {
                var now = DateTime.Now;
                var expireBefore = now.AddSeconds(-WsdConst.CmdTtlSeconds);

                // 先把等太久的作废：否则老指令永远占着队首，新指令排不上
                var stale = db.MON_Command
                              .Where(c => c.DeviceNo == no && c.Status == WsdConst.CmdPending && c.CreateTime < expireBefore)
                              .ToList();

                foreach (var item in stale)
                {
                    item.Status = WsdConst.CmdFailed;
                    item.AckMessage = "超过有效期仍未取走";
                }

                // 必须先把过期行落库，否则下面查"待下发"还会把刚作废的那条查出来，
                // 结果就是过期指令照样发给设备（自测第 22 节踩过这个坑）
                if (stale.Count > 0) db.SaveChanges();

                var cmd = db.MON_Command
                            .Where(c => c.DeviceNo == no && c.Status == WsdConst.CmdPending)
                            .OrderBy(c => c.Id)
                            .FirstOrDefault();

                if (cmd != null)
                {
                    cmd.Status = WsdConst.CmdSent;
                    cmd.SendTime = now;
                }

                if (cmd == null) return null;

                db.SaveChanges();

                if (cmd != null)
                {
                    LogHelper.Info(string.Format("设备 {0} 上报时取走指令 {1}：{2}", no, cmd.Id, WsdConst.CmdTypeName(cmd.CmdType)));
                }

                return cmd == null ? null : ToDto(cmd);
            }
        }

        /// <summary>回执。执行成功置 2，失败置 3 并记录原因。</summary>
        public OpResult Ack(int id, bool success, string message)
        {
            using (var db = new WsdDbContext())
            {
                var repo = new CmdRepository(db);
                var cmd = repo.GetById(id);
                if (cmd == null) return OpResult.Fail("指令不存在");

                cmd.Status = success ? WsdConst.CmdSuccess : WsdConst.CmdFailed;
                cmd.AckTime = DateTime.Now;
                cmd.AckMessage = ValueHelper.Truncate(message, 300);
                repo.SaveChanges();

                if (!success)
                {
                    LogHelper.Warn(string.Format("设备 {0} 指令 {1} 执行失败：{2}", cmd.DeviceNo, cmd.Id, message));
                }

                return OpResult.Ok();
            }
        }

        /// <summary>页面重新下发（把状态改回待下发）。</summary>
        public OpResult Resend(int id, int userId, string userName)
        {
            using (var db = new WsdDbContext())
            {
                var repo = new CmdRepository(db);
                var cmd = repo.GetById(id);
                if (cmd == null) return OpResult.Fail("指令不存在");
                if (cmd.Status == WsdConst.CmdPending) return OpResult.Fail("该指令还在排队，无需重发");

                // 同设备同类型只保留一条待下发，避免外部程序重复写寄存器
                repo.SupersedeOld(cmd.DeviceId, cmd.CmdType);

                cmd.Status = WsdConst.CmdPending;
                cmd.SendTime = null;
                cmd.AckTime = null;
                cmd.AckMessage = null;
                // 人工重发：把自动重试次数清零，让它重新获得 3 次机会
                cmd.RetryCount = 0;

                new SysRepository(db).AddOperLog(new Wsd.Domain.Entitys.System.SYS_OperLog
                {
                    UserId = userId,
                    UserName = userName,
                    Module = "下发管理",
                    Action = "重新下发",
                    Detail = string.Format("设备 {0} 指令 {1}", cmd.DeviceNo, cmd.Id),
                    CreateTime = DateTime.Now
                });

                repo.SaveChanges();
                return OpResult.Ok("已重新排队，等待下发");
            }
        }

        public PagedResult<CommandListView> Query(int? deviceId, int pageIndex, int pageSize)
        {
            using (var db = new WsdDbContext())
            {
                // 协议与参数摘要由 CommandListView 自己从 Payload 里解析（只读属性），
                // 这里不需要再补一遍
                return new CmdRepository(db).Query(deviceId, pageIndex, pageSize);
            }
        }

        public int CountPending()
        {
            using (var db = new WsdDbContext())
            {
                return new CmdRepository(db).CountPending();
            }
        }

        /// <summary>
        /// 立即下发：把队列里的待下发指令直连推给设备（页面上的"立即下发"）。
        /// </summary>
        public OpResult PushNow(int? deviceId)
        {
            var downlink = new DownlinkAppService();
            PushSummary summary = deviceId.HasValue && deviceId.Value > 0
                ? downlink.PushForDevice(deviceId.Value)
                : downlink.PushPending(50);

            if (!summary.DirectPushEnabled)
            {
                return OpResult.Fail("平台直连下发已关闭（参数配置里可打开）。当前只能由现场网关来取指令。");
            }
            if (summary.Success == 0 && summary.Failed == 0)
            {
                return OpResult.Fail("没有待下发的指令");
            }

            string message = string.Format("下发完成：成功 {0} 条，失败 {1} 条", summary.Success, summary.Failed);
            if (summary.Failed > 0) message += "。失败的指令已留在队列，可在下发记录里看原因或重发。";

            return new OpResult { Success = summary.Failed == 0, Message = message };
        }

        /// <summary>
        /// 把库里的 JSON 载荷转成对外 DTO。
        /// 网关拿到的是"已经算好的东西"：
        ///   AA55   → frameHex 直接按字节发
        ///   Modbus → writes 按顺序逐条写（第一条是 29 号写保护）
        /// 现场不需要再理解温湿度业务。
        /// </summary>
        private static CommandDto ToDto(Domain.Entitys.Monitor.MON_Command cmd)
        {
            var dto = new CommandDto
            {
                Id = cmd.Id,
                DeviceNo = cmd.DeviceNo,
                CmdType = cmd.CmdType,
                Payload = cmd.Payload,
                CreateTime = cmd.CreateTime
            };

            var payload = CommandPayload.Parse(cmd.Payload);
            if (payload == null) return dto;

            dto.Protocol = payload.Protocol;
            dto.Ip = payload.Ip;
            dto.Port = payload.Port;
            dto.SlaveId = payload.SlaveId;
            dto.FrameHex = payload.FrameHex;
            dto.Writes = payload.Writes;
            dto.Text = payload.Text;

            // HTTP 通道要的是"参数值"而不是寄存器写列表：从设备档案现算一份，
            // 省得固件再理解一遍 writes
            var device = new WsdDbContext().MON_Device.AsNoTracking().FirstOrDefault(d => d.Id == cmd.DeviceId);
            if (device != null)
            {
                dto.ParamValue = DownlinkPayloadBuilder.BuildParamValue(device);
            }

            return dto;
        }
    }
}
