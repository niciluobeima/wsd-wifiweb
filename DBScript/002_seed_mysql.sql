-- =============================================================================
-- 温湿度屏在线监控系统 · 初始化数据（MySQL 8.0）
--
-- 在 001_schema_mysql.sql 之后执行，可重复执行（用 INSERT ... ON DUPLICATE KEY 或先判断）。
--
-- 默认账号：admin / admin123        ← 上线前必须改
-- =============================================================================

USE `wsd_wifiweb`;

-- -----------------------------------------------------------------------------
-- 1. 默认管理员（admin / admin123）
--    口令为 PBKDF2-SHA1 十万次迭代 + 独立盐值，库里看不到明文
-- -----------------------------------------------------------------------------
INSERT INTO `SYS_User`
  (`UserName`, `PasswordHash`, `PasswordSalt`, `RealName`, `Role`, `Status`, `CreateTime`, `Remark`)
VALUES
  ('admin',
   'oHF5zSuivbW7iNDmECp59tvaH6WcVnLX8myvUXHHBz0=',
   'WFdGV/L8y740RTQSBC2b3w==',
   '系统管理员', 'Admin', 1, NOW(),
   '初始管理员，首次登录后请修改密码')
ON DUPLICATE KEY UPDATE `UserName` = `UserName`;

-- -----------------------------------------------------------------------------
-- 2. 参数配置
--    Collect.DefaultIntervalMinutes 最大 60，从参数层面保证「数据密度 ≤1H」
-- -----------------------------------------------------------------------------
INSERT INTO `SYS_Config` (`ConfigKey`, `ConfigValue`, `ConfigName`, `Remark`, `UpdateTime`) VALUES
  ('System.Name',                       '温湿度在线监控平台', '平台名称',         '显示在浏览器标题与侧边栏', NOW()),
  ('Collect.DefaultIntervalMinutes',    '60',                 '默认采集间隔(分钟)', '新建设备默认值，范围 1~60', NOW()),
  ('Collect.OfflineMinutes',            '15',                 '离线判定(分钟)',    '超过该时间没收到数据即判离线', NOW()),
  ('Collect.AutoRegisterDevice',        '1',                  '自动登记新设备',    '1 未知编号自动建档，0 直接丢弃', NOW()),
  ('Alarm.SuppressMinutes',             '10',                 '报警抑制(分钟)',    '同一报警在窗口内反复触发只记一条', NOW()),
  ('Alarm.SoundEnabled',                '1',                  '报警提示音',        '1 开启 0 关闭', NOW()),
  ('Export.MaxRows',                    '200000',             '导出最大行数',      '单次导出行数上限，防止内存打满', NOW())
ON DUPLICATE KEY UPDATE `ConfigKey` = `ConfigKey`;

-- -----------------------------------------------------------------------------
-- 3. 示例区域
-- -----------------------------------------------------------------------------
INSERT INTO `MON_Area` (`AreaName`, `Sort`, `Remark`, `CreateTime`)
SELECT '一车间', 1, '示例区域，可按现场实际改名', NOW()
WHERE NOT EXISTS (SELECT 1 FROM `MON_Area` WHERE `AreaName` = '一车间');

INSERT INTO `MON_Area` (`AreaName`, `Sort`, `Remark`, `CreateTime`)
SELECT '二车间', 2, '示例区域', NOW()
WHERE NOT EXISTS (SELECT 1 FROM `MON_Area` WHERE `AreaName` = '二车间');

INSERT INTO `MON_Area` (`AreaName`, `Sort`, `Remark`, `CreateTime`)
SELECT '成品仓库', 3, '示例区域', NOW()
WHERE NOT EXISTS (SELECT 1 FROM `MON_Area` WHERE `AreaName` = '成品仓库');

-- -----------------------------------------------------------------------------
-- 4. 示例设备（3 台，编号 1~3）
--    交付时可直接在「设备管理」里删除，或执行 099_clean_demo.sql
--    协议统一给 2（Modbus TCP）：现场用 DR164 + 485，平台界面也只提供 TCP/RTU；
--    AA55 私有帧是历史协议，代码仍兼容，但不再作为默认。
-- -----------------------------------------------------------------------------
INSERT INTO `MON_Device`
  (`DeviceNo`, `DeviceName`, `AreaId`, `Model`, `InstallAddress`,
   `TempUp`, `TempDown`, `HumiUp`, `HumiDown`,
   `TempOffset`, `HumiOffset`, `OffsetApplyAt`, `IntervalMinutes`, `AlarmEnabled`, `Status`,
   `Protocol`, `IpAddress`, `Port`, `SlaveId`,
   `CreateTime`, `Remark`)
SELECT '1', '示例温湿度屏-01', (SELECT `Id` FROM `MON_Area` WHERE `AreaName` = '一车间' LIMIT 1),
       'WSD-TH200', '一号门入口', 30.0, 5.0, 70.0, 30.0, 0, 0, 1, 60, 1, 1, 2, '192.168.1.101', 8000, 1, NOW(), '示例设备，可删除'
WHERE NOT EXISTS (SELECT 1 FROM `MON_Device` WHERE `DeviceNo` = '1');

INSERT INTO `MON_Device`
  (`DeviceNo`, `DeviceName`, `AreaId`, `Model`, `InstallAddress`,
   `TempUp`, `TempDown`, `HumiUp`, `HumiDown`,
   `TempOffset`, `HumiOffset`, `OffsetApplyAt`, `IntervalMinutes`, `AlarmEnabled`, `Status`,
   `Protocol`, `IpAddress`, `Port`, `SlaveId`,
   `CreateTime`, `Remark`)
SELECT '2', '示例温湿度屏-02', (SELECT `Id` FROM `MON_Area` WHERE `AreaName` = '一车间' LIMIT 1),
       'WSD-TH200', '二号门入口', 30.0, 5.0, 70.0, 30.0, 0, 0, 1, 60, 1, 1, 2, '192.168.1.102', 8000, 2, NOW(), '示例设备，可删除'
WHERE NOT EXISTS (SELECT 1 FROM `MON_Device` WHERE `DeviceNo` = '2');

INSERT INTO `MON_Device`
  (`DeviceNo`, `DeviceName`, `AreaId`, `Model`, `InstallAddress`,
   `TempUp`, `TempDown`, `HumiUp`, `HumiDown`,
   `TempOffset`, `HumiOffset`, `OffsetApplyAt`, `IntervalMinutes`, `AlarmEnabled`, `Status`,
   `Protocol`, `IpAddress`, `Port`, `SlaveId`,
   `CreateTime`, `Remark`)
SELECT '3', '示例温湿度屏-03', (SELECT `Id` FROM `MON_Area` WHERE `AreaName` = '成品仓库' LIMIT 1),
       'WSD-TH200', '仓库北侧', 25.0, 2.0, 65.0, 35.0, 0, 0, 1, 60, 1, 1, 2, '192.168.1.103', 8000, 3, NOW(), '示例设备，可删除'
WHERE NOT EXISTS (SELECT 1 FROM `MON_Device` WHERE `DeviceNo` = '3');
