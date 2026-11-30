#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$ReferenceCache,
    [string]$OutputPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$moduleDirectory = [IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
$workspace = [IO.Path]::GetFullPath((Join-Path $moduleDirectory '..\..'))
if (!$ReferenceCache) { $ReferenceCache = Join-Path (Split-Path $moduleDirectory -Parent) 'revit-reference-cache' }
$frameworkDirectory = Join-Path ([IO.Path]::GetFullPath($ReferenceCache)) 'framework\net45'
if (!$OutputPath) { $OutputPath = Join-Path $moduleDirectory ('artifacts\tests\export-progress-ui-' + [guid]::NewGuid().ToString('N')) }
$testOutput = [IO.Path]::GetFullPath($OutputPath)
if (!$testOutput.StartsWith($workspace.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Progress UI test output must remain within the workspace.' }
for ($cursor = $testOutput; $cursor; $cursor = [IO.Path]::GetDirectoryName($cursor)) {
    if ((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Reparse test output refused.' }
}
if (Test-Path -LiteralPath $testOutput) { throw 'Use a fresh output directory to preserve earlier evidence.' }
[void][IO.Directory]::CreateDirectory($testOutput)
$fixture = Join-Path $testOutput 'ExportProgressWindowFixture.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$arguments = @('/nologo','/noconfig','/target:exe','/platform:anycpu','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:' + $fixture))
foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll','WindowsBase.dll','PresentationCore.dll','PresentationFramework.dll','System.Xaml.dll')) { $arguments += '/reference:' + (Join-Path $frameworkDirectory $name) }
$sources = @((Join-Path $moduleDirectory 'Json.cs'), (Join-Path $moduleDirectory 'ExportForecast.cs'), (Join-Path $moduleDirectory 'ExportTelemetry.cs'), (Join-Path $moduleDirectory 'ExportProgressWindow.cs'), (Join-Path $PSScriptRoot 'ExportProgressWindowFixture.cs'))
$records = @($sources | ForEach-Object { [ordered]@{ path=$_; sha256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() } })
$arguments += $sources
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'Export progress UI fixture C# 5 compilation failed.' }
& $fixture $testOutput
if ($LASTEXITCODE -ne 0) { throw 'Export progress UI fixture failed.' }
foreach ($record in $records) { if ((Get-FileHash -LiteralPath $record.path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $record.sha256) { throw 'Progress UI source changed during validation.' } }
$report = Get-Content -LiteralPath (Join-Path $testOutput 'report.json') -Raw -Encoding UTF8 | ConvertFrom-Json
[ordered]@{ result='PASS'; assertions=$report.assertions; scope=$report.scope; sources=$records; fixture=$fixture; fixtureSha256=(Get-FileHash -LiteralPath $fixture -Algorithm SHA256).Hash.ToLowerInvariant(); uiShown=$false; nativeDesktopInput=$false; revitApiUsed=$false } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $testOutput 'build-validation.json') -Encoding UTF8
[pscustomobject]@{ Result='PASS'; Assertions=$report.assertions; Output=$testOutput; UiShown=$false }
