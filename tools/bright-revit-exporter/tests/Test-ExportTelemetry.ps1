#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$ReferenceCache = (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'revit-reference-cache'),
    [string]$OutputPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$moduleDirectory = [IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
$workspace = [IO.Path]::GetFullPath((Join-Path $moduleDirectory '..\..'))
$frameworkDirectory = Join-Path ([IO.Path]::GetFullPath($ReferenceCache)) 'framework\net45'
if (!$OutputPath) { $OutputPath = Join-Path $moduleDirectory ('artifacts\tests\export-telemetry-' + [guid]::NewGuid().ToString('N')) }
$testOutput = [IO.Path]::GetFullPath($OutputPath)
if (!$testOutput.StartsWith($workspace.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Telemetry test output must remain within the workspace.' }
for ($cursor = $testOutput; $cursor; $cursor = [IO.Path]::GetDirectoryName($cursor)) {
    if ((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Reparse test output refused.' }
}
if (Test-Path -LiteralPath $testOutput) { throw 'Use a fresh output directory to preserve earlier evidence.' }
[void][IO.Directory]::CreateDirectory($testOutput)
$fixture = Join-Path $testOutput 'ExportTelemetryFixture.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$arguments = @('/nologo','/noconfig','/target:exe','/platform:anycpu','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:' + $fixture))
foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll','System.Web.Extensions.dll')) { $arguments += '/reference:' + (Join-Path $frameworkDirectory $name) }
$sources = @((Join-Path $moduleDirectory 'Json.cs'), (Join-Path $moduleDirectory 'ExportTelemetry.cs'), (Join-Path $PSScriptRoot 'ExportTelemetryFixture.cs'))
$records = @($sources | ForEach-Object { [ordered]@{ path=$_; sha256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() } })
$arguments += $sources
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'Export telemetry fixture C# 5 compilation failed.' }
& $fixture $testOutput
if ($LASTEXITCODE -ne 0) { throw 'Export telemetry fixture failed.' }
foreach ($record in $records) { if ((Get-FileHash -LiteralPath $record.path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $record.sha256) { throw 'Telemetry source changed during validation.' } }
$report = Get-Content -LiteralPath (Join-Path $testOutput 'report.json') -Raw -Encoding UTF8 | ConvertFrom-Json
[ordered]@{ result='PASS'; assertions=$report.assertions; scope=$report.scope; sources=$records; fixture=$fixture; fixtureSha256=(Get-FileHash -LiteralPath $fixture -Algorithm SHA256).Hash.ToLowerInvariant(); nativeDesktopInput=$false; revitApiUsed=$false } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $testOutput 'build-validation.json') -Encoding UTF8
[pscustomobject]@{ Result='PASS'; Assertions=$report.assertions; Output=$testOutput; Scope=$report.scope }
