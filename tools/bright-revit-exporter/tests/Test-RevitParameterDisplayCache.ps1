#requires -Version 5.1
[CmdletBinding()]
param([string]$OutputPath = (Join-Path $PSScriptRoot ('..\artifacts\parameter-display-cache-' + [guid]::NewGuid().ToString('N'))))
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$module=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$workspace=[IO.Path]::GetFullPath((Join-Path $module '..\..'))
$output=[IO.Path]::GetFullPath($OutputPath)
if(!$output.StartsWith($workspace.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Fixture output must remain within the workspace.'}
for($cursor=$output;$cursor;$cursor=[IO.Path]::GetDirectoryName($cursor)){
    if((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Reparse test output refused.'}
}
if(Test-Path -LiteralPath $output){throw 'Use a fresh fixture directory.'}
[void][IO.Directory]::CreateDirectory($output)
$helper=Join-Path $module 'RevitParameterDisplayCache.cs'
$sources=@($helper,(Join-Path $PSScriptRoot 'RevitParameterDisplayCacheApiStubs.cs'),(Join-Path $PSScriptRoot 'RevitParameterDisplayCacheFixture.cs'))
$records=@($sources | ForEach-Object {[ordered]@{path=$_;sha256=(Get-FileHash -LiteralPath $_).Hash.ToLowerInvariant()}})
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$framework=Join-Path $workspace 'tools\revit-reference-cache\framework\net45'
$common=@('/nologo','/noconfig','/platform:x64','/optimize+','/codepage:65001','/langversion:5','/nostdlib+')
foreach($name in @('mscorlib.dll','System.dll','System.Core.dll')){$common+='/reference:'+(Join-Path $framework $name)}
$results=@()
foreach($mode in @('integer-id','value-id')) {
    $fixture=Join-Path $output ('ParameterDisplayCache-'+$mode+'.exe');$report=Join-Path $output ($mode+'-report.json')
    $arguments=$common+@('/target:exe',('/out:'+$fixture))
    if($mode -eq 'value-id'){$arguments+='/define:REVIT_2024_OR_GREATER'}
    $arguments+=$sources
    & $compiler @arguments
    if($LASTEXITCODE -ne 0){throw 'Parameter cache fixture compilation failed.'}
    & $fixture $report
    if($LASTEXITCODE -ne 0){throw 'Parameter cache fixture failed.'}
    $result=Get-Content -LiteralPath $report -Encoding UTF8 -Raw | ConvertFrom-Json
    $results+=[ordered]@{mode=$mode;result=$result.result;assertions=$result.assertions;report=$report;fixtureSha256=(Get-FileHash -LiteralPath $fixture).Hash.ToLowerInvariant()}
}
$apiResults=@()
foreach($api in @((Join-Path $env:ProgramFiles 'Autodesk\Revit 2018\RevitAPI.dll'),(Join-Path $env:ProgramFiles 'Autodesk\Revit 2020\RevitAPI.dll'))) {
    $year=if($api.Contains('revit2018')){'2018'}else{'2020'};$dll=Join-Path $output ('ParameterDisplayCache-Revit'+$year+'.dll')
    $arguments=$common+@('/target:library',('/out:'+$dll),('/reference:'+$api),$helper)
    & $compiler @arguments
    if($LASTEXITCODE -ne 0){throw 'Parameter cache actual Revit API compilation failed.'}
    $apiResults+=[ordered]@{year=$year;result='PASS';apiSha256=(Get-FileHash -LiteralPath $api).Hash.ToLowerInvariant();assemblySha256=(Get-FileHash -LiteralPath $dll).Hash.ToLowerInvariant()}
}
foreach($record in $records){if((Get-FileHash -LiteralPath $record.path).Hash.ToLowerInvariant() -ne $record.sha256){throw 'Source changed during validation.'}}
$validation=[ordered]@{result='PASS';fixtures=$results;actualApiCompile=$apiResults;sources=$records;nativeHostExecuted=$false;scope='Pure/API-substitute cache behavior and actual 2018/2020 compilation; modern Value branch substitute only, no host benchmark or formatting equivalence acceptance.'}
[IO.File]::WriteAllText((Join-Path $output 'build-validation.json'),($validation | ConvertTo-Json -Depth 7),(New-Object Text.UTF8Encoding($false)))
$validation | ConvertTo-Json -Depth 5
