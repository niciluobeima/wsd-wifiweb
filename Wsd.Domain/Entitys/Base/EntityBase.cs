using System;
using System.ComponentModel.DataAnnotations;

namespace Wsd.Domain.Entitys.Base
{
    /// <summary>
    /// 所有实体的公共基类：主键 + 创建/修改留痕。
    ///
    /// 只有"需要有主键和审计列"的表继承它（MON_Area / MON_Device / SYS_User）；
    /// 其余实体（历史表、实时表、指令表）各自声明主键，因为它们的 Id 类型将来可能不同。
    /// </summary>
    public abstract class EntityBase
    {
        [Key]
        public int Id { get; set; }
    }

    /// <summary>带审计留痕的实体：谁建的、什么时候建的、最后谁改的。</summary>
    public abstract class AuditedEntityBase : EntityBase
    {
        /// <summary>创建时间（本地时间，跟数据库 DATETIME 对齐）</summary>
        public DateTime CreateTime { get; set; }

        /// <summary>创建人 Id；null/0 表示系统或自测写入（库里该列可空）</summary>
        public int? CreateUserId { get; set; }

        /// <summary>最后修改时间</summary>
        public DateTime? UpdateTime { get; set; }

        /// <summary>最后修改人 Id；没改过就是 null</summary>
        public int? UpdateUserId { get; set; }
    }
}
