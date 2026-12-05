using System.Data.Entity;
using System.Data.Entity.ModelConfiguration.Conventions;
using Wsd.Domain.Entitys.Monitor;
using Wsd.Domain.Entitys.System;

namespace Wsd.Infrastructure.DBUtility
{
    /// <summary>
    /// EF6 数据上下文（MySQL）。
    ///
    /// 两个关键点：
    /// 1. 关闭自动迁移：建表全部交给 DBScript 下的 SQL 脚本，现场可审核、可重复执行。
    /// 2. 必须声明 MySqlEFConfiguration：EF6 默认按 SQL Server 方式开启事务，
    ///    换到 MySQL 后 SaveChanges 会抛「error occurred while starting a transaction」。
    /// </summary>
    [DbConfigurationType(typeof(MySql.Data.EntityFramework.MySqlEFConfiguration))]
    public class WsdDbContext : DbContext
    {
        public WsdDbContext() : base("name=WsdDb")
        {
            Database.SetInitializer<WsdDbContext>(null);
            Configuration.LazyLoadingEnabled = false;
            Configuration.ProxyCreationEnabled = false;
        }

        protected override void OnModelCreating(DbModelBuilder modelBuilder)
        {
            // 表名已经在 [Table] 上写死，这里去掉 EF 默认的复数化，避免生成 MON_Devices
            modelBuilder.Conventions.Remove<PluralizingTableNameConvention>();
            base.OnModelCreating(modelBuilder);
        }

        #region 系统

        public DbSet<SYS_User> SYS_User { get; set; }

        public DbSet<SYS_Config> SYS_Config { get; set; }

        public DbSet<SYS_OperLog> SYS_OperLog { get; set; }

        public DbSet<SYS_LoginLog> SYS_LoginLog { get; set; }

        #endregion

        #region 监测

        public DbSet<MON_Area> MON_Area { get; set; }

        public DbSet<MON_Device> MON_Device { get; set; }

        public DbSet<MON_RealTime> MON_RealTime { get; set; }

        public DbSet<MON_Data> MON_Data { get; set; }

        public DbSet<MON_Alarm> MON_Alarm { get; set; }


        public DbSet<MON_Command> MON_Command { get; set; }

        // 指标字典 / 型号 / 设备指标阈值
        public DbSet<MON_Metric> MON_Metric { get; set; }

        public DbSet<MON_DeviceModel> MON_DeviceModel { get; set; }

        public DbSet<MON_DeviceModelMetric> MON_DeviceModel_Metric { get; set; }

        public DbSet<MON_DeviceMetric> MON_DeviceMetric { get; set; }

        #endregion
    }
}
