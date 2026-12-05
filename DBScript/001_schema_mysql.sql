-- =============================================================================
-- 温湿度屏在线监控系统 · 建库建表脚本（MySQL 8.0）
--
-- 用法：
--   mysql -uroot -p < 001_schema_mysql.sql
--   或在 Navicat / SQLyog 里整段执行
--
-- 特点：
--   1. 可重复执行：全部 CREATE TABLE IF NOT EXISTS，不会报"表已存在"
--   2. 不删任何数据：本脚本只建不改，升级另开脚本
--   3. 字符集统一 utf8mb4：设备名、区域名里出现生僻字或 emoji 也不会写失败
-- =============================================================================

CREATE DATABASE IF NOT EXISTS `wsd_wifiweb`
  DEFAULT CHARACTER SET utf8mb4
  COLLATE utf8mb4_general_ci;

USE `wsd_wifiweb`;

-- -----------------------------------------------------------------------------
-- 1. 系统用户
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `SYS_User` (
  `Id`            INT           NOT NULL AUTO_INCREMENT,
  `UserName`      VARCHAR(50)   NOT NULL COMMENT '登录账号',
  `PasswordHash`  VARCHAR(200)  NOT NULL COMMENT 'PBKDF2 散列（Base64）',
  `PasswordSalt`  VARCHAR(100)  NOT NULL COMMENT '每账号独立盐值',
  `RealName`      VARCHAR(50)   NULL COMMENT '姓名',
  `Role`          VARCHAR(20)   NOT NULL COMMENT 'Admin/Operator/Viewer',
  `Phone`         VARCHAR(30)   NULL COMMENT '联系电话',
  `Status`        INT           NOT NULL DEFAULT 1 COMMENT '1 启用 0 停用',
  `LastLoginTime` DATETIME      NULL,
  `Remark`        VARCHAR(200)  NULL,
  `CreateTime`    DATETIME      NOT NULL,
  `UpdateTime`    DATETIME      NULL,
  `CreateUserId`  INT           NULL,
  `UpdateUserId`  INT           NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `UX_SYS_User_UserName` (`UserName`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='系统用户';

-- -----------------------------------------------------------------------------
-- 2. 参数配置（键值对，页面可改，不用重启站点）
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `SYS_Config` (
  `Id`          INT          NOT NULL AUTO_INCREMENT,
  `ConfigKey`   VARCHAR(100) NOT NULL COMMENT '参数键',
  `ConfigValue` VARCHAR(500) NULL     COMMENT '参数值',
  `ConfigName`  VARCHAR(100) NULL     COMMENT '显示名称',
  `Remark`      VARCHAR(300) NULL     COMMENT '说明',
  `UpdateTime`  DATETIME     NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `UX_SYS_Config_Key` (`ConfigKey`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='平台参数配置';

-- -----------------------------------------------------------------------------
-- 3. 操作日志 / 登录日志
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `SYS_OperLog` (
  `Id`         INT           NOT NULL AUTO_INCREMENT,
  `UserId`     INT           NULL,
  `UserName`   VARCHAR(50)   NULL,
  `Module`     VARCHAR(50)   NULL COMMENT '模块',
  `Action`     VARCHAR(100)  NULL COMMENT '动作',
  `Detail`     VARCHAR(1000) NULL COMMENT '明细',
  `Ip`         VARCHAR(50)   NULL,
  `CreateTime` DATETIME      NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_OperLog_Time` (`CreateTime`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='操作日志';

CREATE TABLE IF NOT EXISTS `SYS_LoginLog` (
  `Id`         INT          NOT NULL AUTO_INCREMENT,
  `UserName`   VARCHAR(50)  NULL,
  `Ip`         VARCHAR(50)  NULL,
  `Result`     INT          NOT NULL DEFAULT 0 COMMENT '1 成功 0 失败',
  `Message`    VARCHAR(200) NULL,
  `CreateTime` DATETIME     NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_LoginLog_User_Time` (`UserName`, `CreateTime`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='登录日志';

-- -----------------------------------------------------------------------------
-- 4. 区域（车间 / 库房）
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `MON_Area` (
  `Id`           INT          NOT NULL AUTO_INCREMENT,
  `AreaName`     VARCHAR(50)  NOT NULL,
  `Sort`         INT          NOT NULL DEFAULT 0,
  `Remark`       VARCHAR(200) NULL,
  `CreateTime`   DATETIME     NOT NULL,
  `UpdateTime`   DATETIME     NULL,
  `CreateUserId` INT          NULL,
  `UpdateUserId` INT          NULL,
  PRIMARY KEY (`Id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='区域';

-- -----------------------------------------------------------------------------
-- 5. 设备（温湿度屏）
--
-- 上下限与补偿值都存"正常值"（25.3 表示 25.3℃），下发时乘 10 转 0.1 单位整数。
-- IntervalMinutes 有 CHECK 约束：1~60，从库层面守住"数据密度 ≤1H"这条硬要求。
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `MON_Device` (
  `Id`              INT           NOT NULL AUTO_INCREMENT,
  `DeviceNo`        VARCHAR(50)   NOT NULL COMMENT '设备编号=报文BN，唯一',
  `DeviceName`      VARCHAR(100)  NOT NULL,
  `AreaId`          INT           NULL,
  `Model`           VARCHAR(50)   NULL,
  `InstallAddress`  VARCHAR(100)  NULL,
  `TempUp`          DECIMAL(10,1) NULL COMMENT '温度上限',
  `TempDown`        DECIMAL(10,1) NULL COMMENT '温度下限',
  `HumiUp`          DECIMAL(10,1) NULL COMMENT '湿度上限',
  `HumiDown`        DECIMAL(10,1) NULL COMMENT '湿度下限',
  `TempOffset`      DECIMAL(10,1) NOT NULL DEFAULT 0 COMMENT '温度补偿值',
  `HumiOffset`      DECIMAL(10,1) NOT NULL DEFAULT 0 COMMENT '湿度补偿值',
  `Protocol`        INT           NOT NULL DEFAULT 1 COMMENT '1 AA55私有帧 2 ModbusTCP',
  `IpAddress`       VARCHAR(50)   NULL COMMENT '设备IP（直连下发用）',
  `Port`            INT           NOT NULL DEFAULT 8000 COMMENT '设备TCP端口',
  `SlaveId`         INT           NOT NULL DEFAULT 1 COMMENT 'Modbus从站地址/AA55设备号',
  `UplinkMode`      INT           NOT NULL DEFAULT 1 COMMENT '1 屏主动上报 2 平台轮询 3 两者',
  `OffsetApplyAt`   INT           NOT NULL DEFAULT 1 COMMENT '1 设备端已生效 2 平台端补算',
  `IntervalMinutes` INT           NOT NULL DEFAULT 60 COMMENT '采集间隔（分钟）1~60',
  `AlarmEnabled`    INT           NOT NULL DEFAULT 1 COMMENT '1 参与报警判定',
  `Status`          INT           NOT NULL DEFAULT 1 COMMENT '1 启用 0 停用',
  `LastOnlineTime`  DATETIME      NULL COMMENT '最后上报时间',
  `Remark`          VARCHAR(300)  NULL,
  `CreateTime`      DATETIME      NOT NULL,
  `UpdateTime`      DATETIME      NULL,
  `CreateUserId`    INT           NULL,
  `UpdateUserId`    INT           NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `UX_MON_Device_No` (`DeviceNo`),
  KEY `IX_MON_Device_Area` (`AreaId`),
  CONSTRAINT `CK_MON_Device_Interval` CHECK (`IntervalMinutes` >= 1 AND `IntervalMinutes` <= 60)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='温湿度屏设备';

-- -----------------------------------------------------------------------------
-- 6. 实时值（每台设备一行，看板只读这张表）
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `MON_RealTime` (
  `Id`          INT           NOT NULL AUTO_INCREMENT,
  `DeviceId`    INT           NOT NULL,
  `TempRaw`     DECIMAL(10,1) NULL COMMENT '上报原始温度',
  `HumiRaw`     DECIMAL(10,1) NULL COMMENT '上报原始湿度',
  `TempValue`   DECIMAL(10,1) NULL COMMENT '补偿后温度',
  `HumiValue`   DECIMAL(10,1) NULL COMMENT '补偿后湿度',
  `TempAlarm`   INT           NOT NULL DEFAULT 0,
  `HumiAlarm`   INT           NOT NULL DEFAULT 0,
  `CollectTime` DATETIME      NULL,
  `UpdateTime`  DATETIME      NOT NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `UX_MON_RealTime_Device` (`DeviceId`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='实时数据';

-- -----------------------------------------------------------------------------
-- 7. 历史数据（永久保存，不自动清理）
--
-- 索引按"设备+时间"和"时间"两个维度建：
--   按机台导出 → 走 DeviceId+CollectTime
--   按日/小时汇总 → 走 CollectTime
-- DataDate 是冗余的日期列，按天筛选时避免对时间列做函数运算导致索引失效。
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `MON_Data` (
  `Id`          BIGINT        NOT NULL AUTO_INCREMENT,
  `DeviceId`    INT           NOT NULL,
  `DeviceNo`    VARCHAR(50)   NOT NULL,
  `TempRaw`     DECIMAL(10,1) NULL,
  `HumiRaw`     DECIMAL(10,1) NULL,
  `TempValue`   DECIMAL(10,1) NULL,
  `HumiValue`   DECIMAL(10,1) NULL,
  `TempOffset`  DECIMAL(10,1) NOT NULL DEFAULT 0 COMMENT '落库时生效的温度补偿',
  `HumiOffset`  DECIMAL(10,1) NOT NULL DEFAULT 0,
  `CollectTime` DATETIME      NOT NULL COMMENT '采集时间',
  `DataDate`    DATE          NOT NULL COMMENT '采集日期（冗余，便于按天筛选）',
  `IsAlarm`     INT           NOT NULL DEFAULT 0,
  `CreateTime`  DATETIME      NOT NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_MON_Data_Device_Time` (`DeviceId`, `CollectTime`),
  KEY `IX_MON_Data_Time` (`CollectTime`),
  KEY `IX_MON_Data_Date` (`DataDate`),
  KEY `IX_MON_Data_No_Time` (`DeviceNo`, `CollectTime`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='历史数据（永久保存）';

-- -----------------------------------------------------------------------------
-- 8. 报警记录
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `MON_Alarm` (
  `Id`             BIGINT        NOT NULL AUTO_INCREMENT,
  `DeviceId`       INT           NOT NULL,
  `DeviceNo`       VARCHAR(50)   NULL,
  `DeviceName`     VARCHAR(100)  NULL,
  `MetricType`     INT           NOT NULL COMMENT '1 温度 2 湿度',
  `AlarmType`      INT           NOT NULL COMMENT '1 高于上限 2 低于下限',
  `Level`          INT           NOT NULL DEFAULT 1 COMMENT '1 警告 2 严重',
  `TriggerValue`   DECIMAL(10,1) NOT NULL COMMENT '触发值',
  `LimitValue`     DECIMAL(10,1) NOT NULL COMMENT '当时的限值',
  `AlarmTime`      DATETIME      NOT NULL,
  `LastTime`       DATETIME      NULL COMMENT '持续中的最后上报时间',
  `PeakValue`      DECIMAL(10,1) NULL COMMENT '持续期间极值',
  `RecoverTime`    DATETIME      NULL COMMENT '恢复时间',
  `RecoverValue`   DECIMAL(10,1) NULL,
  `Status`         INT           NOT NULL DEFAULT 0 COMMENT '0 待处理 1 已处理 2 已忽略',
  `HandleUserId`   INT           NULL,
  `HandleUserName` VARCHAR(50)   NULL,
  `HandleTime`     DATETIME      NULL,
  `HandleRemark`   VARCHAR(500)  NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_MON_Alarm_Time` (`AlarmTime`),
  KEY `IX_MON_Alarm_Device_Metric` (`DeviceId`, `MetricType`, `Status`),
  KEY `IX_MON_Alarm_Status` (`Status`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='报警记录';

-- -----------------------------------------------------------------------------
-- 9. 调校记录
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `MON_Calibration` (
  `Id`            BIGINT        NOT NULL AUTO_INCREMENT,
  `DeviceId`      INT           NOT NULL,
  `DeviceNo`      VARCHAR(50)   NULL,
  `DeviceName`    VARCHAR(100)  NULL,
  `MetricType`    INT           NOT NULL COMMENT '1 温度 2 湿度',
  `StandardValue` DECIMAL(10,1) NOT NULL COMMENT '标准仪器读数',
  `BeforeValue`   DECIMAL(10,1) NOT NULL COMMENT '校准前显示值',
  `BeforeOffset`  DECIMAL(10,1) NOT NULL COMMENT '校准前补偿',
  `DiffValue`     DECIMAL(10,1) NOT NULL COMMENT '偏差',
  `AfterOffset`   DECIMAL(10,1) NOT NULL COMMENT '校准后补偿',
  `OperatorId`    INT           NULL,
  `OperatorName`  VARCHAR(50)   NULL,
  `CalibrateTime` DATETIME      NOT NULL,
  `Remark`        VARCHAR(300)  NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_MON_Calibration_Device` (`DeviceId`, `CalibrateTime`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='调校记录';

-- -----------------------------------------------------------------------------
-- 10. 下发指令队列
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `MON_Command` (
  `Id`         BIGINT        NOT NULL AUTO_INCREMENT,
  `DeviceId`   INT           NOT NULL,
  `DeviceNo`   VARCHAR(50)   NOT NULL,
  `CmdType`    INT           NOT NULL COMMENT '1 阈值/补偿 3 采集间隔',
  `Payload`    VARCHAR(2000) NULL COMMENT 'JSON 载荷：protocol/frame/writes/text',
  `Status`     INT           NOT NULL DEFAULT 0 COMMENT '0 待下发 1 已取走 2 成功 3 失败',
  `RetryCount` INT           NOT NULL DEFAULT 0,
  `CreateTime` DATETIME      NOT NULL,
  `SendTime`   DATETIME      NULL,
  `AckTime`    DATETIME      NULL,
  `AckMessage` VARCHAR(300)  NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_MON_Command_Device_Status` (`DeviceNo`, `Status`),
  KEY `IX_MON_Command_Status` (`Status`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='下发指令队列';
