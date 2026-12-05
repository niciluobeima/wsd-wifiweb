-- =============================================================================
-- 007 · 指标字典 + 设备型号 + 设备指标阈值（照 wsyweb 的模型）
--
-- 解决什么问题：
--   原来「能测什么指标、上下限、补偿」是写死在 MON_Device 的 TempUp/TempDown/... 上的，
--   只认识温度和湿度。现在拆成四层：
--
--     MON_Metric          指标字典（温度/湿度，含单位、小数位、默认上下限、Modbus 寄存器地址）
--                         地址按现场固件表：0 当前温度 / 1 当前湿度 / 2 温度上限 / 3 温度下限
--                                         / 4 温度补偿 / 5 湿度上限 / 6 湿度下限 / 7 湿度补偿
--     MON_DeviceModel     设备型号（型号名称/型号/品牌），一个型号能测哪几项指标
--     MON_DeviceModel_Metric   型号 ↔ 可测指标（多对多）
--     MON_DeviceMetric    某台设备启用了哪几项指标，以及它自己的下限/上限/补偿/报警
--
--   MON_Device 只保留「设备是谁」（编号/名称/区域/型号/安装/通信），不再存阈值。
--   但为了不打断已有的下发、报警、导出逻辑，保存设备时仍会把温度/湿度的
--   阈值与补偿回写到 MON_Device 的同名列（TempUp/TempDown/... ），
--   等于是"指标表是主数据、旧列是派生缓存"，两边始终一致。
--
-- 可重复执行：建表用 IF NOT EXISTS，加列用 wsd_add_column，种子用 NOT EXISTS 保护。
-- =============================================================================

USE `wsd_wifiweb`;

-- -----------------------------------------------------------------------------
-- 1. 指标字典
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `MON_Metric` (
  `Id`             INT           NOT NULL AUTO_INCREMENT,
  `MetricCode`     VARCHAR(30)   NOT NULL COMMENT '编码，与报文 DT 对应：temp / humi',
  `MetricName`     VARCHAR(50)   NOT NULL COMMENT '显示名称：温度 / 湿度',
  `Unit`           VARCHAR(20)   NULL     COMMENT '单位：℃ / %RH',
  `DecimalDigits`  INT           NOT NULL DEFAULT 1 COMMENT '展示小数位',
  `DefaultMin`     DECIMAL(10,1) NULL     COMMENT '默认下限（设备未单独设置时用）',
  `DefaultMax`     DECIMAL(10,1) NULL     COMMENT '默认上限',
  `RegValueAddr`   INT           NULL     COMMENT '当前值寄存器（轮询读，FC03）',
  `RegUpAddr`      INT           NULL     COMMENT '上限寄存器（FC06 写）',
  `RegDownAddr`    INT           NULL     COMMENT '下限寄存器',
  `RegOffsetAddr`  INT           NULL     COMMENT '补偿寄存器',
  `Sort`           INT           NOT NULL DEFAULT 0,
  `Status`         INT           NOT NULL DEFAULT 1 COMMENT '1 启用 0 停用',
  `Remark`         VARCHAR(300)  NULL,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `UX_MON_Metric_Code` (`MetricCode`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='监测指标字典';

-- -----------------------------------------------------------------------------
-- 2. 设备型号
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `MON_DeviceModel` (
  `Id`          INT          NOT NULL AUTO_INCREMENT,
  `ModelName`   VARCHAR(50)  NOT NULL COMMENT '型号名称：温湿度看板',
  `ModelCode`   VARCHAR(50)  NULL     COMMENT '型号编码：WSD-TH200',
  `Brand`       VARCHAR(50)  NULL     COMMENT '品牌/厂商',
  `Status`      INT          NOT NULL DEFAULT 1 COMMENT '1 启用 0 停用',
  `Remark`      VARCHAR(300) NULL,
  `CreateTime`  DATETIME     NOT NULL,
  `UpdateTime`  DATETIME     NULL,
  PRIMARY KEY (`Id`),
  KEY `IX_DeviceModel_Code` (`ModelCode`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='设备型号';

-- -----------------------------------------------------------------------------
-- 3. 型号 ↔ 可测指标
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `MON_DeviceModel_Metric` (
  `Id`        INT NOT NULL AUTO_INCREMENT,
  `ModelId`   INT NOT NULL,
  `MetricId`  INT NOT NULL,
  `Sort`      INT NOT NULL DEFAULT 0,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `UX_ModelMetric` (`ModelId`, `MetricId`),
  KEY `IX_ModelMetric_Metric` (`MetricId`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='型号可测指标';

-- -----------------------------------------------------------------------------
-- 4. 设备启用的指标 + 阈值
-- -----------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS `MON_DeviceMetric` (
  `Id`            INT           NOT NULL AUTO_INCREMENT,
  `DeviceId`      INT           NOT NULL,
  `MetricId`      INT           NOT NULL,
  `Enabled`       INT           NOT NULL DEFAULT 1 COMMENT '1 启用采集 0 不启用',
  `MinValue`      DECIMAL(10,1) NULL     COMMENT '本设备下限，NULL 用字典默认',
  `MaxValue`      DECIMAL(10,1) NULL     COMMENT '本设备上限',
  `OffsetValue`   DECIMAL(10,1) NOT NULL DEFAULT 0 COMMENT '补偿值（显示值 = 采集值 + 补偿）',
  `AlarmEnabled`  INT           NOT NULL DEFAULT 1 COMMENT '1 参与报警 0 只采集',
  `Sort`          INT           NOT NULL DEFAULT 0,
  PRIMARY KEY (`Id`),
  UNIQUE KEY `UX_DeviceMetric` (`DeviceId`, `MetricId`),
  KEY `IX_DeviceMetric_Metric` (`MetricId`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='设备指标与阈值';

-- -----------------------------------------------------------------------------
-- 5. MON_Device 加型号与安装日期
--    （001 全新安装时没有这两列，这里补上；重复执行会跳过）
-- -----------------------------------------------------------------------------
DROP PROCEDURE IF EXISTS `wsd_add_column`;
DELIMITER $$
CREATE PROCEDURE `wsd_add_column`(IN tbl VARCHAR(64), IN col VARCHAR(64), IN ddl TEXT)
BEGIN
    IF NOT EXISTS (SELECT 1 FROM information_schema.columns
                   WHERE table_schema = DATABASE() AND table_name = tbl AND column_name = col) THEN
        SET @stmt = CONCAT('ALTER TABLE `', tbl, '` ADD COLUMN ', ddl);
        PREPARE s FROM @stmt;
        EXECUTE s;
        DEALLOCATE PREPARE s;
    END IF;
END$$
DELIMITER ;

CALL `wsd_add_column`('MON_Device', 'ModelId',
    '`ModelId` INT NULL COMMENT ''所属设备型号'' AFTER `DeviceName`');

CALL `wsd_add_column`('MON_Device', 'InstallDate',
    '`InstallDate` DATE NULL COMMENT ''安装日期'' AFTER `InstallAddress`');

DROP PROCEDURE IF EXISTS `wsd_add_column`;

-- -----------------------------------------------------------------------------
-- 6. 种子：温度、湿度两个指标
--    寄存器地址按现场屏固件表（其余地址固件不允许系统改写）：
--      0 当前温度(R) / 1 当前湿度(R)
--      2 温度上限 / 3 温度下限 / 4 温度补偿
--      5 湿度上限 / 6 湿度下限 / 7 湿度补偿
-- -----------------------------------------------------------------------------
INSERT INTO `MON_Metric`
  (`MetricCode`, `MetricName`, `Unit`, `DecimalDigits`, `DefaultMin`, `DefaultMax`,
   `RegValueAddr`, `RegUpAddr`, `RegDownAddr`, `RegOffsetAddr`, `Sort`, `Status`, `Remark`)
SELECT 'temp', '温度', '℃', 1, 5.0, 30.0, 0, 2, 3, 4, 1, 1, '0 当前值 / 2 上限 / 3 下限 / 4 补偿，0.1℃ int16'
WHERE NOT EXISTS (SELECT 1 FROM `MON_Metric` WHERE `MetricCode` = 'temp');

INSERT INTO `MON_Metric`
  (`MetricCode`, `MetricName`, `Unit`, `DecimalDigits`, `DefaultMin`, `DefaultMax`,
   `RegValueAddr`, `RegUpAddr`, `RegDownAddr`, `RegOffsetAddr`, `Sort`, `Status`, `Remark`)
SELECT 'humi', '湿度', '%RH', 1, 30.0, 70.0, 1, 5, 6, 7, 2, 1, '1 当前值 / 5 上限 / 6 下限 / 7 补偿，0.1%RH int16'
WHERE NOT EXISTS (SELECT 1 FROM `MON_Metric` WHERE `MetricCode` = 'humi');

-- -----------------------------------------------------------------------------
-- 7. 种子：型号 WSD-TH200（温湿度看板），可测温度 + 湿度
-- -----------------------------------------------------------------------------
INSERT INTO `MON_DeviceModel` (`ModelName`, `ModelCode`, `Brand`, `Status`, `Remark`, `CreateTime`)
SELECT '温湿度看板', 'WSD-TH200', '自有', 1, '默认型号：温湿度一体，Modbus 从站', NOW()
WHERE NOT EXISTS (SELECT 1 FROM `MON_DeviceModel` WHERE `ModelCode` = 'WSD-TH200');

INSERT INTO `MON_DeviceModel_Metric` (`ModelId`, `MetricId`, `Sort`)
SELECT m.`Id`, t.`Id`, t.`Sort`
FROM `MON_DeviceModel` m
JOIN `MON_Metric` t ON t.`MetricCode` IN ('temp', 'humi')
WHERE m.`ModelCode` = 'WSD-TH200'
  AND NOT EXISTS (SELECT 1 FROM `MON_DeviceModel_Metric` x
                  WHERE x.`ModelId` = m.`Id` AND x.`MetricId` = t.`Id`);

-- -----------------------------------------------------------------------------
-- 8. 存量设备：挂上型号 + 把旧的阈值/补偿迁进指标表
--    只在指标表还没有该设备记录时插入，重复执行不会覆盖现场改过的值。
-- -----------------------------------------------------------------------------
UPDATE `MON_Device` d
JOIN `MON_DeviceModel` m ON m.`ModelCode` = 'WSD-TH200'
SET d.`ModelId` = m.`Id`
WHERE d.`ModelId` IS NULL;

-- 温度
INSERT INTO `MON_DeviceMetric` (`DeviceId`, `MetricId`, `Enabled`, `MinValue`, `MaxValue`, `OffsetValue`, `AlarmEnabled`, `Sort`)
SELECT d.`Id`, t.`Id`, 1, d.`TempDown`, d.`TempUp`, IFNULL(d.`TempOffset`, 0), d.`AlarmEnabled`, 1
FROM `MON_Device` d
JOIN `MON_Metric` t ON t.`MetricCode` = 'temp'
WHERE NOT EXISTS (SELECT 1 FROM `MON_DeviceMetric` x WHERE x.`DeviceId` = d.`Id` AND x.`MetricId` = t.`Id`);

-- 湿度
INSERT INTO `MON_DeviceMetric` (`DeviceId`, `MetricId`, `Enabled`, `MinValue`, `MaxValue`, `OffsetValue`, `AlarmEnabled`, `Sort`)
SELECT d.`Id`, t.`Id`, 1, d.`HumiDown`, d.`HumiUp`, IFNULL(d.`HumiOffset`, 0), d.`AlarmEnabled`, 2
FROM `MON_Device` d
JOIN `MON_Metric` t ON t.`MetricCode` = 'humi'
WHERE NOT EXISTS (SELECT 1 FROM `MON_DeviceMetric` x WHERE x.`DeviceId` = d.`Id` AND x.`MetricId` = t.`Id`);

-- -----------------------------------------------------------------------------
-- 9. 已建库的地址纠正（本脚本重复执行也安全）
--    早期版本把上下限/补偿映射到 0~5、当前值映射到 10/11，与现场固件不符，这里统一纠正。
-- -----------------------------------------------------------------------------
UPDATE `MON_Metric`
SET `RegValueAddr` = 0, `RegUpAddr` = 2, `RegDownAddr` = 3, `RegOffsetAddr` = 4,
    `Remark` = '0 当前值 / 2 上限 / 3 下限 / 4 补偿，0.1℃ int16'
WHERE `MetricCode` = 'temp';

UPDATE `MON_Metric`
SET `RegValueAddr` = 1, `RegUpAddr` = 5, `RegDownAddr` = 6, `RegOffsetAddr` = 7,
    `Remark` = '1 当前值 / 5 上限 / 6 下限 / 7 补偿，0.1%RH int16'
WHERE `MetricCode` = 'humi';
