#requires -Version 5.1
[CmdletBinding()]
param([string]$OutputPath = (Join-Path $PSScriptRoot '..\artifacts\material-cache-tests'))
$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputPath)
[void][IO.Directory]::CreateDirectory($output)
$exe = Join-Path $output 'UntexturedMaterialCacheFixture.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /target:exe /optimize+ /langversion:5 ("/out:" + $exe) (Join-Path $PSScriptRoot '..\UntexturedMaterialCache.cs') (Join-Path $PSScriptRoot 'UntexturedMaterialCacheFixture.cs')
if ($LASTEXITCODE -ne 0) { throw 'Material cache fixture compile failed.' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Material cache fixture failed.' }
