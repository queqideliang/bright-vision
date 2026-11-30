#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$ReferenceCache = (Join-Path $PSScriptRoot '..\..\revit-reference-cache'),
    [string]$RevitApiPath = (Join-Path $env:ProgramFiles 'Autodesk\Revit 2018\RevitAPI.dll'),
    [string]$OutputPath = (Join-Path $PSScriptRoot ('..\artifacts\native-face-optimizer-' + [guid]::NewGuid().ToString('N')))
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$production = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$output = [IO.Path]::GetFullPath($OutputPath)
[void][IO.Directory]::CreateDirectory($output)
$framework = Join-Path ([IO.Path]::GetFullPath($ReferenceCache)) 'framework\net45'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$assembly = Join-Path $output 'NativeFaceMeshOptimizerFixture.exe'
$optimizer = Join-Path $production 'NativeFaceMeshOptimizer.cs'
$sources = @((Join-Path $production 'Json.cs'), $optimizer, (Join-Path $PSScriptRoot 'NativeFaceMeshApiStubs.cs'), (Join-Path $PSScriptRoot 'NativeFaceMeshOptimizerFixture.cs'))
$records = @($sources | ForEach-Object { [ordered]@{ path = $_; sha256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() } })
$baseArguments = @('/nologo','/noconfig','/platform:x64','/optimize+','/codepage:65001','/langversion:5','/nostdlib+')
foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll')) { $baseArguments += '/reference:' + (Join-Path $framework $name) }
$arguments = $baseArguments + @('/target:exe',('/out:' + $assembly)) + $sources
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'Native face mesh fixture compilation failed.' }
$fixtureReport = Join-Path $output 'fixture-report.json'
& $assembly $fixtureReport
if ($LASTEXITCODE -ne 0) { throw 'Native face mesh fixture failed.' }
if (!(Test-Path -LiteralPath $RevitApiPath -PathType Leaf)) { throw 'Real Revit API reference required for the compatibility check.' }
$nativeAssembly = Join-Path $output 'NativeFaceMeshOptimizer-2018.dll'
$nativeArguments = $baseArguments + @('/target:library',('/out:' + $nativeAssembly),('/reference:' + $RevitApiPath), $optimizer)
& $compiler @nativeArguments
if ($LASTEXITCODE -ne 0) { throw 'Real Revit 2018 API compilation failed.' }
foreach ($record in $records) { if ((Get-FileHash -LiteralPath $record.path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $record.sha256) { throw 'Source changed during tests.' } }
$result = Get-Content -LiteralPath $fixtureReport -Raw -Encoding UTF8 | ConvertFrom-Json
if ($result.result -cne 'PASS') { throw 'Unexpected fixture result.' }
$report = [ordered]@{
    schema = 'BV.NativeFaceMeshOptimizerValidation/1'; result = 'PASS'; checkCount = @($result.checks).Count; checks = $result.checks
    sources = $records; fixtureReport = $fixtureReport; nativeRevitHostRun = $false; visualOrSurfaceEquivalenceProven = $false
    nativeApiCompile = [ordered]@{ year = 2018; language = 'C# 5'; framework = '.NET 4.5'; apiPath = $RevitApiPath; apiSha256 = (Get-FileHash -LiteralPath $RevitApiPath -Algorithm SHA256).Hash.ToLowerInvariant(); assembly = $nativeAssembly; assemblySha256 = (Get-FileHash -LiteralPath $nativeAssembly -Algorithm SHA256).Hash.ToLowerInvariant() }
    limitations = @('Bounds check detects coordinate/extent mismatches; it is not a Hausdorff or visual-fidelity guarantee.', 'Native Face.Triangulate internal allocation cannot be bounded by copied value-array limits.', 'Real host A/B model acceptance remains required before performance or fidelity claims.')
}
$reportPath = Join-Path $output 'report.json'
[IO.File]::WriteAllText($reportPath, ($report | ConvertTo-Json -Depth 8), (New-Object Text.UTF8Encoding($false)))
[pscustomobject]@{ Result = 'PASS'; Checks = @($result.checks).Count; Report = $reportPath; Revit2018ApiCompile = 'PASS'; NativeHostRun = $false }
