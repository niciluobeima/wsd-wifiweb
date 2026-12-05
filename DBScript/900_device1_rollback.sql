-- 设备 1（示例温湿度屏-01）修改前的原值备份，可整条回滚
-- 备份时间：2026-11-25 09:0x
-- 用途：验证「编辑页保存」链路时临时改过设备名称，出问题用这条还原

UPDATE mon_device SET
  DeviceName     = '示例温湿度屏-01',
  AreaId         = 1,
  Model          = 'WSD-TH200',
  InstallAddress = '一号门入口',
  TempDown       = 5.0,
  TempUp         = 30.0,
  HumiDown       = 30.0,
  HumiUp         = 70.0,
  TempOffset     = 0.7,
  HumiOffset     = 0.0,
  OffsetApplyAt  = 1,
  Protocol       = 2,
  IpAddress      = NULL,
  Port           = 8000,
  SlaveId        = 1,
  UplinkMode     = 1,
  IntervalMinutes= 60,
  AlarmEnabled   = 1,
  Status         = 1,
  Remark         = NULL
WHERE Id = 1;
