-- =============================================================
-- 010 下线「屏量程」字段（2026-12-03）
--
-- 背景：曾经按"屏的量程也读回平台展示"做过一版，读 9~12 号寄存器。
-- 现场确认温湿度屏的固件不打算把量程映射到寄存器（0~8 就是全部对外寄存器），
-- 平台侧的量程功能已整体删除，这 4 个字段不再有任何代码读写，清掉保持表结构干净。
--
-- 可重复执行：字段不存在时直接跳过。
-- 执行：mysql -uroot -p wsd_wifiweb < 010_DropDeviceRange_mysql.sql
-- =============================================================

USE `wsd_wifiweb`;

DROP PROCEDURE IF EXISTS `wsd_drop_column`;

DELIMITER $$
CREATE PROCEDURE `wsd_drop_column`(IN p_table VARCHAR(64), IN p_column VARCHAR(64))
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.COLUMNS
               WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = p_table AND COLUMN_NAME = p_column) THEN
        SET @s = CONCAT('ALTER TABLE `', p_table, '` DROP COLUMN `', p_column, '`');
        PREPARE stmt FROM @s;
        EXECUTE stmt;
        DEALLOCATE PREPARE stmt;
    END IF;
END$$
DELIMITER ;

CALL `wsd_drop_column`('MON_Device', 'TempRangeUp');
CALL `wsd_drop_column`('MON_Device', 'TempRangeDown');
CALL `wsd_drop_column`('MON_Device', 'HumiRangeUp');
CALL `wsd_drop_column`('MON_Device', 'HumiRangeDown');

DROP PROCEDURE IF EXISTS `wsd_drop_column`;
