#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$OutputPath,
    [string]$ReferenceCache = (Join-Path $PSScriptRoot '..\..\revit-reference-cache')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$OutputPath) { $OutputPath=Join-Path $PSScriptRoot ('..\artifacts\tests\context-guard-'+[guid]::NewGuid().ToString('N')) }
$output=[IO.Path]::GetFullPath($OutputPath)
if(Test-Path -LiteralPath (Join-Path $output 'report.json')) { throw 'Choose a new output directory; existing evidence is preserved.' }
$null=[IO.Directory]::CreateDirectory($output)
$source=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$framework=Join-Path ([IO.Path]::GetFullPath($ReferenceCache)) 'framework\net45'
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources=@('Json.cs','PackageWriter.cs','ExportCapacityPolicy.cs','ExportContextGuard.cs') | ForEach-Object {Join-Path $source $_}
$sources+=@('ExportContextGuardApiStubs.cs','ExportContextGuardFixture.cs') | ForEach-Object {Join-Path $PSScriptRoot $_}
$sourceHashes=@($sources | ForEach-Object {[ordered]@{name=[IO.Path]::GetFileName($_);sha256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant()}})
$results=@()
foreach($variant in @('current','2015')) {
    $run=Join-Path $output $variant; $null=[IO.Directory]::CreateDirectory($run)
    $exe=Join-Path $run 'ExportContextGuardFixture.exe'
    $arguments=@('/nologo','/noconfig','/target:exe','/platform:anycpu','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:'+$exe))
    if($variant -eq '2015') {$arguments+='/define:REVIT_2015'}
    foreach($name in @('mscorlib.dll','System.dll','System.Core.dll','System.IO.Compression.dll')) {$arguments+='/reference:'+(Join-Path $framework $name)}
    $arguments+=$sources
    & $compiler @arguments
    if($LASTEXITCODE -ne 0) {throw 'Context guard fixture compilation failed.'}
    $result=& $exe $run
    if($LASTEXITCODE -ne 0) {throw 'Context guard fixture failed.'}
    $results+=@{variant=$variant;result='PASS';output=($result -join "`n")}
}
$report=[ordered]@{result='PASS';revitLoaded=$false;sourceFiles=$sourceHashes;runs=$results;scope='Production callback guard with fake API interface and real PackageWriter; actual native callback behavior still requires Revit-host validation.'}
[IO.File]::WriteAllText((Join-Path $output 'report.json'),($report | ConvertTo-Json -Depth 10),(New-Object Text.UTF8Encoding($false)))
[pscustomobject]@{Result='PASS';Variants=$results.Count;Report=(Join-Path $output 'report.json')}
