-- =============================================================================
-- 009 · 设备量程（读 9~12 号寄存器）
--
-- 【已废弃 · 2026-12-03】现场确认固件不做 9~12 号寄存器，平台只看报警上下限与补偿值。
-- 本脚本加的 4 个字段已由 010_DropDeviceRange_mysql.sql 删除。
-- 保留此文件仅为记录当时的判断过程，新环境按 001→010 顺序执行即可（加完随即删掉）。
--
-- 现场屏除了"报警上下限"，自身还有一组"量程"：屏幕能显示/测量的范围
-- （固件 Pin.h：温度默认 -200~600 即 -20.0~60.0℃，湿度 0~999 即 0~99.9%RH）。
-- 量程在屏上可用按键/红外设置，但原来没有映射到 Modbus 寄存器，平台读不到。
--
-- 本次约定（8 号已被报警状态占用）：
--   9  温度量程上限   10 温度量程下限   11 湿度量程上限   12 湿度量程下限
-- 单位同其他寄存器：0.1，int16 有符号（温度下限可能为负）。
--
-- 平台只"读回来显示"，不下发量程——量程决定屏幕怎么显示，改错会让屏显示异常，
-- 现场仍以屏幕按键设置为准。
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

CALL `wsd_add_column`('MON_Device', 'TempRangeUp',
    '`TempRangeUp` DECIMAL(10,1) NULL COMMENT ''温度量程上限（读 9 号，0.1℃）'' AFTER `HumiOffset`');

CALL `wsd_add_column`('MON_Device', 'TempRangeDown',
    '`TempRangeDown` DECIMAL(10,1) NULL COMMENT ''温度量程下限（读 10 号，0.1℃）'' AFTER `TempRangeUp`');

CALL `wsd_add_column`('MON_Device', 'HumiRangeUp',
    '`HumiRangeUp` DECIMAL(10,1) NULL COMMENT ''湿度量程上限（读 11 号，0.1%RH）'' AFTER `TempRangeDown`');

CALL `wsd_add_column`('MON_Device', 'HumiRangeDown',
    '`HumiRangeDown` DECIMAL(10,1) NULL COMMENT ''湿度量程下限（读 12 号，0.1%RH）'' AFTER `HumiRangeUp`');

DROP PROCEDURE IF EXISTS `wsd_add_column`;
