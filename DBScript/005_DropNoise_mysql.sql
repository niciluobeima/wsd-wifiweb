-- =============================================================================
-- 005 · 去掉噪音相关字段（本项目只监控温湿度）
--
-- 背景：早期参考上位机时把"噪音上限/下限/补偿"也建进了设备表，
-- 但本项目的温湿度屏没有噪音传感器，界面上也已去掉这三项。
-- 这里把无用列删掉，避免运维看表时误以为要填。
--
-- 可重复执行：列不存在就跳过。
-- =============================================================================

USE `wsd_wifiweb`;

DROP PROCEDURE IF EXISTS `wsd_drop_column`;
DELIMITER $$
CREATE PROCEDURE `wsd_drop_column`(IN tbl VARCHAR(64), IN col VARCHAR(64))
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_schema = DATABASE() AND table_name = tbl AND column_name = col) THEN
        SET @stmt = CONCAT('ALTER TABLE `', tbl, '` DROP COLUMN `', col, '`');
        PREPARE s FROM @stmt;
        EXECUTE s;
        DEALLOCATE PREPARE s;
    END IF;
END$$
DELIMITER ;

CALL `wsd_drop_column`('MON_Device', 'NoiseUp');
CALL `wsd_drop_column`('MON_Device', 'NoiseDown');
CALL `wsd_drop_column`('MON_Device', 'NoiseOffset');

DROP PROCEDURE IF EXISTS `wsd_drop_column`;
