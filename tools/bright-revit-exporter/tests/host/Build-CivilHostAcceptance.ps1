#requires -Version 5.1
[CmdletBinding()]
param([string]$OutputPath=(Join-Path $PSScriptRoot 'artifacts\civil-2020'))
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$workspace=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..'))
$output=[IO.Path]::GetFullPath($OutputPath)
if(!$output.StartsWith($workspace.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Test build output must remain in this workspace.' }
$framework='C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$revit=(Join-Path $env:ProgramFiles 'Autodesk\Revit 2020')
$source=Join-Path $PSScriptRoot 'CivilHostAcceptanceApp.cs'
$references=@((Join-Path $revit 'RevitAPI.dll'),(Join-Path $revit 'RevitAPIUI.dll'))
foreach($name in @('mscorlib.dll','System.dll','System.Core.dll','System.Web.Extensions.dll')) { $references+=Join-Path $framework $name }
[void][IO.Directory]::CreateDirectory($output)
$dll=Join-Path $output 'Bright.Vision.CivilHostAcceptance.dll'
$arguments=@('/nologo','/noconfig','/target:library','/platform:x64','/langversion:5','/optimize+','/codepage:65001','/nostdlib+',('/out:'+$dll))
$arguments+=@($references|ForEach-Object {'/reference:'+$_});$arguments+=$source
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') @arguments
if($LASTEXITCODE -ne 0) { throw 'Civil SDK acceptance driver failed to compile.' }
$manifest=[ordered]@{testOnly=$true;registered=$false;sourcePath=$source;sourceSha256=(Get-FileHash -LiteralPath $source).Hash.ToLowerInvariant();assemblyPath=$dll;assemblySha256=(Get-FileHash -LiteralPath $dll).Hash.ToLowerInvariant();api=@($references[0..1]|ForEach-Object {[ordered]@{path=$_;sha256=(Get-FileHash -LiteralPath $_).Hash.ToLowerInvariant()}})}
[IO.File]::WriteAllText((Join-Path $output 'build-manifest.json'),($manifest|ConvertTo-Json -Depth 6),(New-Object Text.UTF8Encoding($false)))
[pscustomobject]@{Result='Built';Driver=$dll;SHA256=$manifest.assemblySha256;Registered=$false}
