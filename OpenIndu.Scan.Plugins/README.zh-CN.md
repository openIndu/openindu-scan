# 可选扫码器 SDK 插件

本目录包含 KEYENCE、HIKROBOT 和 Cognex 的适配器源码，不包含厂商 SDK 二进制。主程序的通用 TCP/串口功能不依赖这些 SDK；需要使用原生 SDK 的设备时，请先从厂商获取对应 SDK，并自行确认使用和再分发条款。

## 本机准备 SDK

- **KEYENCE SR：** 将 SR SDK x64 托管程序集放在 `Keyence/sdk/x64/`，至少包括 `Keyence.AutoID.SDK.dll`、`Communication.dll`、`VncClientControlCommon.dll` 和 `VncClientControlCommonLib.dll`。也可以通过 `KeyenceSdkRoot` 指向实际 SDK 目录。
- **HIKROBOT IDMVS：** 将 MvCodeReader .NET SDK 放在 `Hikrobot/sdk/`，托管程序集为 `MvCodeReaderSDK.Net.dll`，原生运行库放在 `Hikrobot/sdk/native/`。也可以通过 `HikrobotSdkRoot` 指向 SDK 根目录。
- **Cognex DataMan：** 将已安装 DataMan SDK 的路径传给部署脚本；需要包含 `Cognex.DataMan.SDK.PC.dll`。

这些 `sdk/` 路径已列入 `.gitignore`，厂商 DLL 不会进入本仓库的提交。请勿把厂商 SDK 压缩包、手册或运行库提交到 Git。

## 普通构建

不提供厂商 SDK 文件时，主程序、测试项目和通用 TCP/串口驱动仍可构建。可选原生插件不会生成；如需构建某个适配器，请先按上节准备对应 SDK，再单独构建项目：

```powershell
dotnet build OpenIndu.Scan.Plugins/Keyence/Keyence.ScannerSdk.csproj -c Release
dotnet build OpenIndu.Scan.Plugins/Hikrobot/Hikrobot.ScannerSdk.csproj -c Release
```

也可使用部署脚本构建已准备好本地 SDK 的插件：

```powershell
./OpenIndu.Scan.Plugins/deploy-scanner-sdk-plugins.ps1
```

如需同时构建 Cognex 插件：

```powershell
./OpenIndu.Scan.Plugins/deploy-scanner-sdk-plugins.ps1 -CognexSdkRoot 'C:\Path\To\DataMan\SDK'
```

插件构建或加载成功不等于完成实机验证。插件接口和验证说明见[扫码器 SDK 插件指南](../docs/scanner-sdk-plugins.zh-CN.md)。
