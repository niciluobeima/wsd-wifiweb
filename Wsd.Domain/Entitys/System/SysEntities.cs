using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Wsd.Domain.Entitys.Base;

namespace Wsd.Domain.Entitys.System
{
    /// <summary>
    /// 系统用户。口令用 PBKDF2 散列 + 独立盐值，库里不存明文。
    /// </summary>
    [Table("SYS_User")]
    public class SYS_User : AuditedEntityBase
    {
        [Required]
        [StringLength(50)]
        public string UserName { get; set; }

        [Required]
        [StringLength(200)]
        public string PasswordHash { get; set; }

        [Required]
        [StringLength(100)]
        public string PasswordSalt { get; set; }

        [StringLength(50)]
        public string RealName { get; set; }

        /// <summary>Admin 超级管理员 / Operator 值班员 / Viewer 查看者</summary>
        [Required]
        [StringLength(20)]
        public string Role { get; set; }

        [StringLength(30)]
        public string Phone { get; set; }

        /// <summary>1 启用 0 停用</summary>
        public int Status { get; set; }

        public DateTime? LastLoginTime { get; set; }

        [StringLength(200)]
        public string Remark { get; set; }
    }

    /// <summary>
    /// 参数配置（键值对）。放在库里而不是配置文件，
    /// 现场人员改采集间隔、报警抑制时间不用碰 Web.config，也不用重启站点。
    /// </summary>
    [Table("SYS_Config")]
    public class SYS_Config
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [StringLength(100)]
        public string ConfigKey { get; set; }

        [StringLength(500)]
        public string ConfigValue { get; set; }

        [StringLength(100)]
        public string ConfigName { get; set; }

        [StringLength(300)]
        public string Remark { get; set; }

        public DateTime UpdateTime { get; set; }
    }

    /// <summary>
    /// 操作日志。谁在什么时候改了什么，出了问题能倒查。
    /// </summary>
    [Table("SYS_OperLog")]
    public class SYS_OperLog
    {
        [Key]
        public int Id { get; set; }

        public int? UserId { get; set; }

        [StringLength(50)]
        public string UserName { get; set; }

        [StringLength(50)]
        public string Module { get; set; }

        [StringLength(100)]
        public string Action { get; set; }

        [StringLength(1000)]
        public string Detail { get; set; }

        [StringLength(50)]
        public string Ip { get; set; }

        public DateTime CreateTime { get; set; }
    }

    /// <summary>
    /// 登录日志。连续失败次数靠它统计（同一账号 5 次失败锁 10 分钟）。
    /// </summary>
    [Table("SYS_LoginLog")]
    public class SYS_LoginLog
    {
        [Key]
        public int Id { get; set; }

        [StringLength(50)]
        public string UserName { get; set; }

        [StringLength(50)]
        public string Ip { get; set; }

        /// <summary>1 成功 0 失败</summary>
        public int Result { get; set; }

        [StringLength(200)]
        public string Message { get; set; }

        public DateTime CreateTime { get; set; }
    }
}
