#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$OutputPath,
    [string]$ReferenceCache = (Join-Path $PSScriptRoot '..\..\revit-reference-cache')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$OutputPath) { $OutputPath = Join-Path $PSScriptRoot ('..\artifacts\tests\large-polymesh-' + [guid]::NewGuid().ToString('N')) }
$output = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath (Join-Path $output 'report.json')) { throw 'Choose a new output directory; existing evidence is preserved.' }
$null = [IO.Directory]::CreateDirectory($output)
$source = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$framework = Join-Path ([IO.Path]::GetFullPath($ReferenceCache)) 'framework\net45'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$executable = Join-Path $output 'LargePolymeshReplayFixture.exe'
$arguments = @('/nologo','/noconfig','/target:exe','/platform:x64','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:' + $executable))
foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll','System.IO.Compression.dll','System.Web.Extensions.dll')) { $arguments += '/reference:' + (Join-Path $framework $name) }
$sources = @('Json.cs','PackageWriter.cs','ExportCapacityPolicy.cs','GeometryBatchBuffer.cs','ExactVertexWeld.cs') | ForEach-Object { Join-Path $source $_ }
$sources += Join-Path $PSScriptRoot 'LargePolymeshReplayFixture.cs'
$sourceHashes = @($sources | ForEach-Object { [ordered]@{ name=[IO.Path]::GetFileName($_); sha256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() } })
$arguments += $sources
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'Large polymesh replay compilation failed.' }
& $executable $output
if ($LASTEXITCODE -ne 0) { throw 'Large polymesh replay failed.' }
$reportPath = Join-Path $output 'report.json'
$report = Get-Content -LiteralPath $reportPath -Encoding UTF8 -Raw | ConvertFrom-Json
$report | Add-Member -NotePropertyName sourceFiles -NotePropertyValue $sourceHashes
[IO.File]::WriteAllText($reportPath, ($report | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding($false)))
[pscustomobject]@{ Result=$report.result; InputPolymeshes=$report.inputPolymeshes; OutputNodes=$report.outputNodes; ZipBytes=$report.zipBytes; Report=$reportPath }
