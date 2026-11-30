#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$ConverterPath,
    [Parameter(Mandatory=$true)][string]$ModelZip,
    [string]$ReferenceCache = (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'revit-reference-cache')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$moduleDirectory = Split-Path $PSScriptRoot -Parent
$output = Join-Path $moduleDirectory ('artifacts\tests\scv-conversion-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($output)
$fixture = Join-Path $output 'ScvConversionFixture.exe'
$arguments = @('/nologo','/noconfig','/target:exe','/platform:x64','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:' + $fixture))
foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll')) {
    $arguments += '/reference:' + (Join-Path $ReferenceCache ('framework\net45\' + $name))
}
foreach ($file in @('Json.cs','ScvConversionRunner.cs')) { $arguments += Join-Path $moduleDirectory $file }
$arguments += Join-Path $PSScriptRoot 'ScvConversionFixture.cs'
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') @arguments
if ($LASTEXITCODE -ne 0) { throw 'SCV bridge fixture compile failed.' }
& $fixture ([IO.Path]::GetFullPath($ConverterPath)) ([IO.Path]::GetFullPath($ModelZip)) (Join-Path $output 'files')
if ($LASTEXITCODE -ne 0) { throw 'SCV bridge fixture failed.' }
[pscustomobject]@{Result='PASS';Output=$output;Installed=$false;RevitHost=$false;Uploaded=$false}
