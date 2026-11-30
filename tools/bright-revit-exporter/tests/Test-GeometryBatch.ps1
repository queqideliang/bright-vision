#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$OutputPath = (Join-Path $PSScriptRoot '..\artifacts\geometry-batch'),
    [string]$ReferenceCache = (Join-Path $PSScriptRoot '..\..\revit-reference-cache')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath (Join-Path $output 'report.json')) { throw 'Choose a new output directory; existing evidence is preserved.' }
$null = [IO.Directory]::CreateDirectory($output)
$source = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$framework = Join-Path ([IO.Path]::GetFullPath($ReferenceCache)) 'framework\net45'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$executable = Join-Path $output 'Bright.Vision.GeometryBatch.Tests.exe'
$arguments = @('/nologo','/noconfig','/target:exe','/platform:x64','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',"/out:$executable")
foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll','System.IO.Compression.dll')) { $arguments += "/reference:$(Join-Path $framework $name)" }
$sources = @('Json.cs','PackageWriter.cs','ExportCapacityPolicy.cs','GeometryBatchBuffer.cs','ExactVertexWeld.cs') | ForEach-Object { Join-Path $source $_ }
$sources += Join-Path $PSScriptRoot 'GeometryBatchFixture.cs'
$sourceHashes = @($sources | ForEach-Object { [ordered]@{ name = [IO.Path]::GetFileName($_); sha256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() } })
$arguments += $sources
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'Geometry batching test compilation failed.' }
$json = & $executable $output
if ($LASTEXITCODE -ne 0) { throw 'Geometry batching tests failed.' }
$value = $json | ConvertFrom-Json
if ($value.result -ne 'PASS') { throw 'Invalid geometry batching test report.' }
$value | Add-Member -NotePropertyName sourceFiles -NotePropertyValue $sourceHashes
[IO.File]::WriteAllText((Join-Path $output 'report.json'), ($value | ConvertTo-Json -Depth 10), (New-Object Text.UTF8Encoding($false)))
[pscustomobject]@{ Result = $value.result; Assertions = $value.assertions; Runs = $value.runs.Count; Report = (Join-Path $output 'report.json'); RevitLoaded = $false }
