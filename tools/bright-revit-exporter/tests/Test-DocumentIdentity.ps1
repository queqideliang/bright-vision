#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$ReferenceCache = (Join-Path $PSScriptRoot '..\..\revit-reference-cache'),
    [string]$OutputPath = (Join-Path $PSScriptRoot ('..\artifacts\document-identity-' + [guid]::NewGuid().ToString('N')))
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$production = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$output = [IO.Path]::GetFullPath($OutputPath)
[void][IO.Directory]::CreateDirectory($output)
$framework = Join-Path ([IO.Path]::GetFullPath($ReferenceCache)) 'framework\net45'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$assembly = Join-Path $output 'DocumentIdentityFixture.exe'
$sources = @((Join-Path $production 'Json.cs'), (Join-Path $production 'DocumentIdentity.cs'), (Join-Path $PSScriptRoot 'DocumentIdentityFixture.cs'))
$records = @($sources | ForEach-Object { [ordered]@{ path=$_; sha256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() } })
$arguments = @('/nologo','/noconfig','/target:exe','/platform:x64','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:' + $assembly))
foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll')) { $arguments += '/reference:' + (Join-Path $framework $name) }
$arguments += $sources
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'Document identity fixture compilation failed.' }
$fixtureReport = Join-Path $output 'fixture-report.json'
& $assembly $fixtureReport
if ($LASTEXITCODE -ne 0) { throw 'Document identity fixture failed.' }
foreach ($record in $records) {
    if ((Get-FileHash -LiteralPath $record.path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $record.sha256) { throw 'Source changed during fixture; rerun against a consistent source set.' }
}
$result = Get-Content -LiteralPath $fixtureReport -Raw -Encoding UTF8 | ConvertFrom-Json
$report = [ordered]@{
    schema='BV.DocumentIdentityProductionTest/1'; result='PASS'; checks=$result.checks
    legacyCollisionReproduced=$result.legacyCollisionReproduced; sources=$records
    fixtureReport=$fixtureReport; assemblySha256=(Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash.ToLowerInvariant()
    nativeRevitHostValidation=$false; existingPackagesChanged=$false
}
$reportPath = Join-Path $output 'report.json'
[IO.File]::WriteAllText($reportPath, ($report | ConvertTo-Json -Depth 8), (New-Object Text.UTF8Encoding($false)))
[pscustomobject]@{ Result='PASS'; Checks=$result.checks; Report=$reportPath; NativeRevitHostValidation=$false }
