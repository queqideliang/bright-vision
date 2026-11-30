#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$ReferenceCache = (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'revit-reference-cache'),
    [string]$OutputPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$moduleDirectory = [IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
$frameworkDirectory = Join-Path ([IO.Path]::GetFullPath($ReferenceCache)) 'framework\net45'
if (!$OutputPath) { $OutputPath = Join-Path $moduleDirectory ('artifacts\tests\large-writer-' + [guid]::NewGuid().ToString('N')) }
$testOutput = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath (Join-Path $testOutput 'report.json')) { throw 'Choose a new output directory; existing test evidence is preserved.' }
[void][IO.Directory]::CreateDirectory($testOutput)
$fixture = Join-Path $testOutput 'LargeExportWriterFixture.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$arguments = @('/nologo','/noconfig','/target:exe','/platform:anycpu','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:' + $fixture))
foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll','System.IO.Compression.dll','System.Web.Extensions.dll')) { $arguments += '/reference:' + (Join-Path $frameworkDirectory $name) }
$sources = @('Json.cs','PackageWriter.cs','ExportCapacityPolicy.cs') | ForEach-Object { Join-Path $moduleDirectory $_ }
$sources += Join-Path $PSScriptRoot 'LargeExportWriterFixture.cs'
$sourceHashes = @($sources | ForEach-Object { [ordered]@{ name=[IO.Path]::GetFileName($_); sha256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() } })
$arguments += $sources
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'Large-export writer fixture compilation failed.' }
& $fixture $testOutput
$fixtureExitCode = $LASTEXITCODE
$reportPath = Join-Path $testOutput 'report.json'
if (Test-Path -LiteralPath $reportPath) {
    $report = Get-Content -LiteralPath $reportPath -Encoding UTF8 -Raw | ConvertFrom-Json
    $report | Add-Member -NotePropertyName sourceFiles -NotePropertyValue $sourceHashes
    [IO.File]::WriteAllText($reportPath, ($report | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding($false)))
}
if ($fixtureExitCode -ne 0) { throw 'Large-export writer fixture failed; inspect report.json.' }
[pscustomobject]@{ Result='PASS'; Fixture=$fixture; Report=(Join-Path $testOutput 'report.json'); Scope='Production writer, C# 5, no Revit; boundary counters and reported ZIP length injected without large files.' }
