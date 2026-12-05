using System;
using System.Collections.Generic;

namespace Wsd.Common.Const
{
    /// <summary>
    /// 全局常量。凡是"代码里写死、页面上会显示"的东西都集中在这里，
    /// 改一处即可，避免前后端各写一份对不上。
    /// </summary>
    public static class WsdConst
    {
        /// <summary>登录票据 Cookie 名</summary>
        public const string TicketCookie = "WsdTicket";

        /// <summary>登录票据有效期（分钟），可在 Web.config 覆盖</summary>
        public const int TicketExpireMinutes = 480;

        /// <summary>指标类型：3 温度、4 湿度（沿用现场报文 DT 编码，不要改）</summary>
        public const string DtTemp = "3";

        public const string DtHumi = "4";

        /// <summary>温度/湿度的数据库内码</summary>
        public const int MetricTemp = 1;

        public const int MetricHumi = 2;

        /// <summary>角色</summary>
        public const string RoleAdmin = "Admin";

        public const string RoleOperator = "Operator";

        public const string RoleViewer = "Viewer";

        /// <summary>报警类型</summary>
        public const int AlarmTypeUpper = 1;

        public const int AlarmTypeLower = 2;

        /// <summary>报警级别</summary>
        public const int AlarmLevelWarning = 1;

        public const int AlarmLevelSevere = 2;

        /// <summary>报警处理状态</summary>
        public const int AlarmStatusPending = 0;

        public const int AlarmStatusHandled = 1;

        public const int AlarmStatusIgnored = 2;

        /// <summary>通信协议</summary>
        public const int ProtocolAa55 = 1;

        public const int ProtocolModbus = 2;

        /// <summary>Modbus RTU 帧（透传模式，带 CRC16、无 MBAP 头）</summary>
        public const int ProtocolModbusRtu = 3;

        /// <summary>数据来源：屏主动上报 / 平台轮询</summary>
        public const int UplinkReport = 1;

        public const int UplinkPoll = 2;

        /// <summary>既上报也轮询（固件两种都支持时用）</summary>
        public const int UplinkBoth = 3;

        /// <summary>下发指令类型</summary>
        public const int CmdThreshold = 1;

        public const int CmdInterval = 3;

        /// <summary>下发指令状态</summary>
        public const int CmdPending = 0;

        public const int CmdSent = 1;

        public const int CmdSuccess = 2;

        public const int CmdFailed = 3;

        /// <summary>
        /// 指令有效期（秒）。设备"上报时顺路取件"这套里，取走超过这个时间没回执就算过期，
        /// 不再补发——否则一条老指令会一直占着队首，新指令永远排不上。
        /// 默认 300 秒（5 分钟），比常见上报周期（1~5 分钟）留足余量。
        /// </summary>
        public const int CmdTtlSeconds = 300;

        /// <summary>参数配置键名（SYS_Config.ConfigKey）</summary>
        public static class ConfigKey
        {
            /// <summary>默认采集/落库间隔（分钟）</summary>
            public const string DefaultInterval = "Collect.DefaultIntervalMinutes";

            /// <summary>离线判定阈值（分钟）</summary>
            public const string OfflineMinutes = "Collect.OfflineMinutes";

            /// <summary>同设备同指标报警抑制（分钟）</summary>
            public const string AlarmSuppressMinutes = "Alarm.SuppressMinutes";

            /// <summary>报警提示音开关 1/0</summary>
            public const string AlarmSoundEnabled = "Alarm.SoundEnabled";

            /// <summary>未登记设备是否自动建档 1/0</summary>
            public const string AutoRegisterDevice = "Collect.AutoRegisterDevice";

            /// <summary>平台名称</summary>
            public const string SystemName = "System.Name";

            /// <summary>单页最大导出行数</summary>
            public const string ExportMaxRows = "Export.MaxRows";

            /// <summary>是否允许平台直连设备下发 1/0</summary>
            public const string DirectPushEnabled = "Downlink.DirectPush";

            /// <summary>历史数据保留天数，0=永久保留</summary>
            public const string HistoryKeepDays = "Data.HistoryKeepDays";
        }

        public static string MetricName(int metric)
        {
            return metric == MetricHumi ? "湿度" : "温度";
        }

        public static string MetricUnit(int metric)
        {
            return metric == MetricHumi ? "%RH" : "℃";
        }

        public static string RoleName(string role)
        {
            switch (role)
            {
                case RoleAdmin: return "超级管理员";
                case RoleOperator: return "值班员";
                default: return "查看者";
            }
        }

        public static string AlarmTypeName(int type)
        {
            return type == AlarmTypeLower ? "低于下限" : "高于上限";
        }

        public static string AlarmLevelName(int level)
        {
            return level == AlarmLevelSevere ? "严重" : "警告";
        }

        public static string AlarmStatusName(int status)
        {
            switch (status)
            {
                case AlarmStatusHandled: return "已处理";
                case AlarmStatusIgnored: return "已忽略";
                default: return "待处理";
            }
        }

        public static string ProtocolName(int protocol)
        {
            if (protocol == ProtocolAa55) return "AA55 私有帧";
            if (protocol == ProtocolModbusRtu) return "Modbus RTU（透传）";
            return "Modbus TCP（网关模式）";
        }

        public static string UplinkName(int mode)
        {
            if (mode == UplinkPoll) return "平台轮询";
            if (mode == UplinkBoth) return "上报 + 轮询";
            return "屏主动上报";
        }

        public static string CmdTypeName(int type)
        {
            switch (type)
            {
                case CmdThreshold: return "阈值/补偿下发";
                case CmdInterval: return "采集间隔下发";
                default: return "其他";
            }
        }

        public static string CmdStatusName(int status)
        {
            switch (status)
            {
                case CmdSent: return "已取走";
                case CmdSuccess: return "执行成功";
                case CmdFailed: return "执行失败";
                default: return "待下发";
            }
        }

        /// <summary>采集间隔可选值（分钟）。上限卡在 60，保证「数据密度 ≤1H」这条硬要求。</summary>
        public static List<int> IntervalOptions()
        {
            return new List<int> { 1, 5, 10, 15, 30, 60 };
        }
    }
}
