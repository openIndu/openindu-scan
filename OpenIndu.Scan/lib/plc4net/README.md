# Apache PLC4X 的 .NET 库（plc4net）

这个目录里是从 [Apache PLC4X](https://plc4x.apache.org) 的 .NET 实现编译出的程序集，由 `OpenIndu.Scan.csproj` 直接引用。公共 NuGet 上没有 Apache 发布的 plc4net 包，所以把编译产物放进仓库，克隆下来就能构建，CI 也不需要私有源。

## 来源

| 项 | 值 |
| --- | --- |
| 源码 | apache/plc4x 仓库的 `plc4net/`，分支 `feat/plc4net-s7-followup` |
| 提交 | `0c20be3aac`（2026-12-04） |
| 包版本 | `1.1.0-SNAPSHOT`（程序集版本固定为 `1.0.0.0`） |
| 目标框架 | `net8.0` |
| 编译 | Release 配置，2026-12-14 |
| 许可证 | Apache License 2.0，见本目录的 `LICENSE` 和 `NOTICE` |

这是开发分支上的构建，不是 Apache 的正式发布版本。

## 文件

| 程序集 | 字节 | SHA-256 |
| --- | --- | --- |
| `plc4net-api.dll` | 26624 | 61d8c2905e1ede243836de834ea2c760b0acbf3c7f58a7559eb951de747d1a4a |
| `plc4net-spi.dll` | 100352 | 7efbf3df56730b9a0eb92ae20dcc7745e694d4d867c88b683a47b60ab93c553e |
| `plc4net-transports-tcp.dll` | 43008 | 69deef2b29bc748323898549ea46bee57cb7eb0de91509abe17961509deb192c |
| `plc4net-transports-udp.dll` | 28160 | 6510fc15f54958930d0bd9ed365c8db9c7df729301bd2f5a60ccdd3bfbf53c56 |
| `plc4net-transports-cotp.dll` | 27136 | d4244164cb9406037e56a48b997a283d058bfbae5cefe1bc4e83a178376c7d88 |
| `plc4net-transports-serial.dll` | 24576 | 30944d77eb7937b04ba5bf7a9c072f0f13cfbd24c11d9e6c8933551f30511a19 |
| `plc4net-driver-s7.dll` | 227328 | b81dcd6b165f974c2e87deb11be632a1ee66a0dd0f539302637b59c0fcab17a7 |
| `plc4net-driver-modbus.dll` | 127488 | 4ddca3405fcf4128ffef64d8e8f90cb674ae53462721e12ba550e73bc09facae |
| `plc4net-driver-slmp.dll` | 85504 | 0dd6c64afe952311323aab5415e2cafd6ac9bc478ba5012904d567db33179239 |

第三方依赖不在这里，仍由 NuGet 解析：`Microsoft.Extensions.Logging.Abstractions` 8.0.0（plc4net-api 需要）和 `System.IO.Ports` 8.0.0（串口传输需要）。

本软件用到的是 S7、Modbus TCP 和 SLMP 三个驱动。它们对外的类在 `OpenIndu.Scan/Drivers/Plc4xLink.cs` 里接入，点位地址沿用本软件的写法（`DB1.DBW0`、`H100`、`D100`），由 `Plc4xLink` 换算成 PLC4X 的标签。

## 更新方法

在 plc4x 源码目录里编译三个驱动及其依赖（生成代码已入库，不需要先跑 Maven）：

```
dotnet build plc4net\drivers\s7\s7.csproj -c Release
dotnet build plc4net\drivers\modbus\modbus.csproj -c Release
dotnet build plc4net\drivers\slmp\slmp.csproj -c Release
```

然后把下面各目录里 `bin\Release\net8.0\` 下的对应 DLL 复制到本目录，更新上面的提交号、编译日期和 SHA-256：

- `plc4net\api`、`plc4net\spi`
- `plc4net\transports\tcp`、`udp`、`cotp`、`serial`
- `plc4net\drivers\s7`、`modbus`、`slmp`

更新后运行 `dotnet test OpenIndu.Scan.sln -c Release`，其中 `Plc4xLinkTests` 会用本机假 PLC 走一遍握手、读写、错误应答和断线重连。
