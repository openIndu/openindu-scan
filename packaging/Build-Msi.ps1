param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string] $Version,

    [string] $PublishRoot = (Join-Path $PSScriptRoot 'artifacts/publish-msi')
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$publishPath = [IO.Path]::GetFullPath($PublishRoot)
$installerProject = Join-Path $PSScriptRoot 'OpenIndu.Scan.Installer/OpenIndu.Scan.Installer.wixproj'
$generatedWxs = Join-Path $PSScriptRoot 'OpenIndu.Scan.Installer/GeneratedPayload.wxs'
$brandingBanner = Join-Path $PSScriptRoot 'OpenIndu.Scan.Installer/BrandingBanner.bmp'
$outputDir = Join-Path $repoRoot 'artifacts/installer'

if (-not (Test-Path -LiteralPath $publishPath -PathType Container)) {
    throw "Publish directory not found: $publishPath"
}

$licenseDir = Join-Path $publishPath 'licenses'
New-Item -ItemType Directory -Force -Path $licenseDir | Out-Null
Copy-Item (Join-Path $repoRoot 'LICENSE') (Join-Path $licenseDir 'openIndu-Scan-Apache-2.0.txt') -Force
Copy-Item (Join-Path $repoRoot 'OpenIndu.Scan/lib/plc4net/LICENSE') (Join-Path $licenseDir 'Apache-PLC4X-LICENSE.txt') -Force
Copy-Item (Join-Path $repoRoot 'OpenIndu.Scan/lib/plc4net/NOTICE') (Join-Path $licenseDir 'Apache-PLC4X-NOTICE.txt') -Force
Copy-Item (Join-Path $repoRoot 'OpenIndu.Scan.Plugins/THIRD-PARTY-NOTICES.md') (Join-Path $licenseDir 'Optional-Scanner-SDK-Notices.md') -Force

function Get-StableId([string] $value) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($value.ToLowerInvariant())
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '').Substring(0, 20) }
    finally { $sha.Dispose() }
    return "id$hash"
}

function Get-StableGuid([string] $value) {
    $bytes = [Text.Encoding]::UTF8.GetBytes($value.ToLowerInvariant())
    $md5 = [Security.Cryptography.MD5]::Create()
    try { return ([Guid]::new($md5.ComputeHash($bytes))).ToString('B').ToUpperInvariant() }
    finally { $md5.Dispose() }
}

function XmlEscape([string] $value) {
    return [System.Security.SecurityElement]::Escape($value)
}

function Get-RelativePath([string] $basePath, [string] $targetPath) {
    $baseUri = [Uri]::new($basePath.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar)
    $targetUri = [Uri]::new($targetPath)
    return [Uri]::UnescapeDataString($baseUri.MakeRelativeUri($targetUri).ToString()).Replace('/', [IO.Path]::DirectorySeparatorChar)
}

if (-not (Test-Path -LiteralPath $brandingBanner -PathType Leaf)) {
    throw "Installer logo banner not found: $brandingBanner"
}

$files = @(Get-ChildItem -LiteralPath $publishPath -File -Recurse | Sort-Object FullName)
if ($files.Count -eq 0) { throw "Publish directory is empty: $publishPath" }
$runtimeDlls = @($files | Where-Object Extension -eq '.dll')
if ($runtimeDlls.Count -gt 0) {
    throw 'The publish folder still contains loose DLLs. Publish with -p:PublishSingleFile=true and -p:IncludeNativeLibrariesForSelfExtract=true, using a clean output folder.'
}
$files | Where-Object { $_.Extension -in '.pdb', '.xml' } | Remove-Item -Force
$files = @(Get-ChildItem -LiteralPath $publishPath -File -Recurse | Sort-Object FullName)

$directories = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($file in $files) {
    $relativeDirectory = [IO.Path]::GetDirectoryName((Get-RelativePath $publishPath $file.FullName))
    if ([string]::IsNullOrEmpty($relativeDirectory)) { continue }
    $segments = $relativeDirectory -split '[\\/]'
    $partial = ''
    foreach ($segment in $segments) {
        $partial = if ($partial) { Join-Path $partial $segment } else { $segment }
        $directories[$partial] = $segment
    }
}

$builder = [Text.StringBuilder]::new()
[void]$builder.AppendLine('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">')
[void]$builder.AppendLine('  <Fragment>')
foreach ($relativeDirectory in ($directories.Keys | Sort-Object -Property @{ Expression = { ($_ -split '[\\/]').Count } }, @{ Expression = { $_ } })) {
    $parent = [IO.Path]::GetDirectoryName($relativeDirectory)
    $parentId = if ($parent) { Get-StableId "directory:$parent" } else { 'INSTALLFOLDER' }
    $directoryId = Get-StableId "directory:$relativeDirectory"
    [void]$builder.AppendLine("    <DirectoryRef Id=`"$parentId`"><Directory Id=`"$directoryId`" Name=`"$(XmlEscape $directories[$relativeDirectory])`" /></DirectoryRef>")
}
[void]$builder.AppendLine('  </Fragment>')
[void]$builder.AppendLine('  <Fragment>')
[void]$builder.AppendLine('    <ComponentGroup Id="PayloadComponents">')

foreach ($file in $files) {
    $relativePath = Get-RelativePath $publishPath $file.FullName
    $relativeDirectory = [IO.Path]::GetDirectoryName($relativePath)
    $directoryId = if ($relativeDirectory) { Get-StableId "directory:$relativeDirectory" } else { 'INSTALLFOLDER' }
    $fileId = Get-StableId "file:$relativePath"
    $componentId = Get-StableId "component:$relativePath"
    $componentGuid = Get-StableGuid "component:$relativePath"
    $registryName = Get-StableId "keypath:$relativePath"
    [void]$builder.AppendLine("      <Component Id=`"$componentId`" Guid=`"$componentGuid`" Directory=`"$directoryId`">")
    [void]$builder.AppendLine("        <RegistryValue Root=`"HKCU`" Key=`"Software\openIndu\Scan\Components`" Name=`"$registryName`" Type=`"integer`" Value=`"1`" KeyPath=`"yes`" />")
    [void]$builder.AppendLine("        <File Id=`"$fileId`" Source=`"$(XmlEscape $file.FullName)`" />")
    [void]$builder.AppendLine('      </Component>')
}

[void]$builder.AppendLine('    </ComponentGroup>')
[void]$builder.AppendLine('  </Fragment>')
[void]$builder.AppendLine('  <Fragment>')
[void]$builder.AppendLine('    <ComponentGroup Id="PayloadDirectoryCleanup">')
foreach ($relativeDirectory in ($directories.Keys | Sort-Object -Property @{ Expression = { ($_ -split '[\\/]').Count }; Descending = $true }, @{ Expression = { $_ } })) {
    $directoryId = Get-StableId "directory:$relativeDirectory"
    $componentId = Get-StableId "directory-cleanup:$relativeDirectory"
    $componentGuid = Get-StableGuid "directory-cleanup:$relativeDirectory"
    $registryName = Get-StableId "directory-keypath:$relativeDirectory"
    $removeId = Get-StableId "remove-directory:$relativeDirectory"
    [void]$builder.AppendLine("      <Component Id=`"$componentId`" Guid=`"$componentGuid`" Directory=`"$directoryId`">")
    [void]$builder.AppendLine('        <CreateFolder />')
    [void]$builder.AppendLine("        <RemoveFolder Id=`"$removeId`" On=`"uninstall`" />")
    [void]$builder.AppendLine("        <RegistryValue Root=`"HKCU`" Key=`"Software\openIndu\Scan\Directories`" Name=`"$registryName`" Type=`"integer`" Value=`"1`" KeyPath=`"yes`" />")
    [void]$builder.AppendLine('      </Component>')
}
[void]$builder.AppendLine('    </ComponentGroup>')
[void]$builder.AppendLine('  </Fragment>')
[void]$builder.AppendLine('</Wix>')

[IO.File]::WriteAllText($generatedWxs, $builder.ToString(), [Text.UTF8Encoding]::new($false))
try {
    dotnet build $installerProject --configuration Release "-p:ProductVersion=$Version" "-p:BrandingBanner=$brandingBanner"
    if ($LASTEXITCODE -ne 0) { throw "WiX build failed with exit code $LASTEXITCODE" }

    $msi = Get-ChildItem -LiteralPath $outputDir -Filter "openIndu-Scan-$Version-win-x64.msi" -File | Select-Object -First 1
    if (-not $msi) { throw "MSI output was not created in $outputDir" }
    $hash = Get-FileHash -LiteralPath $msi.FullName -Algorithm SHA256
    "$($hash.Hash)  $($msi.Name)" | Set-Content -LiteralPath "$($msi.FullName).sha256" -Encoding ascii
    Write-Host "Created $($msi.FullName)"
    Write-Host "SHA-256 $($hash.Hash)"
}
finally {
    Remove-Item -LiteralPath $generatedWxs -Force -ErrorAction SilentlyContinue
}
