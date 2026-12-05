using System;

namespace Wsd.Common.Result
{
    /// <summary>
    /// 统一的接口返回结构。前端只看 code：0 成功，非 0 失败。
    /// 保持极简，不引第三方；序列化交给 Web 层的 JsonNetResult。
    /// </summary>
    public class ApiResult
    {
        public int code { get; set; }

        public string message { get; set; }

        public object data { get; set; }

        public static ApiResult Ok(object data = null, string message = "操作成功")
        {
            return new ApiResult { code = 0, message = message, data = data };
        }

        public static ApiResult Fail(string message, int code = 1)
        {
            return new ApiResult { code = code, message = message };
        }
    }

    /// <summary>
    /// 业务层的操作结果。需要带返回值时用泛型版本。
    /// </summary>
    public class OpResult
    {
        public bool Success { get; set; }

        public string Message { get; set; }

        public static OpResult Ok(string message = "操作成功")
        {
            return new OpResult { Success = true, Message = message };
        }

        public static OpResult Fail(string message)
        {
            return new OpResult { Success = false, Message = message };
        }
    }

    /// <summary>
    /// 「读一次」的结果：除了成败和说明，还带本次读到的值。
    ///
    /// 为什么要带值：读一次会更新实时表，但页面上的读数是渲染那一刻的快照。
    /// 只回一句"读取成功：温度 22.4"的话，页面还显示着旧值，
    /// 于是出现"读数 60.2%RH，可读一次说 60.0%RH"——用户没法判断该信哪个。
    /// 带上值之后前端可以就地更新，两边永远一致。
    /// </summary>
    public class PollReadResult : OpResult
    {
        /// <summary>本次读到的温度（已按平台口径补偿）</summary>
        public decimal? Temp { get; set; }

        /// <summary>本次读到的湿度</summary>
        public decimal? Humi { get; set; }

        /// <summary>本次采集时间（服务器时间）</summary>
        public DateTime? CollectTime { get; set; }
    }

    /// <summary>
    /// 分页结果。PageIndex 从 1 开始。
    /// </summary>
    public class PagedResult<T>
    {
        public int Total { get; set; }

        public int PageIndex { get; set; }

        public int PageSize { get; set; }

        public System.Collections.Generic.List<T> Items { get; set; }

        public int PageCount
        {
            get
            {
                if (PageSize <= 0) return 0;
                return (int)Math.Ceiling(Total * 1.0 / PageSize);
            }
        }

        public PagedResult()
        {
            Items = new System.Collections.Generic.List<T>();
            PageIndex = 1;
            PageSize = 20;
        }
    }
}
