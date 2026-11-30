#requires -Version 5.1
[CmdletBinding()]
param([ValidateSet('Launch','Cleanup')][string]$Action='Launch',[string]$RunDirectory,[string]$DriverPath)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$workspace=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..'))
$root=Join-Path $workspace 'test\revit-civil-acceptance\phase1-20261028'
$addinRoot=Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2020'
$revit=(Join-Path $env:ProgramFiles 'Autodesk\Revit 2020')
$utf8=New-Object Text.UTF8Encoding($false)
function Child([string]$Parent,[string]$Path) {
    $full=[IO.Path]::GetFullPath($Path)
    if(!$full.StartsWith($Parent.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) { throw ('Path escapes expected task directory: '+$full) }
    $cursor=$full
    while($cursor) {
        if((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw ('Reparse path: '+$cursor) }
        $next=[IO.Path]::GetDirectoryName($cursor);if($next -eq $cursor) { break };$cursor=$next
    }
    return $full
}
if($Action -eq 'Cleanup') {
    if(!$RunDirectory) { throw 'An exact run directory is required.' }
    $run=Child $root $RunDirectory
    $launch=Get-Content -LiteralPath (Join-Path $run 'launch.json') -Encoding UTF8 -Raw|ConvertFrom-Json
    $manifest=Child ([IO.Path]::GetFullPath($addinRoot)) $launch.manifestPath
    if([IO.Path]::GetFileName($manifest) -cne ('BV.CivilAcceptance.'+$launch.runId+'.addin')) { throw 'Manifest nonce does not match the owned run.' }
    if(Test-Path -LiteralPath $manifest) {
        if((Get-FileHash -LiteralPath $manifest).Hash -ne $launch.manifestSha256) { throw 'Temporary manifest changed; left intact.' }
        Remove-Item -LiteralPath $manifest
    }
    [IO.File]::WriteAllText((Join-Path $run 'cleanup.json'),(@{temporaryRegistrationRemoved=$true;revitClosed=$false;sourceSaved=$false}|ConvertTo-Json),$utf8)
    [pscustomobject]@{Result='Cleaned';RunDirectory=$run;RevitClosed=$false};return
}
if(@(Get-Process Revit -ErrorAction SilentlyContinue).Count) { throw 'Revit is already running; this test will not change an existing user session.' }
if(!$DriverPath) { throw 'Compiled SDK driver path is required.' }
$driver=Child $workspace $DriverPath
if(!(Test-Path -LiteralPath $driver -PathType Leaf)) { throw 'Acceptance driver is missing.' }
$original=Join-Path $revit 'Samples\rst_basic_sample_project.rvt'
$originalHash=(Get-FileHash -LiteralPath $original).Hash.ToLowerInvariant()
$source=Child $root (Join-Path $root 'source\rst_basic_sample_project.rvt')
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($source))
if(Test-Path -LiteralPath $source) {
    if((Get-FileHash -LiteralPath $source).Hash -ne $originalHash) { throw 'Existing test copy changed; preserved without replacement.' }
} else { Copy-Item -LiteralPath $original -Destination $source }
$exporter=Join-Path $addinRoot 'Bright.Vision.Revit.dll'
$state=Get-Content -LiteralPath (Join-Path $addinRoot '.BrightVision.RevitExporter.install.json') -Encoding UTF8 -Raw|ConvertFrom-Json
if($state.packageVersion -ne '1.5.0' -or $state.variantId -ne '2020-net45') { throw 'Install the verified BV 1.5.0 / 2020-net45 package before this test.' }
$exporterHash=(Get-FileHash -LiteralPath $exporter).Hash.ToLowerInvariant()
$expected=@($state.files|Where-Object name -eq 'Bright.Vision.Revit.dll')
if($expected.Count -ne 1 -or $expected[0].sha256 -ne $exporterHash) { throw 'Installed plugin ownership does not match its DLL.' }
$runId=[Guid]::NewGuid().ToString('N')
$run=Child $root (Join-Path $root ('run-'+$runId))
$output=Child $root (Join-Path $run 'output')
[void][IO.Directory]::CreateDirectory($output)
$configPath=Join-Path $run 'config.json'
$config=[ordered]@{runId=$runId;modelPath=$source;outputDirectory=$output;exporterPath=$exporter;expectedExporterSha256=$exporterHash}
[IO.File]::WriteAllText($configPath,($config|ConvertTo-Json),$utf8)
[IO.File]::WriteAllText((Join-Path $root 'prepared-model.json'),([ordered]@{original=$original;copy=$source;sha256=$originalHash;bytes=(Get-Item -LiteralPath $source).Length;sourceSaved=$false}|ConvertTo-Json),$utf8)
$manifest=Child ([IO.Path]::GetFullPath($addinRoot)) (Join-Path $addinRoot ('BV.CivilAcceptance.'+$runId+'.addin'))
$xml='<?xml version="1.0" encoding="utf-8"?><RevitAddIns><AddIn Type="Application"><Name>BV Civil SDK acceptance (temporary)</Name><Assembly>'+[Security.SecurityElement]::Escape($driver)+'</Assembly><AddInId>B4A76E6C-2245-4920-96B0-D5EA7CA3CA20</AddInId><FullClassName>BrightVision.CivilHostAcceptance.App</FullClassName><VendorId>BRVI</VendorId><VendorDescription>One-run developer SDK acceptance</VendorDescription><AllowLoadingIntoExistingSession>False</AllowLoadingIntoExistingSession></AddIn></RevitAddIns>'
$handle=[IO.File]::Open($manifest,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
try { $bytes=$utf8.GetBytes($xml);$handle.Write($bytes,0,$bytes.Length) } finally { $handle.Dispose() }
$launch=[ordered]@{runId=$runId;configPath=$configPath;driver=$driver;driverSha256=(Get-FileHash -LiteralPath $driver).Hash.ToLowerInvariant();modelPath=$source;modelSha256=$originalHash;manifestPath=$manifest;manifestSha256=(Get-FileHash -LiteralPath $manifest).Hash.ToLowerInvariant();processId=$null;startedAtUtc=[DateTime]::UtcNow.ToString('o');sourceSaved=$false;temporaryInMemoryFixtureAllowed=$true;temporaryFixtureRollbackRequired=$true}
[IO.File]::WriteAllText((Join-Path $run 'launch.json'),($launch|ConvertTo-Json),$utf8)
$oldConfig=[Environment]::GetEnvironmentVariable('BV_CIVIL_ACCEPTANCE_CONFIG','Process')
$oldRun=[Environment]::GetEnvironmentVariable('BV_CIVIL_ACCEPTANCE_RUN_ID','Process')
try {
    Add-Type -Path (Join-Path $revit 'RevitAddInUtility.dll')
    $parsed=[Autodesk.RevitAddIns.AddInManifestUtility]::GetRevitAddInManifest($manifest)
    if($parsed.AddInApplications.Count -ne 1 -or $parsed.AddInApplications[0].FullClassName -ne 'BrightVision.CivilHostAcceptance.App' -or $parsed.AddInApplications[0].AllowLoadingIntoExistingSession) { throw 'Official parser rejected the temporary registration identity.' }
    $env:BV_CIVIL_ACCEPTANCE_CONFIG=$configPath;$env:BV_CIVIL_ACCEPTANCE_RUN_ID=$runId
    $process=Start-Process -FilePath (Join-Path $revit 'Revit.exe') -ArgumentList ('"'+$source+'"') -WindowStyle Normal -PassThru
    $launch.processId=$process.Id
    [IO.File]::WriteAllText((Join-Path $run 'launch.json'),($launch|ConvertTo-Json),$utf8)
} catch {
    if((Get-FileHash -LiteralPath $manifest).Hash -eq $launch.manifestSha256) { Remove-Item -LiteralPath $manifest };throw
} finally {
    [Environment]::SetEnvironmentVariable('BV_CIVIL_ACCEPTANCE_CONFIG',$oldConfig,'Process')
    [Environment]::SetEnvironmentVariable('BV_CIVIL_ACCEPTANCE_RUN_ID',$oldRun,'Process')
}
[pscustomobject]@{Result='Launched';RunDirectory=$run;ProcessId=$launch.processId;Model=$source;OutputDirectory=$output}
