-- =============================================================
-- 012 设备档案"待下发"标记（2026-12-03）
--
-- 背景：把"保存"和"下发到屏"拆开后出现一个问题——
--   在编辑页把补偿改成 1.5 保存了、但没点「下发到屏」，屏上还是 0；
--   回读同步按"以设备为准"把刚改的 1.5 冲回 0，用户看到的就是"改了又变回去"。
--
-- 解法：档案一旦改过参数就置 ParamsDirty=1，成功下发到屏后置 0；
--   同步时看到 1 就跳过（档案还没落到屏上，不能拿屏上的旧值反推）。
--   用显式标记而不是比较时间戳：从没下发过的设备没有下发记录可比，时间判据会失效。
--
-- 可重复执行。
-- =============================================================

USE `wsd_wifiweb`;

DROP PROCEDURE IF EXISTS `wsd_add_column_if_absent`;

DELIMITER $$
CREATE PROCEDURE `wsd_add_column_if_absent`(IN p_table VARCHAR(64), IN p_column VARCHAR(64), IN p_ddl VARCHAR(200))
BEGIN
    IF NOT EXISTS (SELECT 1 FROM information_schema.COLUMNS
                   WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = p_table AND COLUMN_NAME = p_column) THEN
        SET @s = CONCAT('ALTER TABLE `', p_table, '` ADD COLUMN `', p_column, '` ', p_ddl);
        PREPARE stmt FROM @s; EXECUTE stmt; DEALLOCATE PREPARE stmt;
    END IF;
END$$
DELIMITER ;

CALL `wsd_add_column_if_absent`('MON_Device', 'ParamsDirty',
     'TINYINT NOT NULL DEFAULT 0 COMMENT ''1=档案改过但还没成功下发到屏''');

DROP PROCEDURE IF EXISTS `wsd_add_column_if_absent`;
