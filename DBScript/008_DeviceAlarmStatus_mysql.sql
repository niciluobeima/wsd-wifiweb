-- =============================================================================
-- 008 · 屏端报警状态（读 8 号寄存器）
--
-- 现场温湿度屏的第 8 号保持寄存器是「报警状态」：
--   1 = 屏上的报警功能开着（超限时会驱动 P4.7 声光输出）
--   0 = 关掉
-- 平台把它读回来存到实时表，页面上就能看到"这块屏到底开没开报警"，
-- 不用跑到现场按屏幕上的按键确认。
--
-- 与平台自己的超限判定（TempAlarm/HumiAlarm）分开存：
--   一个是屏的状态，一个是平台的判定，混在一起以后说不清责任。
--
-- 可重复执行。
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

CALL `wsd_add_column`('MON_RealTime', 'DeviceAlarmStatus',
    '`DeviceAlarmStatus` INT NULL COMMENT ''屏端报警状态（读 8 号寄存器：1 开 / 0 关 / NULL 未读到）'' AFTER `HumiAlarm`');

DROP PROCEDURE IF EXISTS `wsd_add_column`;
