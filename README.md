# openIndu Scan

_A vendor-neutral industrial barcode acquisition and traceability platform for Windows_

English | [简体中文](README.zh-CN.md)

---

![Main workbench](docs/images/main-workbench-en-auto-50.png)

![Dashboard](docs/images/dashboard-en-auto-50.png)

## Overview

openIndu Scan is an open-source upper-computer application for production lines that use one or more fixed barcode readers. It provides one place to configure devices, execute PLC-triggered scan cycles, retain product-level evidence, inspect failures, and export production records.

The project is under active development. Built-in protocols and device presets describe supported integration paths; they do not guarantee compatibility with every device model or firmware version. Before deployment, validate the actual scanners, PLC models, and interlock logic used on the production line.

## Target scenarios and problems

The platform targets assembly, packaging, logistics, inspection, and machine-integration projects where scanner brands and line layouts vary. It addresses:

- Repeated scanner integration work across machines and projects
- Vendor-specific connection and trigger behavior leaking into business logic
- Unstable record ownership after a scanner display name changes
- Inconsistent product, cycle, device, and dashboard statistics
- Memory-heavy exports that become unreliable as history grows
- Configuration paths that behave differently between installations
- Limited evidence for diagnosing no-read, timeout, network, and PLC failures

## Product position and boundaries

openIndu Scan is a reusable **industrial scan edge platform**. It is not a vendor setup utility and does not replace a MES. Vendor tools remain responsible for firmware, optics, and device-side tuning; openIndu Scan owns orchestration, traceability, operator workflows, and reusable integration boundaries.

The core business unit is a **scan cycle**. A cycle connects scanner results, the final decision, product ID, operator, mode, and time. Device-record counts and cycle counts remain separate metrics.

## Current capabilities and limits

| Capability | Status | Scope |
| --- | --- | --- |
| Multi-scanner cycles | Implemented | All enabled scanners participate in one cycle |
| Stable device ownership | Implemented | Records use immutable device IDs across display-name changes |
| Cognex DataMan | Protocol implemented | Configurable TCP/DMCC path; optional native SDK plugin requires a local DataMan SDK; hardware acceptance still required |
| Keyence SR series | Optional SDK adapter source | Requires the vendor's SR SDK locally to build and deploy the adapter; hardware acceptance still required |
| HIKROBOT ID2000 | Optional SDK adapter source | Requires the vendor's IDMVS MvCodeReader SDK locally to build and deploy the adapter; hardware acceptance still required |
| Other scanners | Extension-ready | Generic TCP and `IScannerDriver`; no unverified brand claim |
| PLC integration | Implemented | Mitsubishi MC 3E, Modbus TCP, Siemens S7, and Omron FINS/UDP links; S7, Modbus TCP, and Mitsubishi SLMP through the Apache PLC4X .NET libraries; simulation |
| Duplicate scans | Implemented | Flags rapid same-device retransmissions; product-ID duplicates can be allowed, warned, or rejected within a configured station scope and lookback period |
| Records and dashboard | Implemented | Paging, product/device filtering, cycle statistics, 30-day trends, and monthly totals for the past year |
| Interface language | Implemented | Admins can switch Chinese (default) and English in Settings; the application window restarts to apply it; logs and audit records stay in Chinese |
| Large-data export | Implemented | SQLite rows stream to UTF-8 CSV without full-result buffering |
| High-concurrency ingress | Engineering target | No HTTP gateway or 100,000-connection certification yet |

## Architecture

The application is a modular Windows desktop deployment. Device-specific behavior is behind `IScannerDriver` and `IScannerChannel`; the scan engine operates on those contracts and persists cycles and device records through the data layer.

```mermaid
flowchart LR
    accTitle: openIndu Scan architecture
    accDescr: Operator UI configures the scan engine. The engine connects to PLC links and scanner channels, including optional brand SDK plugins, persists traceability data, and schedules outbound integrations.

    operator[Operator UI] --> engine[Scan engine]
    plc[PLC links<br/>MC 3E · Modbus · S7 · FINS · PLC4X] <--> engine
    engine --> channels[Scanner channel abstraction]
    channels --> tcpserial[TCP and serial channels]
    channels --> plugins[Optional brand SDK plugins]
    tcpserial --> readers[Barcode readers]
    plugins --> readers
    engine --> database[(SQLite cycles and records)]
    database --> records[Records and dashboard]
    database --> export[Streaming CSV]
    database --> sync[Background webhook delivery]
```

- **UI:** login, workstation, settings, records, dashboard, and user management
- **Engine:** scan-cycle orchestration, timeouts, persistence, and PLC write-back
- **Drivers:** vendor selection, TCP client/server and serial transports, DMCC, presets, PLC links, and simulation
- **Core:** configuration migration, stable device IDs, settings audit trail, SQLite queries, CSV export, and outbound webhook delivery

## Key technologies and performance

- .NET 8 Windows Forms
- Driver and channel abstractions following substitutable device contracts
- TCP client/server scanner communication and Cognex DMCC framing
- Mitsubishi MC 3E, Modbus TCP, Siemens S7, and Omron FINS/UDP PLC communication, plus S7, Modbus TCP, and SLMP through the Apache PLC4X .NET libraries
- SQLite WAL, transactional cycle writes, paging, and streaming exports
- Immutable device IDs for long-term record ownership

> **Performance boundary:** the current desktop process is a machine-edge controller, not a certified 100,000-socket server. A future northbound gateway must prove bounded queues, backpressure, idempotency, zero silent loss, and reproducible latency, throughput, CPU, and memory results before the README can claim that capability.

## Scanner compatibility policy

Compatibility is reported at three levels:

1. **Configurable:** generic transport can represent the connection and framing
2. **Protocol-tested:** automated tests cover commands, framing, timeouts, and no-read behavior
3. **Hardware-verified:** a named model and firmware passed a documented real-device matrix

The six vendor choices provide TCP/serial presets. Optional KEYENCE SR, HIKROBOT IDMVS, and Cognex native SDK adapters require SDK files obtained and installed locally from the relevant vendors; vendor binaries are not included in this repository. The main application and generic TCP/serial drivers build without those SDKs. See `OpenIndu.Scan.Plugins/README.zh-CN.md` for optional adapter builds and `OpenIndu.Scan.Plugins/THIRD-PARTY-NOTICES.md` for licensing notes. No scanner has passed hardware acceptance yet. See the [scanner SDK plugin guide](docs/scanner-sdk-plugins.zh-CN.md), [SDK research](docs/scanner-sdk-research.zh-CN.md), and [compatibility matrix](docs/scanner-compatibility.md) for details.

This policy supports expansion to Cognex, Keyence, Zebra, Datalogic, SICK, Honeywell, Omron, and other readers without turning an unverified dropdown item into a compatibility claim.

## Automatic scan workflow

```mermaid
flowchart TB
    accTitle: Scan modes
    accDescr: PLC-trigger mode triggers scanners and writes the scan decision back to the PLC. Listener mode accepts scanner results, persists them, and queues configured PLC delivery.

    mode{Configured scan mode}
    mode -->|PLC trigger| trigger([PLC request])
    trigger --> snapshot[Snapshot configuration and operator]
    snapshot --> scan[Trigger enabled scanners]
    scan --> collect[Collect results or timeout]
    collect --> decide{Any valid product ID?}
    decide -->|Yes| ok[Cycle OK]
    decide -->|No| ng[Cycle NG]
    ok --> store[Persist cycle and device records]
    ng --> store
    store --> writeback([Write decision to PLC])
    mode -->|Listener| incoming([Scanner sends result])
    incoming --> persist[Persist device record]
    persist --> queue[Queue configured PLC delivery]
    queue --> listenerWrite([Write result to PLC])
    store --> views[Refresh records and dashboard]
    persist --> views
```

The cycle and all device records are stored in one transaction. A failed database transaction does not advance the daily sequence or refresh counters. PLC write-back failure is logged separately and does not rewrite an already stored cycle decision.

## Build and run

### Requirements

- Windows 10 or later
- .NET 8 SDK
- Network access to configured scanners and PLCs in real-device mode

```powershell
dotnet restore OpenIndu.Scan.sln
dotnet test OpenIndu.Scan.sln -c Release
dotnet run --project OpenIndu.Scan -c Release
```

## Windows installer

Tagged releases publish a self-contained Windows x64 MSI on the [GitHub Releases](https://github.com/openIndu/openindu-scan/releases) page. The MSI installs for the current Windows user and creates desktop and Start menu shortcuts. Uninstall from Windows Settings > Apps > Installed apps, or use the Start menu uninstall shortcut. Microsoft Edge WebView2 Runtime is required for the dashboard; scanner vendor SDKs are not bundled.

The default configuration uses simulation mode. Validate IP addresses, trigger commands, framing, encoding, no-read text, and PLC write-back before enabling real-device mode.

The solution builds the bundled KEYENCE and HIKROBOT adapters into the host's `plugins/scanners/{brand}` directory automatically. The application discovers these adapters at startup; no deployment command is required for normal builds. To rebuild and deploy only the adapters, you can also run:

```powershell
.\OpenIndu.Scan.Plugins\deploy-scanner-sdk-plugins.ps1
```

To include the optional Cognex plugin, pass `-CognexSdkRoot` with a locally installed DataMan SDK directory. See the [plugin guide](docs/scanner-sdk-plugins.zh-CN.md).

## First login and roles

When the user table is empty, the application creates this initial account:

| Field | Initial value |
| --- | --- |
| Username | `admin` |
| Password | `123456` |
| Role | Administrator |

These credentials apply **only to the first initialization of an empty user table**. After the first-login password change, `123456` becomes invalid immediately and the user must sign in again with the new password. Restarting, rebuilding, or upgrading the application never restores the default password.

The login page displays the canonical absolute path of the active `records.db` so testers can identify a reused database. If a non-empty test database has no administrator, the application does not silently create one or reset a password. Recovery is disabled by default: only in a disposable test environment, set `OPENINDU_SCAN_ENABLE_TEST_ADMIN_RECOVERY=1` before launch, then use **Test environment administrator recovery** on the login page. Choose a new account and password, review the impact, and confirm. The application first creates a consistent timestamped backup under `<data directory>/backups/`, then adds a new administrator without changing existing accounts. Retain the backup and review the audit log. Restore by closing the application and replacing `records.db` with that backup; remove the environment variable after recovery.

| Role | Permissions |
| --- | --- |
| Operator | Run automatic mode, view status and records, change own password |
| Engineer | Operator permissions plus settings, manual scans, and communication tests |
| Administrator | Engineer permissions plus users, roles, and sensitive record operations |

Unknown role values receive the lowest permission level.

## Configuration, records, dashboard, and export

Each scanner owns independent communication and protocol settings plus a generated stable device ID. Renaming or removing a configured scanner does not reassign its historical records.

Storage and export directories are normalized to absolute paths. The settings dialog validates both directories before saving; cancelling discards its working copy without changing the active configuration.

Changing the data directory updates configuration for the next application start; the currently open database remains active until restart. Before moving it, stop scanning, close the application, copy `records.db` (and any `-wal`/`-shm` sidecars if present) to a backup, then copy the database to the new absolute directory. Start the application and verify the database path, users, record count, and a test query. To roll back, close the application, restore the previous configuration and backup, then repeat the verification. Legacy records without a stable device ID remain queryable but appear as unassigned; they are never guessed from a mutable scanner name.

The home page shows the latest 500 scan records across all dates and updates as new scans arrive. Production Records is the authoritative history view with date, product-ID, and device filters plus paging. The dashboard shows daily scan volume and success rate for the past 30 days, the current month's production cycles, daily/hourly/device summaries, and monthly total/OK/NG cycle counts for the past year. Device filtering uses stable IDs consistently across cards and trends. Duplicate transmission and product-ID flags are retained with each record and included in CSV exports and webhook events.

CSV export applies the active record filters and streams all matching rows from SQLite. It is not limited by the current UI page size.

## Project structure

```text
openindu-scan/
├── .github/workflows/       # Windows build and test workflow
├── docs/                    # Compatibility, SDK research, and software validation references
│   └── images/              # README screenshots
├── OpenIndu.Scan/
│   ├── Core/                # Configuration, SQLite, logging, CSV export
│   ├── Drivers/             # Scanner and PLC contracts and implementations
│   ├── Engine/              # Scan-cycle orchestration
│   ├── UI/                  # WinForms operator and administration views
│   ├── lib/plc4net/         # Apache PLC4X .NET assemblies built from source (see its README)
│   ├── config.json          # Runtime defaults copied to build output
│   └── Program.cs           # Application composition root
├── OpenIndu.Scan.Tests/     # Core, engine, TCP, DMCC, PLC, settings, and webhook tests
├── OpenIndu.Scan.Plugins/   # Brand-specific optional SDK adapter source
├── OpenIndu.Scan.sln
├── README.md                # Default English documentation
└── README.zh-CN.md          # Chinese documentation
```

## Reporting problems

Use [GitHub Issues](https://github.com/openIndu/openindu-scan/issues) for defects and feature requests. Include the commit or release, Windows and .NET versions, scanner model and firmware, sanitized configuration, reproduction steps, timestamps, logs, and expected versus actual behavior.

Do not post passwords, API keys, production product IDs, private network layouts, or other sensitive data. Report security-sensitive problems privately to the openIndu maintainers before public disclosure.

## License

Licensed under the [Apache License 2.0](LICENSE).

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md) for development guidance and [SECURITY.md](SECURITY.md) for private vulnerability reporting. Release changes are listed in [CHANGELOG.md](CHANGELOG.md).
