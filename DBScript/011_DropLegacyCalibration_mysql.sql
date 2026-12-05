-- =============================================================
-- 011 清掉三个已经没人读写的字段/表（2026-12-03）
--
-- 背景：这一轮把"没人用"的东西从代码里删掉了，数据库里的对应物也一起收尾。
--   1) MON_Calibration        —— 调校（补偿）独立页早删了，补偿值现在在设备编辑页里填，这张表 0 行
--   2) MON_Device.OffsetApplyAt —— 曾经用来选"补偿在设备端加还是平台端加"，
--      固件自己就加了补偿，平台固定不再补算，字段只剩写入没有读取
--   3) MON_RealTime.DeviceAlarmStatus —— 曾经读屏的 8 号寄存器回显报警开关，
--      实测固件没把 8 号绑定到任何变量（写进去只是存到空寄存器），功能已整体下线
--
-- 可重复执行：表/列不存在时直接跳过。
-- 执行：mysql -uroot -p wsd_wifiweb < 011_DropLegacyCalibration_mysql.sql
-- =============================================================

USE `wsd_wifiweb`;

DROP PROCEDURE IF EXISTS `wsd_drop_column_if_exists`;
DROP PROCEDURE IF EXISTS `wsd_drop_table_if_exists`;

DELIMITER $$
CREATE PROCEDURE `wsd_drop_column_if_exists`(IN p_table VARCHAR(64), IN p_column VARCHAR(64))
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.COLUMNS
               WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = p_table AND COLUMN_NAME = p_column) THEN
        SET @s = CONCAT('ALTER TABLE `', p_table, '` DROP COLUMN `', p_column, '`');
        PREPARE stmt FROM @s; EXECUTE stmt; DEALLOCATE PREPARE stmt;
    END IF;
END$$

CREATE PROCEDURE `wsd_drop_table_if_exists`(IN p_table VARCHAR(64))
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.TABLES
               WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = p_table) THEN
        SET @s = CONCAT('DROP TABLE `', p_table, '`');
        PREPARE stmt FROM @s; EXECUTE stmt; DEALLOCATE PREPARE stmt;
    END IF;
END$$
DELIMITER ;

-- 1) 调校表：先确认没有数据再删（有数据会保留，避免误删历史）
SET @cal_rows := 0;
SELECT COUNT(*) INTO @cal_rows FROM `MON_Calibration`;
CALL `wsd_drop_table_if_exists`(IF(@cal_rows = 0, 'MON_Calibration', '__keep_calibration__'));

-- 2) 补偿生效位置
CALL `wsd_drop_column_if_exists`('MON_Device', 'OffsetApplyAt');

-- 3) 屏端报警状态
CALL `wsd_drop_column_if_exists`('MON_RealTime', 'DeviceAlarmStatus');

DROP PROCEDURE IF EXISTS `wsd_drop_column_if_exists`;
DROP PROCEDURE IF EXISTS `wsd_drop_table_if_exists`;
