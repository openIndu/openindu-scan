# openIndu Scan

_面向 Windows 的厂商中立工业扫码采集与追溯平台_

[English](README.md) | 简体中文

---

![主界面](docs/images/main-workbench.png)

![数据看板](docs/images/dashboard-zh-cn.png)

## 项目概览

openIndu Scan 是面向使用一台或多台固定式扫码器生产线的开源上位机应用。它统一完成设备配置、PLC 触发的扫码周期、产品级证据留存、失败诊断和生产记录导出。

项目仍在持续完善。内置协议和设备预设说明软件支持的接入方式，不代表已覆盖所有设备型号与固件版本。投入现场使用前，请针对实际扫码器、PLC 型号及联锁逻辑完成兼容性验证。

## 面向场景与解决的问题

平台面向装配、包装、物流、检测和设备集成等扫码器品牌及产线布局会随项目变化的场景。它重点解决：

- 不同设备和项目重复开发扫码器集成
- 厂商特定的连接与触发行为侵入业务逻辑
- 扫码器显示名称变化后历史记录归属不稳定
- 产品、周期、设备和看板统计口径不一致
- 历史数据增长后全量导出占用大量内存
- 配置路径在不同安装环境中的行为不一致
- 未读码、超时、网络和 PLC 故障缺少诊断证据

## 产品定位与边界

openIndu Scan 定位为可复用的**工业扫码边缘平台**。它不是厂商调试软件，也不替代 MES。固件、光学参数和设备侧调优仍由厂商工具负责；openIndu Scan 负责流程编排、追溯、操作员工作流和可复用的集成边界。

平台以**扫码周期**为核心业务单元。一个周期关联扫码器结果、最终判定、产品 ID、操作员、模式和时间。设备记录数与周期数始终采用不同统计口径。

## 当前能力与限制

| 能力 | 状态 | 范围 |
| --- | --- | --- |
| 多扫码器周期 | 已实现 | 所有启用扫码器参与同一个周期 |
| 稳定设备归属 | 已实现 | 显示名称变化后记录仍使用不可变设备 ID |
| Cognex DataMan | 已实现协议 | 可配置 TCP/DMCC；原生 SDK 插件为可选，需本机 DataMan SDK；仍需真机验收 |
| Keyence SR 系列 | 可选 SDK 适配器源码 | 构建和部署适配器需本机从厂商获取 SR SDK；仍需真机验收 |
| HIKROBOT ID2000 | 可选 SDK 适配器源码 | 构建和部署适配器需本机从厂商获取 IDMVS MvCodeReader SDK；仍需真机验收 |
| 重复扫码 | 已实现 | 标记同一扫码器短时间重复上报；产品 ID 重复可配置为允许、告警或拒绝，并设置工位范围和回溯时间 |
| 其他扫码器 | 可扩展 | Generic TCP 与 `IScannerDriver`，不做未验证品牌声明 |
| PLC 集成 | 已实现 | 三菱 MC 3E、Modbus TCP、西门子 S7、欧姆龙 FINS/UDP 直连；经 Apache PLC4X 的 .NET 库接入 S7、Modbus TCP 和三菱 SLMP；模拟模式 |
| 记录与看板 | 已实现 | 分页、产品/设备筛选、周期统计和趋势 |
| 界面语言 | 已实现 | 管理员可在参数设置中切换中文（默认）和英文；应用窗口重建后立即生效；日志与审计记录保持中文 |
| 大数据导出 | 已实现 | SQLite 记录流式写入 UTF-8 CSV，不缓存全部结果 |
| 高并发入口 | 工程目标 | 尚无 HTTP 网关或 10 万连接认证 |

## 系统架构

当前应用采用模块化 Windows 桌面部署。设备差异封装在 `IScannerDriver` 与 `IScannerChannel` 后面；扫码引擎仅依赖这些契约，并通过数据层保存周期和设备记录。

```mermaid
flowchart LR
    accTitle: openIndu Scan 系统架构
    accDescr: 操作员界面配置扫码引擎。引擎连接 PLC 和扫码通道（含可选品牌 SDK 插件），持久化追溯数据，并安排对外同步。

    operator[操作员界面] --> engine[扫码引擎]
    plc[PLC 链路<br/>MC 3E · Modbus · S7 · FINS · PLC4X] <--> engine
    engine --> channels[扫码通道抽象]
    channels --> tcpserial[TCP 与串口通道]
    channels --> plugins[可选品牌 SDK 插件]
    tcpserial --> readers[扫码设备]
    plugins --> readers
    engine --> database[(SQLite 周期与记录)]
    database --> records[生产记录与数据看板]
    database --> export[流式 CSV 导出]
    database --> sync[Webhook 后台投递]
```

- **UI：**登录、工作台、参数、记录、看板和用户管理
- **引擎：**扫码周期编排、超时、持久化和 PLC 结果回写
- **驱动：**品牌选择、TCP 客户端/服务端与串口传输、DMCC、预设、PLC 链路和模拟设备
- **核心层：**配置迁移、稳定设备 ID、参数审计记录、SQLite 查询、CSV 导出，以及对外的 Webhook 推送

## 关键技术与性能边界

- .NET 8 Windows Forms
- 遵循可替换设备契约的驱动与通道抽象
- TCP 客户端/服务端扫码通信与 Cognex DMCC 报文
- 三菱 MC 3E、Modbus TCP、西门子 S7、欧姆龙 FINS/UDP PLC 通信，以及经 Apache PLC4X 的 .NET 库接入的 S7、Modbus TCP 和 SLMP
- SQLite WAL、周期事务、分页和流式导出
- 用于长期记录归属的不可变设备 ID

> **性能边界：**当前桌面进程是设备边缘控制器，不是已认证的 10 万 Socket 服务器。未来的北向网关必须验证有界队列、背压、幂等、零静默丢失，并公开可复现的延迟、吞吐量、CPU 和内存结果，之后 README 才能声明该能力。

## 扫码器兼容策略

兼容性分为三个等级：

1. **可配置：**通用传输层能够表达连接方式与报文分帧
2. **协议测试：**自动化测试覆盖指令、分帧、超时和未读码行为
3. **真机验证：**指定型号与固件通过有记录的真机验收矩阵

六个品牌均有 TCP/串口配置预设。KEYENCE SR、HIKROBOT IDMVS 和 Cognex 原生 SDK 适配器为可选项，需本机从相应厂商获取 SDK 文件后才能构建和部署；本仓库不包含厂商二进制。主程序和通用 TCP/串口驱动无需厂商 SDK 即可构建。适配器构建方法见 `OpenIndu.Scan.Plugins/README.zh-CN.md`，许可说明见 `OpenIndu.Scan.Plugins/THIRD-PARTY-NOTICES.md`。目前没有扫码器通过真机验收。更多说明见[扫码器 SDK 插件指南](docs/scanner-sdk-plugins.zh-CN.md)、[六家厂商 SDK 调研](docs/scanner-sdk-research.zh-CN.md)及[兼容矩阵](docs/scanner-compatibility.md)。

该策略允许平台扩展 Cognex、Keyence、Zebra、Datalogic、SICK、Honeywell、Omron 等扫码器，同时避免把未经验证的下拉框选项包装成兼容声明。

## 自动扫码流程

```mermaid
flowchart TB
    accTitle: 扫码运行模式
    accDescr: PLC 触发模式会触发扫码器并把判定回写 PLC。监听模式接收扫码器结果、保存记录，并将配置的 PLC 回写任务排队。

    mode{当前运行模式}
    mode -->|PLC 触发| trigger([PLC 请求])
    trigger --> snapshot[快照配置与操作员]
    snapshot --> scan[触发启用扫码器]
    scan --> collect[收集结果或等待超时]
    collect --> decide{存在有效产品 ID？}
    decide -->|是| ok[周期 OK]
    decide -->|否| ng[周期 NG]
    ok --> store[保存周期与设备记录]
    ng --> store
    store --> writeback([向 PLC 回写判定])
    mode -->|监听| incoming([扫码器发送结果])
    incoming --> persist[保存扫码记录]
    persist --> queue[排队执行配置的 PLC 回写]
    queue --> listenerWrite([向 PLC 写入结果])
    store --> views[刷新生产记录与数据看板]
    persist --> views
```

周期与所有设备记录在同一个事务中保存。数据库事务失败时不会推进当日序号或刷新计数。PLC 回写失败会单独记录日志，不会改写已经保存的周期判定。

## 编译与运行

### 环境要求

- Windows 10 或更高版本
- .NET 8 SDK
- 真实设备模式下能够访问配置的扫码器与 PLC 网络

```powershell
dotnet restore OpenIndu.Scan.sln
dotnet test OpenIndu.Scan.sln -c Release
dotnet run --project OpenIndu.Scan -c Release
```

## Windows 安装包

创建版本标签后，GitHub Actions 会生成自包含的 Windows x64 MSI，并发布到 [GitHub Releases](https://github.com/openIndu/openindu-scan/releases)。安装包仅为当前 Windows 用户安装，并创建桌面与开始菜单快捷方式。可在“设置 > 应用 > 已安装的应用”中卸载，或使用开始菜单里的卸载入口。数据看板需要 Microsoft Edge WebView2 Runtime；安装包不包含扫码器厂商 SDK。

默认配置使用模拟模式。启用真实设备前，需要验证 IP 地址、触发指令、报文分帧、编码、未读码文本和 PLC 回写。

主解决方案不依赖 Cognex 软件。构建并部署仓库内的 KEYENCE、海康插件可运行：

```powershell
.\OpenIndu.Scan.Plugins\deploy-scanner-sdk-plugins.ps1
```

需要包含 Cognex 插件时，再传入 `-CognexSdkRoot` 指向本机 DataMan SDK 目录。详见[插件指南](docs/scanner-sdk-plugins.zh-CN.md)。

## 首次登录与角色

用户表为空时，程序创建以下初始账号：

| 项目 | 初始值 |
| --- | --- |
| 用户名 | `admin` |
| 密码 | `123456` |
| 角色 | 管理员 |

以上凭据**仅适用于用户表为空时的首次初始化**。首次登录修改密码后，`123456` 立即失效，必须使用新密码重新登录。重启、重新编译或升级程序都不会恢复默认密码。

登录页显示当前 `records.db` 的规范化绝对路径，测试人员可据此确认是否复用了旧数据库。如果非空测试库缺少管理员，程序不会静默补建管理员或重置密码。恢复功能默认关闭：仅在可丢弃的测试环境中，启动前显式设置 `OPENINDU_SCAN_ENABLE_TEST_ADMIN_RECOVERY=1`，再在登录页使用“测试环境恢复管理员”。设置新的账号与密码、核对影响并确认后，程序先在 `<数据目录>/backups/` 创建带时间戳的一致性备份，再新增管理员，不修改任何已有账号。请保留备份并检查审计日志；恢复后移除该环境变量。回滚时关闭程序，用备份替换 `records.db`。

| 角色 | 权限 |
| --- | --- |
| 操作员 | 运行自动模式、查看状态与记录、修改自己的密码 |
| 工程师 | 操作员权限，加参数设置、手动扫码和通信测试 |
| 管理员 | 工程师权限，加用户、角色和敏感记录操作 |

未知角色值按照最低权限处理。

## 配置、记录、看板与导出

每台扫码器拥有独立的通信与协议参数，以及自动生成的稳定设备 ID。修改名称或删除配置不会改变历史记录归属。

数据库和导出目录统一规范化为绝对路径。参数窗口保存前验证两个目录；取消设置时丢弃工作副本，不改变当前生效配置。

修改数据库目录只更新下次启动使用的配置；当前已打开的数据库在退出前保持不变。迁移前应停止扫码并关闭程序，备份 `records.db`（如存在，同时备份 `-wal`/`-shm` 文件），再把数据库复制到新的绝对目录。启动后核对登录页数据库路径、用户、记录总数及一次测试查询。需要回滚时，关闭程序，恢复旧配置和备份，然后重复上述核对。缺少稳定设备 ID 的旧记录仍可查询，但显示为未归属；程序不会按可修改的扫码器名称猜测归属。

主页展示跨日期的最近 500 条扫码记录，并随新扫码实时更新；生产记录是完整历史查询入口，支持日期、产品 ID、设备筛选和分页。数据看板展示近 30 天每日扫码量与成功率、本月生产周期、每日/每小时/设备统计，以及过去一年每月的扫码总量、成功量和失败量。设备筛选在卡片和趋势中统一使用稳定设备 ID。设备重复上报和产品 ID 重复标记会保存在扫码记录中，并导出到 CSV、推送到 Webhook。

CSV 导出沿用当前记录筛选条件，从 SQLite 流式导出全部匹配行，不受当前界面分页大小限制。

## 项目目录

```text
openindu-scan/
├── .github/workflows/       # Windows 构建与测试工作流
├── docs/                    # 兼容性、SDK 调研与软件验收参考文档
│   └── images/              # README 界面截图
├── OpenIndu.Scan/
│   ├── Core/                # 配置、SQLite、日志、CSV 导出
│   ├── Drivers/             # 扫码器与 PLC 契约和实现
│   ├── Engine/              # 扫码周期编排
│   ├── UI/                  # WinForms 操作与管理界面
│   ├── lib/plc4net/         # 从源码编译的 Apache PLC4X .NET 程序集（见其中 README）
│   ├── config.json          # 复制到输出目录的运行默认值
│   └── Program.cs           # 应用组合入口
├── OpenIndu.Scan.Tests/     # 核心、引擎、TCP、DMCC、PLC、设置页与 Webhook 测试
├── OpenIndu.Scan.Plugins/   # 按品牌组织的可选 SDK 适配器源码
├── OpenIndu.Scan.sln
├── README.md                # 默认英文文档
└── README.zh-CN.md          # 中文文档
```

## 问题反馈

请通过 [GitHub Issues](https://github.com/openIndu/openindu-scan/issues) 提交缺陷和功能需求，并提供提交或版本、Windows 与 .NET 版本、扫码器型号与固件、脱敏配置、复现步骤、时间点、日志，以及预期行为与实际行为。

不要公开密码、API 密钥、生产产品 ID、内部网络结构或其他敏感数据。安全敏感问题应先私下联系 openIndu 维护者，再决定是否公开披露。

## 许可证

本项目采用 [Apache License 2.0](LICENSE)。

## 参与贡献与安全问题

开发和贡献方式见 [CONTRIBUTING.md](CONTRIBUTING.md)；安全漏洞请按 [SECURITY.md](SECURITY.md) 私下报告；版本变更见 [CHANGELOG.md](CHANGELOG.md)。
