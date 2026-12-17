# 扫码器原生 SDK 插件

## 当前支持边界

IDMVS 5.2 开发包包含独立的 MvCodeReaderSDK（不要与 MVS 相机 SDK 混淆）。KEYENCE SR、HIKROBOT MvCodeReader 和 Cognex DataMan 插件源码均可选构建，但厂商 SDK 二进制不包含在本仓库中；需由开发者从厂商获取并放入本机 SDK 目录。具体路径和构建方法见 [`OpenIndu.Scan.Plugins/README.zh-CN.md`](../OpenIndu.Scan.Plugins/README.zh-CN.md)，许可说明见 `OpenIndu.Scan.Plugins/THIRD-PARTY-NOTICES.md`。HIKROBOT ID2000 插件使用 GigE 枚举匹配配置 IP、SDK 软件触发和图像结果回调。软件构建和插件加载不代表实机兼容性已验收。

TCP/串口连接由应用的通用通道实现；Cognex 的 DMCC 路径仍可独立工作。项目包含 Cognex DataMan、KEYENCE SR 与 HIKROBOT IDMVS 三个原生 SDK 插件源码。构建原生插件时，需要本机提供对应 SDK；不提供 SDK 时，主程序仍可使用通用 TCP/串口通道。

插件宿主可按设备系列、SDK 版本、CPU 架构和许可分别加载厂商适配。三个插件均已用本机 SDK 构建，并在不连接硬件的加载检查中发现且创建成功；硬件通讯尚未验收。Newland、Seuic、SmartMore 暂未添加原生 SDK 插件。

## 安装插件

将插件输出及其依赖放在应用目录下独立的子目录。主插件程序集名称以 `.ScannerSdk.dll` 结尾，插件 `.deps.json`、厂商托管 DLL 和原生 DLL 留在同一子目录，避免不同厂商的依赖版本互相覆盖。

```text
openIndu Scan/
  plugins/scanners/
    cognex/
      Cognex.DataMan.ScannerSdk.dll
      Cognex.DataMan.ScannerSdk.deps.json
      Cognex.DataMan.SDK.PC.dll
      ...厂商 SDK 依赖...
    keyence/
      Keyence.ScannerSdk.dll
      Keyence.ScannerSdk.deps.json
      Keyence.AutoID.SDK.dll
      Communication.dll
      VncClientControlCommon.dll
      VncClientControlCommonLib.dll
    hikrobot/
      Hikrobot.IDMVS.ScannerSdk.dll
      Hikrobot.IDMVS.ScannerSdk.deps.json
      MvCodeReaderSDK.Net.dll
      native/
        ... IDMVS x64 原生 SDK 依赖...
```

应用启动时扫描该目录，加载实现 `OpenIndu.Scan.Drivers.IScannerSdkPlugin` 的具体类型。插件 API 主版本当前为 `1`。加载成功后，参数设置的品牌、型号和传输方式中会出现对应 SDK 项；选择“厂商 SDK”后，扫码引擎使用插件提供的 `IScannerChannel`。TCP 和串口配置不依赖插件。

插件项目面向 `net8.0-windows` 构建，并引用应用的 `OpenIndu.Scan` 程序集以实现插件接口及通道契约。SDK 含原生组件时，位数须与应用进程一致；当前 KEYENCE 和 HIKROBOT 插件使用各自 SDK 包内 x64 文件。不要把厂商 DLL 直接复制到应用根目录。

## 插件契约

```csharp
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;

public sealed class AcmeScannerSdkPlugin : IScannerSdkPlugin
{
    public string PluginId => "acme.fixed-reader"; // 稳定且全局唯一，保存在 config.json
    public string DisplayName => "Acme Fixed Reader SDK";
    public string Brand => "Acme";
    public int ApiMajorVersion => ScannerSdkPlugins.ApiMajorVersion;
    public IReadOnlyList<string> Models => ["Model-A"];

    public void ApplyDefaults(ScannerChannelConfig config)
    {
        config.Brand = Brand;
        config.Model = Models[0];
        config.Transport = "Sdk";
        config.Mode = "Passive";
    }

    public IScannerChannel CreateChannel(ScannerChannelConfig config) => new AcmeScannerChannel(config);
}
```

`IScannerChannel` 由插件负责完整实现：

- `Start` 建立连接或开始监听，并按设备能力执行断线重连。
- `Stop` 可重复调用，取消重连与读取任务，释放 SDK session、socket、串口和原生句柄。
- `ConnectionChanged` 在连接状态改变时通知宿主，不能只在启动时无条件报告连接成功。
- `TriggerRead` 按当前设备模式发送一次读码请求；被动模式不应伪造读码结果。
- `ResultReceived` 对每次读码只发出一次结果，填写 `Channel`、`Barcode`、`RawFrame` 和采集时间。未读码应作为空条码结果或由对应工位超时处理，不能填造条码。
- 回调不得阻塞厂商 SDK 线程；关闭期间到达的迟到回调应忽略。

应用配置只保存 `SdkPluginId`，不会保存 SDK 对象或敏感会话状态。连接凭据应由插件从安全配置源读取，不能写入日志。只安装来源可信的插件，因为宿主会在本地进程内加载并执行插件代码。

## 接入与验收步骤

1. KEYENCE、HIKROBOT 和 Cognex 插件都需要从各自厂商取得的本机 SDK 文件；可通过项目属性或部署脚本传入 SDK 路径。厂商 SDK 许可和部署条款由使用者负责遵守。
2. 使用 `OpenIndu.Scan.Plugins/deploy-scanner-sdk-plugins.ps1` 构建并部署 KEYENCE、HIKROBOT 插件；Cognex 在提供本地 SDK 路径时一并构建。其他型号/品牌另行确认 SDK API、型号兼容和许可后再扩展。
3. 在设置页选择品牌、SDK 驱动和型号，做连接测试和试扫；目前尚无硬件验收记录。
4. 用回环或厂商仿真程序验证插件生命周期、分片结果、无读码、重复回调、停止释放和重新启动。
5. 记录实机型号、固件、SDK 版本、连接方式及实测节拍。自动化插件测试不能代替实机兼容性验收。

官方资料示例：[Cognex DataMan SDK 开发说明](https://docs.cognex.com/dmst_2541/web/EN/Comms_Prog_Manual/Content/Topics/PDF/DMCAP/DMCCApplicationDevelopment.htm)介绍 .NET PC SDK 的发现、事件订阅、连接和触发流程；[KEYENCE SR-X PC Sample Program](https://www.keyence.com/support/user/barcode/sr-x/program/)提供 SR-X PC 示例程序及 .NET Framework 4.6.1 支持信息。SDK 源码适配和插件加载已通过软件层构建/检查，仍需实机验证目标型号、固件行为和断线恢复。

六家厂商公开 SDK、驱动和协议资料的逐项核查见[六家扫码器厂商 SDK 调研](scanner-sdk-research.zh-CN.md)。
