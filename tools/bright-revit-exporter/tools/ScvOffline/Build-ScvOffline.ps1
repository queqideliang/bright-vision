#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$ConverterPath,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [string]$ReferenceCache
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$exporter = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if (!$ReferenceCache) { $ReferenceCache = Join-Path (Split-Path $exporter -Parent) 'revit-reference-cache' }
$source = (Resolve-Path -LiteralPath $ConverterPath).ProviderPath
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Supply a new directory.' }
[void][IO.Directory]::CreateDirectory($output)
$exe = Join-Path $output 'Bright.Vision.Scv.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$arguments = @('/nologo','/noconfig','/target:exe','/platform:x64','/optimize+','/codepage:65001','/langversion:5','/nostdlib+','/nowarn:0649',('/out:' + $exe),('/win32icon:' + (Join-Path $exporter 'assets\bright-vision.ico')))
foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll','System.Drawing.dll','System.Windows.Forms.dll')) {
    $arguments += '/reference:' + (Join-Path $ReferenceCache ('framework\net45\' + $name))
}
foreach ($file in @('Json.cs','ScvConversionRunner.cs')) { $arguments += Join-Path $exporter $file }
$arguments += Join-Path $PSScriptRoot 'ScvOffline.cs'
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'SCV offline tool compilation failed.' }
foreach ($name in @('Bright.Vision.Converter.node.exe','Bright.Vision.Converter.cjs','Bright.Vision.Converter.json','Bright.Vision.Converter.LICENSE')) {
    $item = Get-Item -LiteralPath (Join-Path $source $name)
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Invalid converter file: $name" }
    Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $output $name)
}
& $exe --check
if ($LASTEXITCODE -ne 0) { throw 'Converter integrity check failed.' }
[pscustomobject]@{Executable=$exe; SHA256=(Get-FileHash -LiteralPath $exe).Hash; Installed=$false}
