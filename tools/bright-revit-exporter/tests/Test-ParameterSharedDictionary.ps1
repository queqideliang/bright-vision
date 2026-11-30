#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$OutputPath,
    [string]$ReferenceCache = (Join-Path $PSScriptRoot '..\..\revit-reference-cache')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath (Join-Path $output 'report.json')) { throw 'Choose a fresh output directory.' }
$null = [IO.Directory]::CreateDirectory($output)
$module = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$framework = Join-Path ([IO.Path]::GetFullPath($ReferenceCache)) 'framework\net45'
$sources = @('Json.cs','PackageWriter.cs','ExportCapacityPolicy.cs','RevitParameterDisplayCache.cs','RevitParameterReader.cs','ParameterSharedDictionary.cs') | ForEach-Object { Join-Path $module $_ }
$sources += @('ParameterReaderApiStubs.cs','ParameterSharedDictionaryFixture.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$sourceHashes = @($sources | ForEach-Object { [ordered]@{ name=[IO.Path]::GetFileName($_); sha256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() } })
$runs = @()
$failed = $false
foreach ($variant in @('legacy','2024')) {
    $folder = Join-Path $output $variant
    $null = [IO.Directory]::CreateDirectory($folder)
    $exe = Join-Path $folder 'ParameterSharedDictionaryFixture.exe'
    $arguments = @('/nologo','/noconfig','/target:exe','/platform:anycpu','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:' + $exe))
    if ($variant -eq '2024') { $arguments += '/define:REVIT_2024_OR_GREATER' }
    foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll','System.IO.Compression.dll','System.Web.Extensions.dll')) { $arguments += '/reference:' + (Join-Path $framework $name) }
    & (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') @arguments @sources
    if ($LASTEXITCODE -ne 0) { throw 'Shared dictionary fixture compilation failed.' }
    & $exe $folder
    if ($LASTEXITCODE -ne 0) { $failed = $true }
    $runs += [ordered]@{ variant=$variant; report=(Get-Content -LiteralPath (Join-Path $folder 'report.json') -Encoding UTF8 -Raw | ConvertFrom-Json) }
}
$report = [ordered]@{ result=$(if ($failed) { 'FAIL' } else { 'PASS' }); scope='Production parameter reader/shared dictionary/writer; fake Revit API; no native export or speed claim'; sourceFiles=$sourceHashes; runs=$runs }
[IO.File]::WriteAllText((Join-Path $output 'report.json'), ($report | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding($false)))
if ($failed) { throw 'Shared dictionary fixture failed; inspect report.json.' }
[pscustomobject]@{ Result='PASS'; Report=(Join-Path $output 'report.json'); ViewerFixture=(Join-Path $output '2024\indexed-fixture.zip'); ChunkFixture=(Join-Path $output '2024\indexed-chunks.zip') }
