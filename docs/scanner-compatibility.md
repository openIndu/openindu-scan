# Scanner compatibility matrix

Compatibility is evidence-based and has three levels:

1. **Configurable transport** — usable through Generic TCP framing; no vendor command claim.
2. **Protocol tested** — commands, framing, result, timeout, and no-read behavior have automated fixtures.
3. **Hardware verified** — named model and firmware have a dated real-device acceptance record.

No entry currently has level 3 evidence. A preset is not hardware certification.

| Brand | UI driver | Current level | Transport / trigger | Framing / encoding | No-read | Model / firmware evidence | Evidence |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Cognex | Cognex | 2 | TCP client, DMCC command; optional DataMan SDK plugin | CRLF, ASCII; SDK `ReadStringArrived` event | Configurable token and DMCC status | DataMan 262X preset; firmware not hardware-tested | Automated DMCC fixtures; SDK plugin build/load checked; [Cognex Communications Guide](https://support.cognex.com/docs/dmst_6110SR1/EN/CommunicationsAndProgramming.pdf) |
| Keyence | Keyence | 2 | TCP client/server; optional SR SDK plugin | Configurable terminator/prefix; SDK result callback | Configurable token | SR-1000/SR-X100 presets; firmware not hardware-tested | Generic TCP fixtures; SDK plugin build/load checked; [Keyence SR-1000 specifications](https://www.keyence.com/products/barcode/barcode-readers/sr-1000/specs/) |
| Newland | Newland | 1 | Configurable TCP | Configurable | Configurable token | FM600 template, site parameters required | Generic TCP transport tests |
| Seuic | Seuic | 1 | Configurable TCP | Configurable | Configurable token | X5 template, site parameters required | Generic TCP transport tests |
| HIKROBOT | HIKROBOT | 1 | Configurable TCP or IDMVS native SDK | SDK software trigger or configurable TCP | Configurable token | ID2000; native SDK uses GigE discovery matching the configured IP | SDK build/load verified; hardware pending |
| SmartMore | SmartMore | 1 | Configurable TCP | Configurable | Configurable token | VSE template, site parameters required | Generic TCP transport tests |
| Zebra | Generic TCP | 1 | Site-configured TCP only | Configurable | Configurable token | None | No vendor adapter; [Zebra Windows SDK documentation](https://techdocs.zebra.com/dcs/scanners/sdk-windows/) |
| Datalogic | Generic TCP | 1 | Site-configured TCP only | Configurable | Configurable token | None | No vendor adapter or protocol fixture |
| SICK | Generic TCP | 1 | Site-configured TCP only | Configurable | Configurable token | None | No vendor adapter or protocol fixture |
| Honeywell | Generic TCP | 1 | Site-configured TCP only | Configurable | Configurable token | None | No vendor adapter or protocol fixture |
| Omron | Generic TCP | 1 | Site-configured TCP only | Configurable | Configurable token | None | No vendor adapter or protocol fixture |
| Generic TCP | Generic | 1 | TCP client/server; passive or configurable command | Configurable terminator/prefix, ASCII/UTF-8 | Configurable token | Site acceptance required | `TcpScannerChannelTests` |

Cognex and Keyence retain their existing presets. Newland, Seuic and SmartMore are selectable profiles that reuse the configurable TCP transport without assuming a vendor trigger command. HIKROBOT ID2000 additionally has an optional IDMVS SDK plugin built from the local vendor development package. Verify transport and trigger behavior against the exact scanner model before use. Other brands can be configured explicitly using Generic TCP.

Every brand can also use the serial transport (port name, baud rate, data bits, parity, stop bits); the framing and result decoding are shared with TCP.

## Software loopback evidence (not hardware verification)

The levels above are unchanged by the tests listed here. Passing them means the software handles the protocol and recovers from failures when the peer behaves as documented; it does not mean any physical device has been tried.

| Area | Covered by automated loopback tests | Not covered without hardware |
| --- | --- | --- |
| TCP channel | Connect as client, accept as server, command trigger, passive push, terminator framing, 300 ms idle flush, buffer overflow, drop of a half frame left over from a dropped connection, reconnect | Real scanner timing, keep-alive and half-open sockets |
| Serial channel | Frame assembly from fragments, oversized garbage discarded, missing port retried silently | No real or virtual serial port is used in tests |
| Brand presets | Presets fill their documented defaults; DMCC status and Base64 result decoding; per-brand decoding through the shared decoder | Vendor-specific behaviour and firmware differences |
| PLC links | Mitsubishi MC 3E, Modbus TCP, Siemens S7 and Omron FINS/UDP: read, write, rejecting mismatched or error responses, reconnect after the peer closes (see [software validation](system-settings-software-validation.zh-CN.md)) | Every PLC brand and model |

Tests: `OpenIndu.Scan.Tests/TcpScannerChannelTests.cs`, `ExtendedDriverTests.cs`, `ProtocolRecoveryTests.cs`, `ScannerCompatibilityTests.cs`.

A native SDK plugin host loads optional adapters implementing `IScannerSdkPlugin` from `plugins/scanners`. Cognex DataMan, KEYENCE SR and HIKROBOT IDMVS plugin source is in `OpenIndu.Scan.Plugins`. KEYENCE and HIKROBOT x64 SDK runtime binaries are kept with their brand plugin projects under `OpenIndu.Scan.Plugins/Keyence/sdk` and `OpenIndu.Scan.Plugins/Hikrobot/sdk`; provenance and vendor notices are in `OpenIndu.Scan.Plugins/THIRD-PARTY-NOTICES.md`. Cognex binaries remain locally supplied. No physical scanner has been hardware-verified; see the [plugin integration guide](scanner-sdk-plugins.zh-CN.md).

## Cognex SDK assessment

The existing DataMan path uses documented DMCC over TCP and remains available without the SDK. A separate optional plugin now uses the locally installed `Cognex.DataMan.SDK.PC.dll` to connect, receive `ReadStringArrived` results, and send trigger commands. The SDK plugin source compiles and loads; hardware operation is not yet verified.

The SDK plugin host can load a Cognex adapter without bundling Cognex files in this repository. Before distributing a plugin, review the license/EULA shipped with the exact SDK installation, redistribution rights, architecture/runtime support, and firmware compatibility. Do not commit vendor binaries or label an SDK adapter redistributable without that review.

## Hardware acceptance record

Promoting a row to level 3 requires: date, device serial (redacted if necessary), exact model, firmware, connection role, command/framing settings, successful reads, no-read, timeout/reconnect tests, evidence link, and reviewer. Store records under `docs/hardware-acceptance/`; none exists yet.
