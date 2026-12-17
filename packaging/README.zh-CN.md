# Windows MSI 发布包

发布标签 `vMAJOR.MINOR.PATCH`（例如 `v0.0.1`）会触发 `.github/workflows/release.yml`：它以 `win-x64`、自包含方式发布主程序（不构建需要本地厂商 SDK 的可选插件），将程序和第三方许可文件打入 MSI，生成 SHA-256 校验文件，并创建 GitHub Release。

打包工具使用 WiX Toolset 6.0.2。WiX 官方说明：若使用 WiX 产生收入，需遵守其 Open Source Maintenance Fee 条款；请在商业化或为客户交付前确认适用性。[WiX v6.0.2 发布说明](https://github.com/wixtoolset/wix/releases/tag/v6.0.2)

## 安装范围与数据

- MSI 是 x64、当前 Windows 用户范围安装，不需要管理员权限。程序及 .NET 运行时以单文件形式打包；界面文案集中放在安装目录的 `language` 文件夹（`en.json` 与 `zh-CN.json`），图片和看板页面放在 `resources`，许可文档放在 `licenses`。
- 程序安装在 `%LocalAppData%\Programs\openIndu Scan`，开始菜单创建快捷方式。当前程序把 `config.json`、`data\records.db` 和日志放在程序目录下，因此选择当前用户可写的安装位置。
- 安装器会创建开始菜单与桌面快捷方式，并在 Windows“设置 > 应用 > 已安装的应用”注册卸载项；开始菜单也提供“Uninstall openIndu Scan”入口。
- 卸载不会主动删除安装目录中由程序运行时生成的配置、数据库和日志。重新安装相同路径时，现有数据保留。
- 运行看板需要 Microsoft Edge WebView2 Runtime。Windows 11 通常已有该运行时；如果启动后看板提示缺少运行时，请安装微软官方 WebView2 Evergreen Runtime 后重启应用。
- MSI 不包含 KEYENCE、HIKROBOT 或 Cognex 厂商 SDK。主程序和通用 TCP/串口驱动可独立运行；可选原生 SDK 插件需要从厂商获取 SDK 后单独构建。

## 本机生成

在 Windows、.NET 8 SDK 和可访问 NuGet 的环境执行：

```powershell
$version = '0.0.1'
dotnet publish OpenIndu.Scan/OpenIndu.Scan.csproj `
  --configuration Release --runtime win-x64 --self-contained true `
  --output artifacts/publish-msi `
  -p:Version=$version -p:BuildScannerPlugins=false `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

powershell -NoProfile -ExecutionPolicy Bypass -File packaging/Build-Msi.ps1 `
  -Version $version -PublishRoot "$PWD\artifacts\publish-msi"
```

MSI 输出到 `artifacts/installer/`。发布前应在干净 Windows 用户配置中验证全新安装、启动、卸载与同版本升级；生产环境首次使用前还应完成真实 PLC 和扫码器验收。
