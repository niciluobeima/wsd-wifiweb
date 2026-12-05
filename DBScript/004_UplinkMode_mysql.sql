-- =============================================================================
-- 004 · 数据来源（屏主动上报 / 平台轮询）
--
-- 背景：现场用 USR-DR164（WiFi 转 485）把温湿度屏接入网络。
-- DR164 只有一路 Socket，不可能同时"HTTP 上报给平台"又"等平台连进来下发"，
-- 所以每台设备要明确数据怎么上来：
--
--   UplinkMode = 1  屏主动上报：屏/DR164 把 JSON POST 到 /BoxData（原有方式）
--   UplinkMode = 2  平台轮询：平台按采集间隔连 DR164 读 10/11 号寄存器
--   UplinkMode = 3  两者都开：谁先到算谁（固件两种都支持时用）
--
-- 轮询型设备必须配 IP；脚本可重复执行。
-- =============================================================================

USE `wsd_wifiweb`;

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

CALL `wsd_add_column`('MON_Device', 'UplinkMode',
    '`UplinkMode` INT NOT NULL DEFAULT 1 COMMENT ''1 屏主动上报 2 平台轮询 3 两者'' AFTER `SlaveId`');

DROP PROCEDURE IF EXISTS `wsd_add_column`;

-- 本项目走 Modbus：把历史遗留的 AA55(1) 示例设备统一成 Modbus TCP(2)
UPDATE `MON_Device` SET `Protocol` = 2 WHERE `Protocol` = 1 AND `DeviceNo` IN ('1', '2', '3');

-- 示例设备保持"屏主动上报"（UplinkMode 默认 1），
-- 这样不接硬件时也能用 tools/simulate_report.py 看到数据；
-- 现场真机接入后，到设备管理页把数据来源改成"平台轮询"即可。
