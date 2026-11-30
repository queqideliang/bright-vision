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
$framework = Join-Path ([IO.Path]::GetFullPath($ReferenceCache)) 'framework\net45'
if (!$OutputPath) { $OutputPath = Join-Path $moduleDirectory ('artifacts\tests\export-forecast-' + [guid]::NewGuid().ToString('N')) }
$testOutput = [IO.Path]::GetFullPath($OutputPath)
if (!$testOutput.StartsWith($workspace.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Forecast test output must remain within the workspace.' }
for ($cursor=$testOutput; $cursor; $cursor=[IO.Path]::GetDirectoryName($cursor)) {
    if ((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Reparse test output refused.' }
}
if (Test-Path -LiteralPath $testOutput) { throw 'Use a fresh output directory to preserve earlier evidence.' }
[void][IO.Directory]::CreateDirectory($testOutput)
$fixture = Join-Path $testOutput 'ExportForecastFixture.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$arguments = @('/nologo','/noconfig','/target:exe','/platform:anycpu','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:' + $fixture))
foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll')) { $arguments += '/reference:' + (Join-Path $framework $name) }
$sources = @((Join-Path $moduleDirectory 'ExportForecast.cs'), (Join-Path $PSScriptRoot 'ExportForecastFixture.cs'))
$records = @($sources | ForEach-Object { [ordered]@{ path=$_;sha256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() } })
$arguments += $sources
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'Export forecast fixture C# 5 compilation failed.' }
& $fixture $testOutput
if ($LASTEXITCODE -ne 0) { throw 'Export forecast fixture failed.' }
foreach ($record in $records) { if ((Get-FileHash -LiteralPath $record.path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $record.sha256) { throw 'Forecast source changed during validation.' } }
$report = Get-Content -LiteralPath (Join-Path $testOutput 'report.json') -Encoding UTF8 -Raw | ConvertFrom-Json
[ordered]@{result='PASS';assertions=$report.assertions;scope=$report.scope;sources=$records;fixture=$fixture;fixtureSha256=(Get-FileHash -LiteralPath $fixture -Algorithm SHA256).Hash.ToLowerInvariant();nativeDesktopInput=$false;revitApiUsed=$false;userHistoryWritten=$false} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $testOutput 'build-validation.json') -Encoding UTF8
[pscustomobject]@{Result='PASS';Assertions=$report.assertions;Output=$testOutput;Scope=$report.scope}
