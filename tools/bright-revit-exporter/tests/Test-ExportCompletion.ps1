#requires -Version 5.1
[CmdletBinding()]
param([string]$OutputPath='')
$ErrorActionPreference='Stop'
$module=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (!$OutputPath) { $OutputPath=Join-Path $module ('artifacts\tests\export-completion-'+[guid]::NewGuid().ToString('N')) }
$output=[IO.Path]::GetFullPath($OutputPath)
$workspace=[IO.Path]::GetFullPath((Join-Path $module '..\..'))
if (!$output.StartsWith($workspace.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Fixture output must be in the workspace.' }
if (Test-Path -LiteralPath $output) { throw 'Use a fresh output directory.' }
[void][IO.Directory]::CreateDirectory($output)
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$dll=Join-Path $output 'ExportCompletionFixture.dll'
$arguments=@('/nologo','/noconfig','/target:library','/platform:anycpu','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:'+$dll))
foreach($name in @('mscorlib.dll','System.dll','System.Core.dll','System.IO.Compression.dll','WindowsBase.dll','PresentationCore.dll','PresentationFramework.dll','System.Xaml.dll','System.Windows.Forms.dll')) {
    $reference=Join-Path $framework $name
    if (!(Test-Path -LiteralPath $reference)) { $reference=Join-Path (Join-Path $framework 'WPF') $name }
    $arguments+='/reference:'+$reference
}
foreach($name in @('Json.cs','PackageWriter.cs','ExportCapacityPolicy.cs','BrandPixels.cs','Branding.cs','ExportStatistics.cs','LocalViewerLauncher.cs','ExportCompletionWindow.cs')) { $arguments+=Join-Path $module $name }
$arguments+=Join-Path $PSScriptRoot 'ExportCompletionFixture.cs'
& (Join-Path $framework 'csc.exe') @arguments
if ($LASTEXITCODE-ne0) { throw 'Completion fixture compile failed.' }
$assembly=[Reflection.Assembly]::LoadFile($dll)
$invoke=New-Object object[] 1; $invoke[0]=[string[]]@($output)
try { $result=$assembly.GetType('ExportCompletionFixture',$true).GetMethod('Main',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,$invoke); if($result-ne0){throw 'Fixture failed.'} }
catch { $failure=$_.Exception; while($failure.InnerException){$failure=$failure.InnerException}; throw $failure }
Write-Output $output
