#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$ReferenceCache = (Join-Path $PSScriptRoot '..\..\revit-reference-cache'),
    [string]$RevitApiPath = (Join-Path $env:ProgramFiles 'Autodesk\Revit 2018\RevitAPI.dll'),
    [string]$OutputPath = (Join-Path $PSScriptRoot ('..\artifacts\mesh-stream-' + [guid]::NewGuid().ToString('N'))),
    [switch]$TelemetryOnly
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$production=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$output=[IO.Path]::GetFullPath($OutputPath)
[void][IO.Directory]::CreateDirectory($output)
$framework=Join-Path ([IO.Path]::GetFullPath($ReferenceCache)) 'framework\net45'
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$assembly=Join-Path $output 'RevitMeshStreamFixture.exe'
$fixtureSources=@((Join-Path $production 'Json.cs'),(Join-Path $production 'NativeFaceResultCache.cs'),(Join-Path $production 'RevitMeshStream.cs'),(Join-Path $PSScriptRoot 'RevitMeshStreamFixture.cs'))
$records=@($fixtureSources|ForEach-Object {[ordered]@{path=$_;sha256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant()}})
$common=@('/nologo','/noconfig','/platform:x64','/optimize+','/codepage:65001','/langversion:5','/nostdlib+')
foreach($name in @('mscorlib.dll','System.dll','System.Core.dll')){$common+='/reference:'+(Join-Path $framework $name)}
$arguments=$common+@('/target:exe',('/out:'+$assembly))+$fixtureSources
& $compiler @arguments
if($LASTEXITCODE-ne0){throw 'Mesh stream substitute fixture compilation failed.'}
$fixtureReport=Join-Path $output 'fixture-report.json'
if($TelemetryOnly){& $assembly $fixtureReport '--telemetry-only'}else{& $assembly $fixtureReport}
if($LASTEXITCODE-ne0){throw 'Mesh stream fixture failed.'}
foreach($record in $records){if((Get-FileHash -LiteralPath $record.path -Algorithm SHA256).Hash.ToLowerInvariant()-cne$record.sha256){throw 'Source changed during fixture run.'}}
$realSources=@((Join-Path $production 'RevitMeshStream.cs'),(Join-Path $production 'NativeFaceMeshOptimizer.cs'),(Join-Path $production 'NativeFaceResultCache.cs'))
$realRecords=@($realSources|ForEach-Object {[ordered]@{path=$_;sha256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant()}})
$realAssembly=Join-Path $output 'Bright.Vision.MeshStream.Revit2018.dll'
$arguments=$common+@('/target:library',('/out:'+$realAssembly),('/reference:'+$RevitApiPath))+$realSources
& $compiler @arguments
if($LASTEXITCODE-ne0){throw 'Mesh stream/optimizer actual Revit2018 API compilation failed.'}
foreach($record in $realRecords){if((Get-FileHash -LiteralPath $record.path -Algorithm SHA256).Hash.ToLowerInvariant()-cne$record.sha256){throw 'Source changed during actual API compilation.'}}
$result=Get-Content -LiteralPath $fixtureReport -Raw -Encoding UTF8|ConvertFrom-Json
$report=[ordered]@{schema='BV.RevitMeshStreamProductionTest/1';result='PASS';checks=$result.checks;telemetryOnly=[bool]$TelemetryOnly;sources=$records;fixtureReport=$fixtureReport;fixtureAssemblySha256=(Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash.ToLowerInvariant();actualApiCompilation=[ordered]@{target='Revit2018/net45/CSharp5';api=$RevitApiPath;apiSha256=(Get-FileHash -LiteralPath $RevitApiPath -Algorithm SHA256).Hash.ToLowerInvariant();sources=$realRecords;assemblySha256=(Get-FileHash -LiteralPath $realAssembly -Algorithm SHA256).Hash.ToLowerInvariant()};nativeHostExecuted=$false;apiAndOptimizerSubstitutesUsedForBehaviorTests=$true;revitAppOrBuildModified=$false}
$reportPath=Join-Path $output 'report.json'
[IO.File]::WriteAllText($reportPath,($report|ConvertTo-Json -Depth 10),(New-Object Text.UTF8Encoding($false)))
[pscustomobject]@{Result='PASS';Checks=$result.checks;Report=$reportPath;ActualRevit2018ApiCompilation='PASS';NativeHostExecuted=$false}
