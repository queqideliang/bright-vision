#requires -Version 5.1
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$SnapshotPath,[Parameter(Mandatory=$true)][string]$OutputPath)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$module=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$workspace=[IO.Path]::GetFullPath((Join-Path $module '..\..'))
$output=[IO.Path]::GetFullPath($OutputPath)
if (!$output.StartsWith($workspace.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Sample output must stay in the workspace.' }
[void][IO.Directory]::CreateDirectory($output)
$framework=Join-Path $workspace 'tools\revit-reference-cache\framework\net45'
$fixture=Join-Path $output 'CivilBasicSampleFixture.dll'
$arguments=@('/nologo','/noconfig','/target:library','/platform:anycpu','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:'+$fixture))
foreach($name in @('mscorlib.dll','System.dll','System.Core.dll','System.IO.Compression.dll','System.Runtime.Serialization.dll','System.Xml.dll','System.Web.Extensions.dll','WindowsBase.dll','PresentationCore.dll','PresentationFramework.dll','System.Xaml.dll')) { $arguments+='/reference:'+(Join-Path $framework $name) }
foreach($name in @('BrandPixels.cs','Branding.cs','CivilQuantityModel.cs','CivilProject.cs','CivilWallRuleTemplates.cs','CivilProjectWindow.cs','CivilQuantityWindow.cs')) { $arguments+=Join-Path $module $name }
$arguments+=Join-Path $PSScriptRoot 'CivilBasicSampleFixture.cs'
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') @arguments
if($LASTEXITCODE -ne 0) { throw 'Sample fixture compilation failed.' }
$assembly=[Reflection.Assembly]::LoadFile($fixture)
$invoke=New-Object object[] 1; $invoke[0]=[string[]]@([IO.Path]::GetFullPath($SnapshotPath),$output)
try { $null=$assembly.GetType('CivilBasicSampleFixture',$true).GetMethod('Main',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,$invoke) }
catch { $failure=$_.Exception; while($failure.InnerException){$failure=$failure.InnerException}; throw $failure }
