-- =============================================================================
-- 003 · 设备通信参数（对接中达 LED 屏的 AA55 私有帧 / Modbus TCP 下发）
--
-- 用途：给已有的 MON_Device 补上"怎么连设备、用什么协议下发"的字段。
-- 全新安装跑 001 就已经包含这些列，本脚本会自动跳过（可重复执行）。
--
--   Protocol     1 = AA55 私有帧（历史协议，本项目不用）
--                2 = Modbus TCP（DR164 网关模式）
--                3 = Modbus RTU（DR164 透传模式）
--   IpAddress    设备 IP，直连下发用；为空则只能由网关来拉指令
--   Port         设备端口，现场 LED 屏是 8000
--   SlaveId      Modbus 从站地址 / AA55 帧里的设备号，必须与屏上设置一致
-- =============================================================================

USE `wsd_wifiweb`;

DROP PROCEDURE IF EXISTS `wsd_add_column`;

-- 下发载荷比原来长了（多了 protocol/ip/port/frame/writes），把字段加宽到 2000。
-- MODIFY 重复执行只会改类型，不会丢数据。
ALTER TABLE `MON_Command`
    MODIFY COLUMN `Payload` VARCHAR(2000) NULL COMMENT 'JSON 载荷：protocol/frame/writes/text';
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

CALL `wsd_add_column`('MON_Device', 'Protocol',
    '`Protocol` INT NOT NULL DEFAULT 1 COMMENT ''1 AA55私有帧 2 ModbusTCP'' AFTER `HumiOffset`');

CALL `wsd_add_column`('MON_Device', 'IpAddress',
    '`IpAddress` VARCHAR(50) NULL COMMENT ''设备IP（直连下发）'' AFTER `Protocol`');

CALL `wsd_add_column`('MON_Device', 'Port',
    '`Port` INT NOT NULL DEFAULT 8000 COMMENT ''设备TCP端口'' AFTER `IpAddress`');

CALL `wsd_add_column`('MON_Device', 'SlaveId',
    '`SlaveId` INT NOT NULL DEFAULT 1 COMMENT ''Modbus从站地址/AA55设备号'' AFTER `Port`');

DROP PROCEDURE IF EXISTS `wsd_add_column`;

-- 下发载荷比原来长了（多了 protocol/ip/port/frame/writes），把字段加宽到 2000。
-- MODIFY 重复执行只会改类型，不会丢数据。
ALTER TABLE `MON_Command`
    MODIFY COLUMN `Payload` VARCHAR(2000) NULL COMMENT 'JSON 载荷：protocol/frame/writes/text';

-- 直连下发开关（1 开启 / 0 只用网关拉取）
INSERT INTO `SYS_Config` (`ConfigKey`, `ConfigValue`, `ConfigName`, `Remark`, `UpdateTime`)
VALUES ('Downlink.DirectPush', '1', '允许平台直连下发',
        '1 = 平台直接连设备 TCP 下发阈值/补偿；0 = 只由现场网关来取指令', NOW())
ON DUPLICATE KEY UPDATE `ConfigKey` = `ConfigKey`;

INSERT INTO `SYS_Config` (`ConfigKey`, `ConfigValue`, `ConfigName`, `Remark`, `UpdateTime`)
VALUES ('Downlink.WriteProtect', '0', '下发前写 29 号写保护',
        '1 = 先写 0xAA55 解锁再写参数（部分三合一屏需要）；温湿度屏没有这个寄存器，默认 0', NOW())
ON DUPLICATE KEY UPDATE `ConfigKey` = `ConfigKey`;

-- 示例设备补一个占位 IP（编号 1 → 192.168.1.101），现场按实际改；
-- 真实设备请到设备管理页逐台填，别指望这条 SQL
UPDATE `MON_Device` SET `IpAddress` = CONCAT('192.168.1.10', `DeviceNo`)
WHERE `IpAddress` IS NULL AND `DeviceNo` IN ('1', '2', '3');
