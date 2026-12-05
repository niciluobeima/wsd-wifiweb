# 温湿度屏在线监控平台（wsd-wifiweb）

车间/库房温湿度屏的集中监控系统：平台负责
**实时看板、上下限与补偿值下发到屏、历史查询与 Excel 导出**。
报警是屏幕自己的事（按收到的阈值就地声光），平台不参与判定，只把超限情况记进历史备查。

B/S 架构，装在服务器上，**内网任意电脑用浏览器打开即可**，不需要装任何客户端。

---

## 一、这套系统覆盖了什么

| 序号 | 需求 | 对应实现 | 详细说明 |
|---|---|---|---|
| 2 | 上下限在平台设置，超限自动声光报警并通知改善 | 设备编辑页填上下限与补偿 → **点「下发到屏」**写进屏幕（Modbus 2~7 号寄存器）并读回校验；屏幕按阈值自己判断、自己声光。保存只改平台档案，不下发 | [docs/需求验收对照表.md](docs/需求验收对照表.md) |
| 3 | 屏幕自带调校（= 补偿值），平台要能下发补偿值 | 设备编辑页「监测指标」表格里填补偿值 → 点「下发到屏」写入屏幕补偿寄存器（Modbus 4/7 号），并记入操作日志 | 同上 |
| 4 | 监控频率自定义、≥1H 一次、永久保存、按机台+日期导出 Excel、密度 ≤1H | 采集间隔 1~60 分钟（库层 CHECK 约束 + 程序双重限制）；平台按该间隔轮询 DR164 读数据，屏能主动上报的也可直接 POST；历史表不清理；导出为双页签 Excel | 同上 |
| 5 | 设备连接 ≥100 台 | 实测 100 台一次上报（200 个数据点）耗时 129 ms；设备列表分页、看板网格自适应 | 同上 |
| 6 | B/S，内网浏览器访问 | 单个 IIS 站点，不依赖客户端；服务端无 Windows 服务、无后台守护进程 | 同上 |

> 设备「能测哪些指标、阈值与补偿多少」做成了可配置：**设备型号 → 可测指标 → 设备各自的阈值**三层，
> 换型号自动换指标行；指标字典里带 Modbus 寄存器地址，以后加指标不用改表结构。
> 见「设备型号」页与 [docs/需求验收对照表.md](docs/需求验收对照表.md) 的附录。

---

## 二、目录结构

```
wsd-wifiweb/
├── Wsd.sln                      解决方案（6 个项目，VS 直接打开）
├── Wsd.Common/                  公共：口令散列、日志、JSON、常量
├── Wsd.Common.DtoModel/         查询条件与视图模型
├── Wsd.Domain/                  EF6 实体（15 张表）
├── Wsd.Infrastructure/          EF6 上下文 + 仓储（原生 SQL 跑聚合）
├── Wsd.AppService/              业务服务：接入/轮询/下发/导出/型号/系统
│   └── Protocol/                下发协议：AA55 帧、Modbus 帧、校验、TCP 收发
├── Wsd.Web/                     ★ 站点（.NET Framework 4.8 + MVC5 + Bootstrap）
│   ├── Content/swagger/         Swagger UI 静态资源 + openapi.json（接口文档）
├── DBScript/                    MySQL 建库、初始化、升级脚本（001~007）
├── docs/                        部署手册、硬件对接、验收对照表
├── tools/                       上报模拟器、业务自测、视图语法检查
└── packages/                    NuGet 依赖（已内置，离线可编译）
```

只有 `Wsd.Web` 需要部署到 IIS；其余都是它引用的类库。

---

## 三、技术栈

| 部分 | 技术 |
|---|---|
| 站点 | .NET Framework 4.8 / ASP.NET MVC 5.2.7 / Razor |
| 数据访问 | Entity Framework 6.4.4 + MySql.Data 8.0.33（聚合查询用原生 SQL） |
| 数据库 | MySQL 8.0（库名 `wsd_wifiweb`） |
| 前端 | Bootstrap 5.3 + Bootstrap Icons + Chart.js（全部本地化，内网可用） |
| Excel | NPOI 2.5.6 |
| 登录 | PBKDF2 口令散列 + HMAC 签名 Cookie（不依赖 machineKey，应用池回收不掉线） |

---

## 四、五分钟跑起来（开发机）

### 1. 建库

```bash
mysql -uroot -p < DBScript/001_schema_mysql.sql
mysql -uroot -p < DBScript/002_seed_mysql.sql
```

脚本可重复执行，不会重复建表/重复插数据。

已经跑过 001/002 的库，升级到支持双协议下发只需补一个脚本：

```bash
mysql -uroot -p < DBScript/003_DeviceProtocol_mysql.sql
```

### 2. 改连接串

`Wsd.Web/Web.config`：

```xml
<add name="WsdDb"
     connectionString="Server=localhost;Port=3306;Database=wsd_wifiweb;Uid=root;Pwd=你的密码;CharSet=utf8mb4;SslMode=none;AllowUserVariables=True;AllowPublicKeyRetrieval=True"
     providerName="MySql.Data.MySqlClient" />
```

### 3. 启动

VS 打开 `Wsd.sln` → 右键 `Wsd.Web` 设为启动项目 → F5（默认地址 `http://localhost:8090/`）。

**admin / admin123** 登录，第一次登录后请到右上角「修改密码」。

> 开发机不用装 IIS，F5 用 VS 自带的 IIS Express，关掉 VS 就停，不会动系统 IIS 里已有的站点。

### 4. 造点数据看效果

```bash
# 模拟 3 台设备、每 5 秒一包，其中每 3 台有 1 台超温（触发报警）
python tools/simulate_report.py --devices 3 --interval 5 --alarm-every 3
```

或者直接一条 curl：

```bash
curl -X POST http://localhost:8090/BoxData -H "Content-Type: application/json" \
  -d '[{"BN":"1","DT":"3","V":35.5},{"BN":"1","DT":"4","V":58.0}]'
```

返回 `0x00` 即成功，看板 1 号设备立刻变成 35.5 并标红。

---

## 五、接口在哪里、要不要单独部署

**不用单独部署**。硬件/网关用的 HTTP 接口就挂在同一个 IIS 站点下：

| 接口 | 地址 | 用途 |
|---|---|---|
| 上报 | `POST /BoxData` | 设备/网关送温湿度数据；加 `?fmt=json` 时响应体顺带待下发指令 |
| 取指令 | `GET /api/Command/Cmd?bn=1` | 单条取件（只上报不回读响应体的模块用） |
| 回执 | `POST /api/Command/Ack` | 设备回报执行结果 |
| 自检 | `GET /api/Ping` | 确认服务活着 |

> 早期还有 `GET /api/Command/Pending`（批量取）和 `GET /api/Device/Config`（拉参数）两个接口，
> 与上面的 `Cmd` 功能重叠，已删除——取指令只保留一条路。

> 页面上的动作走的是同一站点的内部 POST，例如 `POST /Device/Save`（设备档案 + 阈值 + 补偿）、
> `POST /DeviceModel/Save`（设备型号与可测指标）。
> 设备管理页的批量操作用 `POST /Device/BatchPush`（批量入队下发）与 `POST /Device/BatchSetStatus`（批量启停）。
> 这些接口需要登录票据（Cookie `WsdTicket`），联调时先 `POST /Account/Login` 再带 Cookie 发请求。

**在线调试文档（Swagger UI）：`http://服务器IP:8090/swagger`**

- 官方 swagger-ui 5.x 静态资源，已放进 `Content/swagger`，内网无外网也能打开
- 页面上的 **Try it out** 直接打本机接口，改完参数点一下就能验证
- 匿名可访问（接口本身是匿名的），适合直接发给固件/网关同事

> 为什么不拆成一个独立的 API 站点：接口和业务共用同一套服务层与数据库，
> 拆开要额外维护第二个站点、第二套发布流程，且 .NET Framework 版 WebAPI 还得再引一套 HTTP 管道。
> 现在的做法是"一个站点、一个端口、一个应用池"，部署和维护都少一半。
> 真要从架构上隔离（比如 API 要给外网调用），再单独拆也不影响现有代码。

## 六、部署到现场服务器

完整步骤见 **[docs/部署手册.md](docs/部署手册.md)**，要点：

1. 服务器装 .NET Framework 4.8 + IIS + MySQL 8
2. 建库（两个 SQL 脚本）
3. VS 发布 `Wsd.Web`（Release）到 `D:\wsdweb`
4. IIS 建站点，端口 8090（或任意空闲端口），应用程序池选「无托管代码」
5. 给 `IUSR` / `IIS_IUSRS` 读取权限，`App_Data` 给修改权限（**漏了这步会全站 404 或日志写不进去**）
6. 防火墙放行端口；客户端用 `http://服务器IP:8090/` 访问

---

## 七、默认账号与端口

| 项目 | 值 | 说明 |
|---|---|---|
| 账号 | `admin` / `admin123` | 上线前必须改 |
| 角色 | 超级管理员 / 值班员 / 查看者 | 系统设置仅管理员可见 |
| 站点端口 | 8090 | 在 IIS 里改；`Wsd.Web.csproj` 的 `IISUrl` 只影响 F5 |
| MySQL | 3306 / 库 `wsd_wifiweb` | |

---

## 八、硬件怎么接

- 上报：`POST /BoxData`，报文 `[{"BN":"1","DT":"3","V":25.3},{"BN":"1","DT":"4","V":53.3}]`，返回文本 `0x00` / `0xFF`
- **现场拓扑**：温湿度屏（RS-485）→ **USR-DR164**（WiFi 转串口）→ 平台；一块 DR164 带一条 485 总线，可挂多台屏
- **数据来源二选一**（设备页里选）：平台轮询（有线网口推荐，模块当 Modbus 网关）或 屏主动上报（模块当 HTTP 客户端）
- **下发是独立动作**：设备列表 / 编辑页的「下发到屏」，写入并读回校验；保存不会动设备
- 下发有两条通道，共用同一份指令表（`MON_Command`）：
  - **平台直连**（设备是 Modbus TCP 从站时）：服务器连设备 TCP（502/8000）写寄存器
  - **上报捎带**（设备 HTTP 上报时）：设备 `POST /BoxData?fmt=json`，响应体里带回指令 `i/t/v/x`，
    执行完 `POST /api/Command/Ack`；只上报不回读响应体的模块可改用 `GET /api/Command/Cmd?bn=1`
- 协议：**Modbus**（写温度/湿度 6 个寄存器 2~7，读当前值用 0/1 号）；
  代码里还留着 AA55 私有帧协议，界面上已不提供，现场不用
- 单位统一 0.1（25.3℃ → 253），负值按 int16 补码

全部细节（含字节级协议表与在线调试）：**[docs/硬件对接说明.md](docs/硬件对接说明.md)**

---

## 九、常见问题

**页面全站 404，静态文件也 404**
目录权限没给。IIS 匿名账号（IUSR）没有 `D:\wsdweb` 的读取权限，IIS 会返回 404.0。
在目录「安全」里加 `IUSR` 和 `IIS_IUSRS` 读取权限即可。

**页面报「未能加载文件或程序集 System.Threading.Tasks.Extensions」**
bin 目录缺 MySQL Provider 的传递依赖。本项目已在 `Wsd.Web.csproj` 里显式引用，
用 VS 重新生成即可；手工拷贝 dll 时注意别漏。

**实时数据一直显示离线**
检查上报是否真的进来了：`App_Data/logs/当天.log` 里有记录；或把「离线判定」调大到
上报周期的 3 倍。默认 15 分钟。

**下发记录一直「待下发」**
设备没配 IP，或「参数配置 → 允许平台直连下发」被关掉了。填上 IP 后点「立即下发」即可；
连不上时回执里会写原因（超时 / 拒绝 / 回包校验失败）。

**导出的 Excel 是空的**
导出按当前筛选条件走，确认日期范围选对了；单次上限 20 万行（可在参数配置里调）。

---

## 十、开发自测

```bash
# 业务层 164 项断言（直连 MySQL，覆盖上报/轮询采集/超限留痕/补偿下发与读回/协议字节级/导出/型号指标/100 台并发）
dotnet build tools/SelfTest/Wsd.SelfTest.csproj
tools/SelfTest/bin/Debug/net48/Wsd.SelfTest.exe

# 24 个 Razor 视图语法检查
dotnet build tools/RazorCheck/Wsd.RazorCheck.csproj
tools/RazorCheck/bin/Debug/net48/Wsd.RazorCheck.exe
```

> 自测会往库里写测试数据（编号 `9` 开头的设备 + 设备 1 的历史），
> 跑之前会先清掉上一轮，交付前已清空，见 `docs/需求验收对照表.md` 最后一步。
