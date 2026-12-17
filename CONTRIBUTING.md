# Contributing

Thanks for helping improve openIndu Scan.

## Before opening an issue

- Search existing issues and pull requests for the same problem.
- Include the application version, Windows version, .NET version, scanner model/firmware, PLC protocol, steps to reproduce, and sanitized logs.
- Never attach production barcodes, credentials, webhook tokens, private network diagrams, or an unredacted `config.json` or database.

## Development

Requirements: Windows 10 or later and the .NET 8 SDK.

```powershell
dotnet restore OpenIndu.Scan.sln
dotnet build OpenIndu.Scan.sln --configuration Release
dotnet test OpenIndu.Scan.sln --configuration Release
```

Use simulation mode unless you have an isolated test device and a reviewed PLC safety plan. Do not make hardware compatibility claims without recording the device model, firmware, SDK version, and acceptance results. Vendor SDKs remain subject to their own licenses.

## Pull requests

- Keep changes focused and describe the user-visible behavior and any migration impact.
- Update both `README.md` and `README.zh-CN.md` when changing documented behavior.
- Include or update tests for behavior changes and keep the Windows CI workflow green.
- Do not commit runtime data, secrets, proprietary manuals, SDK packages, or vendor binaries unless their redistribution terms have been confirmed and the files are covered by the project’s third-party notices.
- Contributions are submitted under the Apache License 2.0, unless a separate written agreement says otherwise.
