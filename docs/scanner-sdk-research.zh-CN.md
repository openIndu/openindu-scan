# 六家扫码器厂商 SDK 调研

调研日期：2026-12-15。本文区分“设备原生 SDK”“Windows POS/串口驱动”和“设备支持的网络/PLC 协议”。这些不是可互换的东西；SDK 的型号、运行时和许可都必须对应实际设备。

## 下载与包体分析

已从新大陆 FM600 官方下载区下载三个软件包到开发机临时目录（未放入仓库、未安装）：`%TEMP%\openindu-scanner-sdk-review`。

| 包 | 包内检查结果 | 能否作为当前项目的原生 C# SDK |
|---|---|---|
| `OPOS_Newland_Scanner.zip`（1.2.0） | 解出 MSI 并只读检查 Windows Installer 元数据；产品名 `OPOS Newland Scanner`、版本 `1.2.0`。包含 `OPOSScanner.ocx`、`OPOSScannerTest.exe`（x86/x64 测试程序）和若干厂商 DLL。它是 OPOS 服务对象安装包，不是可直接引用的 .NET SDK。 | 暂不直接使用。运行依赖 OPOS/COM 组件注册与相应运行环境；当前没有 FM600 实机，且该包没有提供本项目可直接引用的托管 SDK/API。 |
| `JPOS_Newland_Scanner.zip`（1.14.0） | 包含 JPOS JAR、Java 测试程序及 JNI DLL。 | 否；目标项目是 Windows .NET 8，不是 Java。 |
| `UFCOM_Driver.zip`（1.8.6.1） | 包含 Windows 驱动 MSI。 | 否；它是 USB/虚拟串口驱动，不是应用层 SDK。 |

用户随后提供 `user-provided KEYENCE SR SDK archive`，并确认本机安装了 DataMan。KEYENCE 压缩包确有 `SDK/x64`，其中 `Keyence.AutoID.SDK.dll` 的目标框架为 .NET Framework 4.6.1；还包含匹配的 `Communication.dll`、`VncClientControlCommon.dll` 和 `VncClientControlCommonLib.dll`。SR 示例使用 `ReaderAccessor.Connect(Action<byte[]>)` 收结果，并用 `ExecCommand("LON")` 触发。Cognex 安装目录 `locally installed Cognex DataMan software directory` 中找到 `Cognex.DataMan.SDK.PC.dll` 5.6.3.126；API 含 `DataManSystem`、`EthSystemConnector`、`ReadStringArrived`、`SetResultTypes` 和 `SendCommand`。两套插件源码现已针对 .NET 8 x64 构建，且通过隔离插件目录的加载/创建检查；尚未连接设备。

KEYENCE 官方下载确认页要求注册或登录，但本次基于用户提供的本地 SDK 压缩包进行分析，无需登录。SDK 二进制只留在用户的本机/部署目录，没有提交进仓库。Cognex 二进制来自本机已安装的 DataMan 软件，也没有复制进仓库。

思谋公开软件页可见 ViScanner Windows 软件包，但不是 SDK 下载页；命令行下载该文件时 TLS 握手失败，且没有证据证明该应用安装包包含可供第三方引用的 SDK API。海康在用户本机 IDMVS 安装包中的 Development.zip 确认含 MvCodeReaderSDK 开发包，已据此实现插件。东集 X5 公开资料暂只发现产品资料和通讯协议说明，没有 PC SDK 文件。

## 官方资料与初步结论

| 厂商 | 项目中已有型号/系列 | 官方找到的 SDK 或开发组件 | 可用性与结论 |
|---|---|---|---|
| 康耐视 Cognex | DataMan 262/262X/280 | [DataMan SDK 开发说明](https://docs.cognex.com/dmst_2541/web/EN/Comms_Prog_Manual/Content/Topics/PDF/DMCAP/DMCCApplicationDevelopment.htm)记载 PC .NET SDK 的发现、连接、事件和触发流程；本机 DataMan 26.2.0 安装目录内找到 `Cognex.DataMan.SDK.PC.dll` 5.6.3.126。 | 已实现独立 SDK 插件源码，使用 `EthSystemConnector`、`ReadStringArrived` 和 `SendCommand`。.NET 8 x64 构建与插件加载检查通过；硬件兼容和 SDK 许可仍需按具体型号验收。原有 DMCC/TCP 路径继续保留。 |
| 基恩士 KEYENCE | SR-1000、SR-X100 | [SR-X PC Sample Program](https://www.keyence.com/support/user/barcode/sr-x/program/)提供 SR SDK 8.71；用户提供的包含 `SDK/x64/Keyence.AutoID.SDK.dll`、示例及其依赖。SDK 目标框架为 .NET Framework 4.6.1。 | 已实现独立 SDK 插件源码，使用 `ReaderAccessor` 接收结果并以 `LON` 触发。当前 .NET 8 x64 插件构建与加载检查通过。SDK 未公开连接断开事件，断线恢复必须实机验证。 |
| 新大陆 Newland | NLS-FM600 | [FM600 官方产品下载区](https://www.newlandaidc.com/es/products/OEM-Fixed-Mount/FM600.html)列出 NSet、OPOS、JPOS、UFCOM Driver、USB-COM Driver；[官方软件与驱动下载中心](https://www.nlscan.com/download?means=software)目前可见 N-ScanHub Android SDK、PC 配置工具 NSet 等。 | 公开资料中暂未找到 FM600 对应的 Windows C# 原生 SDK。OPOS/JPOS 属于 POS 服务组件，UFCOM/USB-COM 是驱动/串口接入，不应称为 FM600 原生 .NET SDK。Android SDK 不适用于本项目的 Windows 桌面程序。应先按 FM600 的 Ethernet/RS-232/USB 接口使用相应通道；需要专用 API 时向新大陆索取 FM600 PC SDK、接口说明和许可。 |
| 东集 Seuic | X5 | [X5 官方支持资料页](https://www.seuic.com/en/support-materials-products-p7.html)公开 X5 产品介绍和手册；[X5 产品通信能力说明](https://www.seuic.com/en/news-product/fixed-vision-barcode-reader-selection-5-key-points-for-pcb-lines-with-seuic-x5.html)列出 TCP/UDP、TCP Client/Server、FTP、PROFINET、MELSEC、EtherNet/IP、Modbus TCP、FINS 等。 | 面向 X5 固定式读码器，公开下载区当前找到的是产品资料，没有找到公开 PC SDK 二进制/开发 API。应先按它的 TCP/串口或 PLC 协议集成。必须区分 X5 固定式读码器与东集 Android 手持终端的扫描 SDK。专用 SDK 需向东集索取。 |
| 海康机器人 HIKROBOT | ID2000 | 用户提供的 IDMVS 安装包内含 `Development\Development.zip`，其中包含 `Modules\MvCodeReaderSDK`、C# 开发指南、`MvCodeReaderSDK.Net.dll`、x64 原生运行库及多份 C# 示例。 | 已实现可选 x64 `Hikrobot.IDMVS.ScannerSdk` 插件源码：按 IP 枚举 GigE 设备、SDK 软件触发、回调读码结果。构建插件需用户从厂商获取 SDK 并放在本机目录；二进制不包含在本仓库。硬件连接、型号/固件兼容和断线恢复仍需实机验证。 |
| 思谋 SmartMore | 项目现有 “VSE” 标签；固定式读码器产品线为 ViScanner VS600/VS800P/VS1000P/VS2000 | [ViScanner 官方产品页](https://hub.smartmore.com/zh-CN/products/ViScanner)和[官方用户手册](https://cn.smartmore.com/upload/download/2026-10/6ae3faf3222f2.pdf)；手册列有网络/串口触发、TCP/PLC 通讯配置以及 SDK 通信开关。[ViMo SDK 官方页](https://hub.smartmore.com/zh-CN/products/ViMo_SDK)说明其 SDK 用于本地 AI 模型推理，支持 C++/C#/Python。 | ViScanner 有 SDK 通讯配置项，但公开网页/手册暂未定位到对应 Windows 客户端 SDK/API 包。ViMo SDK 是 AI 推理 SDK，不是扫码器控制/取码 SDK，不能拿它冒充读码接入。应向思谋索取对应 ViScanner 型号的 SDK、协议/API 文档和许可；否则使用该型号的 TCP、串口或 PLC 协议。项目的“VSE”还需确认是不是用户实际设备型号。 |

## 实施建议

1. **已有插件源码的厂商：** Cognex DataMan、KEYENCE SR、HIKROBOT IDMVS。三个插件均需用户从相应厂商取得 SDK 并放在本机目录；SDK 二进制不包含在本仓库。所有 SDK 使用与分发均须遵守对应厂商许可；型号、固件和断线恢复仍需实机验证。
2. **可先用公开接口接入的厂商：** Newland FM600、Seuic X5、SmartMore ViScanner。海康 ID2000 的 IDMVS SDK 插件已经按本机包接入；仍需有对应型号设备做实机验证。用 TCP/串口/设备支持的 PLC 协议并不代表 SDK 已完成，但通常是当前可取得资料下最直接的扫码数据通道。
3. 对尚未公开或无法匿名取得 PC SDK 的厂商，向厂家或代理商索取：准确型号与固件对应的 Windows SDK 二进制、C#/C++ 示例、API/协议手册、x64 与 .NET 兼容说明、许可/再分发条款、模拟器或测试设备。
4. 原生 SDK 插件源码已用于 Cognex 和 KEYENCE；其他品牌仍不应在取得对应 SDK 前宣称原生适配。逐家实机验证连接/断开、触发、正常码、无读码、超时、连续读、断线恢复和退出释放。

## 为什么此前没有直接提交六个原生驱动

此前项目里“六品牌”确实只有品牌模板/通用 TCP 能力，没有原生 SDK 插件。本次基于 KEYENCE、HIKROBOT IDMVS 和已安装的 Cognex SDK 包增加三家插件源码，并验证构建及插件加载。Newland、Seuic、SmartMore 仍需取得确切型号对应的 SDK、许可或协议材料，不能把品牌模板误称为原生 SDK。
