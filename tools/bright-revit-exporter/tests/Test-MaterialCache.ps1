#requires -Version 5.1
[CmdletBinding()]
param([string]$OutputPath = (Join-Path $PSScriptRoot ('..\artifacts\material-cache-' + [guid]::NewGuid().ToString('N'))))
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$module = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$output = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath $output) { throw 'Use a fresh fixture directory to preserve earlier evidence.' }
[void][IO.Directory]::CreateDirectory($output)
$sourcePath = Join-Path $module 'RevitApp.cs'
$source = [IO.File]::ReadAllText($sourcePath)
$start = $source.IndexOf('        private string ResolveMaterial(Document owner, MaterialNode node)', [StringComparison]::Ordinal)
$end = $source.IndexOf('        public void OnPolymesh(', $start, [StringComparison]::Ordinal)
if ($start -lt 0 -or $end -le $start) { throw 'Cannot locate production ResolveMaterial body.' }
$method = $source.Substring($start, $end - $start)
$harness = 'using System; using System.Collections.Generic; using System.Diagnostics; using System.Globalization; using BrightVision.Export; namespace BrightVision.Revit { internal sealed partial class ExportContext {' + [Environment]::NewLine + $method + '} }'
$harnessPath = Join-Path $output 'ProductionResolveMaterial.cs'
[IO.File]::WriteAllText($harnessPath, $harness, (New-Object Text.UTF8Encoding($false)))
$sources = @((Join-Path $module 'MaterialCache.cs'), (Join-Path $module 'Json.cs'), (Join-Path $PSScriptRoot 'MaterialCacheFixture.cs'), $harnessPath)
$exe = Join-Path $output 'MaterialCacheFixture.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /target:exe /optimize+ /codepage:65001 /langversion:5 ("/out:" + $exe) @sources
if ($LASTEXITCODE -ne 0) { throw 'Material cache fixture compile failed.' }
$result = & $exe
if ($LASTEXITCODE -ne 0) { throw 'Material cache fixture failed.' }
$records = @($sources | ForEach-Object { [ordered]@{ path = $_; sha256 = (Get-FileHash -LiteralPath $_).Hash.ToLowerInvariant() } })
$report = [ordered]@{ result = 'PASS'; assertions = $result; scope = 'Actual ResolveMaterial method and final appearance cache; attachment/API substitutes; no native Revit host'; sources = $records }
[IO.File]::WriteAllText((Join-Path $output 'report.json'), ($report | ConvertTo-Json -Depth 5), (New-Object Text.UTF8Encoding($false)))
$result
