#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$ReferenceCache=(Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'revit-reference-cache'),
    [Parameter(Mandatory=$true)][string]$OutputPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$moduleDirectory=[IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
$workspace=[IO.Path]::GetFullPath((Join-Path $moduleDirectory '..\..'))
$output=[IO.Path]::GetFullPath($OutputPath)
if(!$output.StartsWith($workspace.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Output must remain in the workspace.'}
if(Test-Path -LiteralPath $output){throw 'Use a new probe fixture output directory.'}
for($cursor=$output;$cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)){
    if((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Reparse fixture output refused.'}
}
[void][IO.Directory]::CreateDirectory($output)
$fixture=Join-Path $output 'RevitForecastProbeFixture.exe'
$framework=Join-Path ([IO.Path]::GetFullPath($ReferenceCache)) 'framework\net45'
$arguments=@('/nologo','/noconfig','/target:exe','/platform:anycpu','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:'+$fixture))
foreach($name in @('mscorlib.dll','System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll')){$arguments+='/reference:'+(Join-Path $framework $name)}
$sources=@('ExportForecast.cs','RevitExportForecast.cs','ExportOptions.cs')|ForEach-Object{Join-Path $moduleDirectory $_}
$sources+=@('RevitUiStubs.cs','RevitForecastProbeFixture.cs','RevitForecastProbeCliFixture.cs')|ForEach-Object{Join-Path $PSScriptRoot $_}
$records=@($sources|ForEach-Object{[ordered]@{path=$_;sha256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant()}})
$arguments+=$sources
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') @arguments
if($LASTEXITCODE -ne 0){throw 'Probe fixture compile failed.'}
& $fixture $output
if($LASTEXITCODE -ne 0){throw 'Probe fixture failed.'}
foreach($record in $records){if((Get-FileHash -LiteralPath $record.path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $record.sha256){throw 'Probe source changed during validation.'}}
$report=Get-Content -LiteralPath (Join-Path $output 'report.json') -Raw -Encoding UTF8|ConvertFrom-Json
[ordered]@{result='PASS';assertions=$report.assertions;scope=$report.scope;sources=$records;fixture=$fixture;fixtureSha256=(Get-FileHash -LiteralPath $fixture -Algorithm SHA256).Hash.ToLowerInvariant();revitHost=$false;desktopInput=$false;userHistoryWritten=$false}|ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $output 'build-validation.json') -Encoding UTF8
[pscustomobject]@{Result='PASS';Assertions=$report.assertions;Output=$output;Scope=$report.scope}
