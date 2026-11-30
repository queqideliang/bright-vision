#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$OutputPath=(Join-Path $PSScriptRoot 'artifacts\civil-project-2020'),
    [string]$RevitPath=(Join-Path $env:ProgramFiles 'Autodesk\Revit 2020')
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$workspace=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..'))
$output=[IO.Path]::GetFullPath($OutputPath)
if(!$output.StartsWith($workspace.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Test build output must remain in this workspace.' }
$cursor=$output
while($cursor) {
    if((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw ('Reparse build output path: '+$cursor) }
    $parent=[IO.Path]::GetDirectoryName($cursor);if($parent -eq $cursor) { break };$cursor=$parent
}
$framework='C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$source=Join-Path $PSScriptRoot 'CivilProjectHostAcceptanceApp.cs'
$references=@((Join-Path $RevitPath 'RevitAPI.dll'),(Join-Path $RevitPath 'RevitAPIUI.dll'))
foreach($name in @('mscorlib.dll','System.dll','System.Core.dll','System.Web.Extensions.dll')) { $references+=Join-Path $framework $name }
foreach($reference in $references) { if(!(Test-Path -LiteralPath $reference -PathType Leaf)) { throw ('Missing acceptance compile reference: '+$reference) } }
$sourceSha256=(Get-FileHash -LiteralPath $source).Hash.ToLowerInvariant()
[void][IO.Directory]::CreateDirectory($output)
$dll=Join-Path $output 'Bright.Vision.CivilProjectHostAcceptance.dll'
$arguments=@('/nologo','/noconfig','/target:library','/platform:x64','/langversion:5','/optimize+','/codepage:65001','/nostdlib+',('/out:'+$dll))
$arguments+=@($references|ForEach-Object {'/reference:'+$_});$arguments+=$source
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') @arguments
if($LASTEXITCODE -ne 0) { throw 'Civil project SDK acceptance driver failed to compile.' }
if((Get-FileHash -LiteralPath $source).Hash.ToLowerInvariant() -ne $sourceSha256) { throw 'Acceptance source changed during compilation; do not use this build.' }
$sourceArchive=Join-Path $output 'CivilProjectHostAcceptanceApp.cs'
[IO.File]::WriteAllBytes($sourceArchive,[IO.File]::ReadAllBytes($source))
if((Get-FileHash -LiteralPath $sourceArchive).Hash.ToLowerInvariant() -ne $sourceSha256) { throw 'Acceptance source archive differs from compiled source.' }
$manifest=[ordered]@{
    testOnly=$true;registered=$false;startedRevit=$false;expectedProductionVersion='1.6.0.0';targetHost='Revit 2020 / .NET Framework 4.8 SDK test driver'
    sourcePath=$sourceArchive;editableSourcePath=$source;sourceSha256=$sourceSha256;assemblyPath=$dll;assemblySha256=(Get-FileHash -LiteralPath $dll).Hash.ToLowerInvariant()
    fullClassName='BrightVision.CivilProjectHostAcceptance.App'
    configurationEnvironment='BV_CIVIL_PROJECT_ACCEPTANCE_CONFIG';nonceEnvironment='BV_CIVIL_PROJECT_ACCEPTANCE_RUN_ID'
    api=@($references[0..1]|ForEach-Object {[ordered]@{path=$_;sha256=(Get-FileHash -LiteralPath $_).Hash.ToLowerInvariant()}})
}
[IO.File]::WriteAllText((Join-Path $output 'build-manifest.json'),($manifest|ConvertTo-Json -Depth 6),(New-Object Text.UTF8Encoding($false)))
[pscustomobject]@{Result='Built';Driver=$dll;SHA256=$manifest.assemblySha256;Registered=$false;StartedRevit=$false}
