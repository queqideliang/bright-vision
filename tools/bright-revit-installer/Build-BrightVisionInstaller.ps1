#requires -Version 5.1
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)][string]$BuildManifestPath,
    [string]$OutputPath = (Join-Path $PSScriptRoot 'artifacts\BV-1.17.0'),
    [string]$LegalDirectory,
    [string]$ExpectedPackageVersion = '1.17.0',
    [switch]$AllowPartial
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $BuildManifestPath).ProviderPath
$sourceRoot = [IO.Path]::GetDirectoryName($source)
$output = [IO.Path]::GetFullPath($OutputPath).TrimEnd('\')
if ($output.Equals($sourceRoot,[StringComparison]::OrdinalIgnoreCase) -or $output.StartsWith("$sourceRoot\",[StringComparison]::OrdinalIgnoreCase) -or $sourceRoot.StartsWith("$output\",[StringComparison]::OrdinalIgnoreCase)) { throw 'Output must be separate from exporter build artifacts.' }
if (Test-Path -LiteralPath $output) { throw "Output exists; choose a new directory: $output" }
for ($cursor=$output;$cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)) {
    if ((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Reparse output path: $cursor" }
}
$manifest = [IO.File]::ReadAllText($source) | ConvertFrom-Json
if ($manifest.packageId -ne 'BrightVision.RevitExporter' -or $manifest.addinId -ne '6F12FA44-368B-4E47-9197-3DE316D5392A' -or $manifest.fullClassName -ne 'BrightVision.Revit.App') { throw 'Unexpected source-built exporter identity.' }
$expectedVersion = $null
if (![version]::TryParse($ExpectedPackageVersion, [ref]$expectedVersion)) { throw 'ExpectedPackageVersion must be an explicit valid version.' }
if ($manifest.packageVersion -cne $ExpectedPackageVersion) { throw "This installer build requires the $ExpectedPackageVersion exporter build manifest." }
$converterNames = @('Bright.Vision.Converter.node.exe','Bright.Vision.Converter.cjs','Bright.Vision.Converter.json','Bright.Vision.Converter.LICENSE')
if ([string]::IsNullOrWhiteSpace($LegalDirectory)) {
    $legalCandidates = @((Join-Path (Split-Path $PSScriptRoot -Parent) 'bright-open-source\legal'), (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent))
    $LegalDirectory = @($legalCandidates | Where-Object { (Test-Path -LiteralPath (Join-Path $_ 'LICENSE') -PathType Leaf) -and (Test-Path -LiteralPath (Join-Path $_ 'NOTICE') -PathType Leaf) } | Select-Object -First 1)
    if (!$LegalDirectory) { throw 'Supply a reviewed LICENSE/NOTICE directory with -LegalDirectory.' }
}
$legalRoot = [IO.Path]::GetFullPath($LegalDirectory)
for ($cursor=$legalRoot;$cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)) {
    if ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'License inputs cannot use links or junctions.' }
}
$legalBytes = @{}
foreach ($name in @('LICENSE','NOTICE')) {
    $path = Join-Path $legalRoot $name
    $entry = Get-Item -LiteralPath $path -Force
    if ($entry.PSIsContainer -or $entry.Length -lt 1 -or $entry.Length -gt 131072 -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Invalid license input: $name" }
    $legalBytes[$name] = [IO.File]::ReadAllBytes($path)
}
$legalSha=[Security.Cryptography.SHA256]::Create()
try { $licenseHash=([BitConverter]::ToString($legalSha.ComputeHash($legalBytes['LICENSE']))).Replace('-','').ToLowerInvariant() }
finally { $legalSha.Dispose() }
if ($licenseHash -cne 'cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30') { throw 'LICENSE must match the reviewed complete Apache-2.0 canonical text.' }
if ([Text.Encoding]::UTF8.GetString($legalBytes['NOTICE']) -notmatch 'Copyright 2026 BRIGHT VISION') { throw 'NOTICE must retain the product copyright.' }
$built = @($manifest.variants | Where-Object { $_.buildStatus -eq 'built' })
if (!$built.Count) { throw 'No successfully built variants are available.' }
$sharedConverter = $expectedVersion -ge [version]'1.15.7'
if ($sharedConverter) {
    foreach ($variant in $built) {
        foreach ($name in $converterNames) {
            if (@($variant.files | Where-Object name -ceq $name).Count -ne 1) {
                throw "SCV is required for $($variant.id). Rebuild the exporter with -ScvConverterPath before packaging."
            }
        }
    }
}
$years = @($built.year | Sort-Object -Unique)
if (!$AllowPartial) {
    foreach ($year in 2015..2026) { if ([string]$year -notin $years) { throw "Missing a built Revit $year payload; refusing a full-range package." } }
    foreach ($key in @('2025-net8','2025-net10','2026-net8','2026-net10')) { if ($key -notin @($built.id)) { throw "Missing runtime variant: $key" } }
}
if (!$PSCmdlet.ShouldProcess($output,'Build the source-based Bright.Vision Revit installer (no installation)')) { return }
[void][IO.Directory]::CreateDirectory($output)
$module = Join-Path $output 'module'
[void][IO.Directory]::CreateDirectory($module)
$converterDirectory = Join-Path $module 'payload\shared-scv'
$sharedRecords = @{}
if ($sharedConverter) { [void][IO.Directory]::CreateDirectory($converterDirectory) }
$utf8 = New-Object Text.UTF8Encoding($false)
foreach ($name in @('LICENSE','NOTICE')) { [IO.File]::WriteAllBytes((Join-Path $module $name), $legalBytes[$name]) }
$variants = @()
foreach ($variant in $built) {
    $id = [string]$variant.id
    if ($id -notmatch '^(201[5-9]|202[0-6])-(net45|net48|net8|net10)$' -or $id -cne "$($variant.year)-$($variant.runtime)") { throw "Invalid variant: $id" }
    $dll = [IO.Path]::GetFullPath([IO.Path]::Combine($sourceRoot,[string]$variant.relativePath))
    if (!$dll.StartsWith($sourceRoot.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Exporter path escapes its build directory.' }
    $record = @($variant.files | Where-Object { $_.name -eq 'Bright.Vision.Revit.dll' })
    if ($record.Count -ne 1 -or !(Test-Path -LiteralPath $dll -PathType Leaf) -or (Get-FileHash -LiteralPath $dll).Hash -ne $record[0].sha256 -or (Get-Item -LiteralPath $dll).Length -ne $record[0].size) { throw "Invalid/stale exporter bytes: $id" }
    $sourceNames = @{}
    foreach ($file in @($variant.files)) {
        if ([string]$file.name -notin (@('Bright.Vision.Revit.dll') + $converterNames) -or $sourceNames.ContainsKey([string]$file.name)) { throw "Unapproved or duplicate source payload filename: $($file.name)" }
        $sourceNames[[string]$file.name] = $true
    }
    $converterRecords = @($variant.files | Where-Object { $_.name -in $converterNames })
    if ($converterRecords.Count -notin @(0,4)) { throw "The optional converter must contain all four approved files: $id" }
    $converterSources = @{}
    foreach ($name in $converterNames) {
        $path = Join-Path ([IO.Path]::GetDirectoryName($dll)) $name
        if (!$converterRecords.Count) {
            if (Test-Path -LiteralPath $path) { throw "Unrecorded converter payload: $path" }
            continue
        }
        $entry = @($converterRecords | Where-Object { $_.name -eq $name })
        if ($entry.Count -ne 1 -or !(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing converter payload: $path" }
        for ($cursor=$path;$cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)) {
            if ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Converter inputs cannot use links or junctions: $path" }
        }
        if ([string]$entry[0].sha256 -notmatch '^[0-9a-fA-F]{64}$' -or [long]$entry[0].size -lt 1 -or (Get-Item -LiteralPath $path).Length -ne [long]$entry[0].size -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne [string]$entry[0].sha256) { throw "Invalid/stale converter bytes: $path" }
        $converterSources[$name] = $path
    }
    $directory = Join-Path $module "payload\$id"
    [void][IO.Directory]::CreateDirectory($directory)
    Copy-Item -LiteralPath $dll -Destination (Join-Path $directory 'Bright.Vision.Revit.dll')
    $xml = '<?xml version="1.0" encoding="utf-8"?><RevitAddIns><AddIn Type="Application"><Name>BV</Name><Assembly>Bright.Vision.Revit.dll</Assembly><AddInId>6F12FA44-368B-4E47-9197-3DE316D5392A</AddInId><FullClassName>BrightVision.Revit.App</FullClassName><VendorId>BRVI</VendorId><VendorDescription>BRIGHT VISION</VendorDescription><AllowLoadIntoExistingSession>false</AllowLoadIntoExistingSession><AllowLoadingIntoExistingSession>false</AllowLoadingIntoExistingSession></AddIn></RevitAddIns>'
    [IO.File]::WriteAllText((Join-Path $directory 'Bright.Vision.addin'),$xml,$utf8)
    foreach ($name in @('LICENSE','NOTICE')) { [IO.File]::WriteAllBytes((Join-Path $directory ('Bright.Vision.'+$name)), $legalBytes[$name]) }
    $files = @('Bright.Vision.Revit.dll','Bright.Vision.addin','Bright.Vision.LICENSE','Bright.Vision.NOTICE') | ForEach-Object {
        $file=Join-Path $directory $_
        [ordered]@{ name=$_;size=(Get-Item -LiteralPath $file).Length;sha256=(Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant() }
    }
    foreach ($record in $converterRecords) {
        $name = [string]$record.name
        if ($sharedConverter -and $sharedRecords.ContainsKey($name)) {
            if ($sharedRecords[$name].sha256 -ne $record.sha256 -or $sharedRecords[$name].size -ne $record.size) {
                throw "Conflicting SCV converter for ${id}: $name"
            }
        } else {
            $targetDirectory = if ($sharedConverter) { $converterDirectory } else { $directory }
            $targetFile = Join-Path $targetDirectory $name
            Copy-Item -LiteralPath $converterSources[$name] -Destination $targetFile
            if ((Get-FileHash -LiteralPath $targetFile).Hash -ne $record.sha256) { throw "Converter copy verification failed: $name" }
            if ($sharedConverter) { $sharedRecords[$name] = $record }
        }
        $files += [ordered]@{ name=$name;size=[long]$record.size;sha256=$record.sha256.ToLowerInvariant() }
    }
    $variants += [ordered]@{ id=$id;year=[string]$variant.year;runtime=[string]$variant.runtime;files=@($files);hostVerification=$false;notes=@($variant.notes) }
}
$legalRecords = @('LICENSE','NOTICE') | ForEach-Object { $path=Join-Path $module $_; [ordered]@{name=$_;size=(Get-Item -LiteralPath $path).Length;sha256=(Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()} }
$schemaVersion = if ($sharedConverter) { 3 } else { 2 }
$bundle = [ordered]@{ schemaVersion=$schemaVersion;packageId='BrightVision.RevitExporter';packageVersion=[string]$manifest.packageVersion;productName='BV / BRIGHT VISION';license='Apache-2.0';copyrightOwner='BRIGHT VISION';legalNotices=@($legalRecords);variants=$variants }
[IO.File]::WriteAllText((Join-Path $module 'bundle.json'),($bundle | ConvertTo-Json -Depth 12),$utf8)
foreach ($name in @('Manage-BrightVisionPlugin.ps1','LegacyMigration.ps1','BridgeMigration.ps1','RevitHosts.ps1','Invoke-BrightVisionSetup.ps1','Collect-BrightVisionDiagnostics.ps1','README.md')) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $module $name) }
Copy-Item -LiteralPath $source -Destination (Join-Path $output 'exporter-build-manifest.json')
$zip = Join-Path $output 'Bright.Vision.module.zip'
$entries = @('payload','bundle.json','LICENSE','NOTICE','Manage-BrightVisionPlugin.ps1','LegacyMigration.ps1','BridgeMigration.ps1','RevitHosts.ps1','Invoke-BrightVisionSetup.ps1','Collect-BrightVisionDiagnostics.ps1','README.md') | ForEach-Object { Join-Path $module $_ }
Compress-Archive -LiteralPath $entries -DestinationPath $zip -CompressionLevel Optimal
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe = Join-Path $output 'Bright.Vision-Setup.exe'
$assemblyVersion = '{0}.{1}.{2}.{3}' -f $expectedVersion.Major,$expectedVersion.Minor,[Math]::Max(0,$expectedVersion.Build),[Math]::Max(0,$expectedVersion.Revision)
$setupSource = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'BrightVisionSetup.cs'))
foreach ($attribute in @('AssemblyVersion','AssemblyFileVersion','AssemblyInformationalVersion')) {
    $pattern = '(?m)^\[assembly: ' + $attribute + '\("[^"\r\n]+"\)\]\r?$'
    if ([regex]::Matches($setupSource,$pattern).Count -ne 1) { throw "Expected one installer $attribute attribute." }
    $value = if ($attribute -eq 'AssemblyInformationalVersion') { $ExpectedPackageVersion } else { $assemblyVersion }
    $setupSource = [regex]::Replace($setupSource,$pattern,('[assembly: ' + $attribute + '("' + $value + '")]'))
}
$setupSource = [regex]::Replace($setupSource,'(?<=Revit 插件安装 )\d+\.\d+\.\d+(?:\.\d+)?',$ExpectedPackageVersion)
$generatedSource = Join-Path $output 'BrightVisionSetup.generated.cs'
[IO.File]::WriteAllText($generatedSource,$setupSource,$utf8)
$arguments = @('/nologo','/target:winexe','/platform:anycpu','/optimize+','/codepage:65001',
    '/reference:System.dll','/reference:System.Core.dll','/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll','/reference:System.IO.Compression.dll','/reference:System.Web.Extensions.dll',
    "/win32manifest:$(Join-Path $PSScriptRoot 'BrightVisionSetup.manifest')", "/resource:$zip,BrightVision.Module.zip", "/out:$exe",$generatedSource)
$brandIcon = Join-Path $PSScriptRoot '..\bright-revit-exporter\assets\bright-vision.ico'
if (!(Test-Path -LiteralPath $brandIcon -PathType Leaf)) { throw 'Missing BRIGHT VISION icon; run tools/bim-viewer/scripts/build-brand-icon.mjs.' }
$arguments += '/win32icon:' + [IO.Path]::GetFullPath($brandIcon)
$brandHeader = Join-Path $PSScriptRoot '..\bright-revit-exporter\assets\identity\app-64.png'
if (!(Test-Path -LiteralPath $brandHeader -PathType Leaf)) { throw 'Missing BRIGHT VISION header; run tools/bim-viewer/scripts/build-brand-assets.mjs.' }
$arguments += '/resource:' + [IO.Path]::GetFullPath($brandHeader) + ',BrightVision.Brand.png'
& $compiler @arguments
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $exe)) { throw 'Installer compilation failed.' }
if ($sharedConverter -and (Get-Item -LiteralPath $exe).Length -gt 100MB) { throw 'Installer exceeds the 100 MiB limit supported by older update clients.' }
[pscustomobject]@{ Installer=$exe;SHA256=(Get-FileHash -LiteralPath $exe).Hash;SupportedYears=$years;Variants=@($built.id);Installed=$false }
