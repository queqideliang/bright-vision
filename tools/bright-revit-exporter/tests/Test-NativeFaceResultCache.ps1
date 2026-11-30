#requires -Version 5.1
[CmdletBinding()]
param([string]$OutputPath = (Join-Path $PSScriptRoot ('..\artifacts\native-face-cache-' + [guid]::NewGuid().ToString('N'))))
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$module=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$workspace=[IO.Path]::GetFullPath((Join-Path $module '..\..'))
$output=[IO.Path]::GetFullPath($OutputPath)
if(!$output.StartsWith($workspace.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Fixture output must remain within the workspace.'}
for($cursor=$output;$cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)){
    if((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Reparse test output refused.'}
}
if(Test-Path -LiteralPath $output){throw 'Use a fresh fixture directory to preserve prior evidence.'}
[void][IO.Directory]::CreateDirectory($output)
$fixture=Join-Path $output 'NativeFaceResultCacheFixture.exe'
$sources=@((Join-Path $module 'NativeFaceResultCache.cs'),(Join-Path $PSScriptRoot 'NativeFaceResultCacheFixture.cs'))
$records=@($sources | ForEach-Object {[ordered]@{path=$_;sha256=(Get-FileHash -LiteralPath $_).Hash.ToLowerInvariant()}})
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$framework=Join-Path $workspace 'tools\revit-reference-cache\framework\net45'
$arguments=@('/nologo','/noconfig','/target:exe','/platform:x64','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:'+$fixture))
foreach($name in @('mscorlib.dll','System.dll','System.Core.dll')){$arguments+='/reference:'+(Join-Path $framework $name)}
$arguments+=$sources
& $compiler @arguments
if($LASTEXITCODE -ne 0){throw 'Native face cache fixture compilation failed.'}
$report=Join-Path $output 'report.json'
& $fixture $report
if($LASTEXITCODE -ne 0){throw 'Native face cache fixture failed.'}
foreach($record in $records){if((Get-FileHash -LiteralPath $record.path).Hash.ToLowerInvariant() -ne $record.sha256){throw 'Source changed during validation.'}}
$result=Get-Content -LiteralPath $report -Encoding UTF8 -Raw | ConvertFrom-Json
if($result.result -ne 'PASS'){throw 'Unexpected fixture result.'}
$validation=[ordered]@{result='PASS';assertions=$result.assertions;sources=$records;fixtureSha256=(Get-FileHash -LiteralPath $fixture).Hash.ToLowerInvariant();report=$report;nativeHostExecuted=$false;productBuildModified=$false;scope=$result.scope}
[IO.File]::WriteAllText((Join-Path $output 'build-validation.json'),($validation | ConvertTo-Json -Depth 5),(New-Object Text.UTF8Encoding($false)))
[pscustomobject]@{Result='PASS';Assertions=$result.assertions;Report=$report;NativeHostExecuted=$false}
