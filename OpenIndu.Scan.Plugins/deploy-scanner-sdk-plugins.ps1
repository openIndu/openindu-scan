param(
    [string]$KeyenceSdkRoot = (Join-Path $PSScriptRoot 'Keyence\sdk\x64'),
    [string]$CognexSdkRoot = '',
    [string]$HikrobotSdkRoot = (Join-Path $PSScriptRoot 'Hikrobot\sdk'),
    [string]$AppOutput = (Join-Path $PSScriptRoot '..\OpenIndu.Scan\bin\Release\net8.0-windows')
)

$ErrorActionPreference = 'Stop'
$appProject = Join-Path $PSScriptRoot '..\OpenIndu.Scan\OpenIndu.Scan.csproj'
& dotnet build $appProject -c Release
if ($LASTEXITCODE -ne 0) { throw "Building OpenIndu.Scan failed with exit code $LASTEXITCODE" }

$pluginProjects = @(
    @{ Name = 'Keyence'; Project = Join-Path $PSScriptRoot 'Keyence\Keyence.ScannerSdk.csproj'; SdkProperty = 'KeyenceSdkRoot'; SdkRoot = $KeyenceSdkRoot; Plugin = 'Keyence.ScannerSdk' },
    @{ Name = 'Hikrobot'; Project = Join-Path $PSScriptRoot 'Hikrobot\Hikrobot.ScannerSdk.csproj'; SdkProperty = 'HikrobotSdkRoot'; SdkRoot = $HikrobotSdkRoot; Plugin = 'Hikrobot.IDMVS.ScannerSdk' }
)

if (-not [string]::IsNullOrWhiteSpace($CognexSdkRoot)) {
    $pluginProjects += @{ Name = 'Cognex'; Project = Join-Path $PSScriptRoot 'Cognex\Cognex.ScannerSdk.csproj'; SdkProperty = 'CognexSdkRoot'; SdkRoot = $CognexSdkRoot; Plugin = 'Cognex.DataMan.ScannerSdk' }
}
else {
    Write-Warning 'Cognex plugin skipped: provide -CognexSdkRoot to build it. The DataMan SDK is not bundled with this repository.'
}

foreach ($item in $pluginProjects) {
    if (-not (Test-Path -LiteralPath $item.SdkRoot -PathType Container)) {
        Write-Warning "$($item.Name) plugin skipped: SDK directory not found at '$($item.SdkRoot)'. Obtain the SDK from the vendor and provide its local path to build this adapter."
        continue
    }
    & dotnet build $item.Project -c Release "-p:$($item.SdkProperty)=$($item.SdkRoot)"
    if ($LASTEXITCODE -ne 0) { throw "Building $($item.Name) SDK plugin failed with exit code $LASTEXITCODE" }

    $buildOutput = Join-Path (Split-Path $item.Project -Parent) "bin\Release\net8.0-windows"
    $pluginOutput = Join-Path $AppOutput "plugins\scanners\$($item.Name.ToLowerInvariant())"
    if (-not (Test-Path -LiteralPath $buildOutput -PathType Container)) {
        throw "$($item.Name) plugin build output is missing: $buildOutput"
    }
    New-Item -ItemType Directory -Force -Path $pluginOutput | Out-Null
    Copy-Item -Path (Join-Path $buildOutput '*') -Destination $pluginOutput -Recurse -Force
    Write-Host "$($item.Name) SDK plugin deployed to $pluginOutput"
}
