#requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet('Launch','Cleanup')][string]$Action='Launch',
    [string]$RunDirectory,
    [string]$DriverPath
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$workspace=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..'))
$acceptanceRoot=[IO.Path]::GetFullPath((Join-Path $workspace 'test\revit-host-acceptance\small-model-20261028'))
$addinRoot=Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2020'
$utf8=New-Object Text.UTF8Encoding($false)
function FullChild([string]$Root,[string]$Path) {
    $full=[IO.Path]::GetFullPath($Path)
    if(!$full.StartsWith($Root.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) { throw "Path leaves its task root: $Path" }
    $cursor=$full
    while($cursor) {
        if((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Reparse path is not allowed: $cursor" }
        $next=[IO.Path]::GetDirectoryName($cursor)
        if($next -eq $cursor) { break };$cursor=$next
    }
    return $full
}
if($Action -eq 'Cleanup') {
    if(!$RunDirectory) { throw 'Cleanup requires an exact run directory.' }
    $run=FullChild $acceptanceRoot $RunDirectory
    $state=Get-Content -LiteralPath (Join-Path $run 'launch.json') -Encoding UTF8 -Raw|ConvertFrom-Json
    $manifest=FullChild ([IO.Path]::GetFullPath($addinRoot)) $state.manifestPath
    if([IO.Path]::GetFileName($manifest) -cne ('BV.HostAcceptance.'+$state.runId+'.addin')) { throw 'Unexpected temporary manifest identity.' }
    if(Test-Path -LiteralPath $manifest) {
        if((Get-FileHash -LiteralPath $manifest).Hash -ne $state.manifestSha256) { throw 'Temporary manifest changed; preserved for review.' }
        Remove-Item -LiteralPath $manifest
    }
    [IO.File]::WriteAllText((Join-Path $run 'cleanup.json'),(@{result='Temporary registration removed';revitClosed=$false;sourceSaved=$false}|ConvertTo-Json),$utf8)
    [pscustomobject]@{Result='Cleaned';RunDirectory=$run;RevitClosed=$false}
    return
}
if(@(Get-Process Revit -ErrorAction SilentlyContinue).Count) { throw 'Revit is already running; no registration or process was changed.' }
if(!$DriverPath) { throw 'Launch requires the compiled acceptance driver path.' }
$driver=FullChild $workspace $DriverPath
if(!(Test-Path -LiteralPath $driver -PathType Leaf)) { throw 'Acceptance driver not found.' }
$prepared=Get-Content -LiteralPath (Join-Path $acceptanceRoot 'prepared-model.json') -Encoding UTF8 -Raw|ConvertFrom-Json
$model=FullChild $acceptanceRoot (Join-Path $acceptanceRoot 'source\Commercial_Sample_Project.rvt')
$modelHash=(Get-FileHash -LiteralPath $model).Hash.ToLowerInvariant()
if($modelHash -ne 'becd106e2f3b6db08d0579f223e7d2ea219dc3b1d5090053850815a4f0bb1bd1') { throw 'The copied official test model changed.' }
$exporter=Join-Path $addinRoot 'Bright.Vision.Revit.dll'
$statePath=Join-Path $addinRoot '.BrightVision.RevitExporter.install.json'
$installed=Get-Content -LiteralPath $statePath -Encoding UTF8 -Raw|ConvertFrom-Json
if($installed.packageVersion -ne '1.4.0' -or $installed.variantId -ne '2020-net45') { throw 'Expected installed BV 1.4.0 / 2020-net45.' }
$exporterHash=(Get-FileHash -LiteralPath $exporter).Hash.ToLowerInvariant()
$expected=@($installed.files|Where-Object name -eq 'Bright.Vision.Revit.dll')
if($expected.Count -ne 1 -or $expected[0].sha256 -ne $exporterHash) { throw 'Installed exporter ownership hash mismatch.' }
$runId=[Guid]::NewGuid().ToString('N')
$run=FullChild $acceptanceRoot (Join-Path $acceptanceRoot ('run-'+$runId))
$output=FullChild $acceptanceRoot (Join-Path $run 'output')
[void][IO.Directory]::CreateDirectory($output)
$config=[ordered]@{runId=$runId;modelPath=$model;outputDirectory=$output;exporterPath=$exporter;expectedExporterSha256=$exporterHash}
$configPath=Join-Path $run 'config.json'
[IO.File]::WriteAllText($configPath,($config|ConvertTo-Json -Depth 5),$utf8)
$manifest=FullChild ([IO.Path]::GetFullPath($addinRoot)) (Join-Path $addinRoot ('BV.HostAcceptance.'+$runId+'.addin'))
$escapedDriver=[Security.SecurityElement]::Escape($driver)
$manifestText=@"
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns><AddIn Type="Application"><Name>BV Host Acceptance (temporary)</Name><Assembly>$escapedDriver</Assembly><AddInId>5D1D0B08-D8E6-4915-91D5-5EE623EC9F4B</AddInId><FullClassName>BrightVision.HostAcceptance.App</FullClassName><VendorId>BRVI</VendorId><VendorDescription>Bright Vision one-run host acceptance test</VendorDescription><AllowLoadingIntoExistingSession>False</AllowLoadingIntoExistingSession></AddIn></RevitAddIns>
"@
$registration=[IO.File]::Open($manifest,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
try { $bytes=$utf8.GetBytes($manifestText);$registration.Write($bytes,0,$bytes.Length) }
finally { $registration.Dispose() }
try {
    Add-Type -Path (Join-Path $env:ProgramFiles 'Autodesk\Revit 2020\RevitAddInUtility.dll')
    $parsed=[Autodesk.RevitAddIns.AddInManifestUtility]::GetRevitAddInManifest($manifest)
    if($parsed.AddInApplications.Count -ne 1 -or $parsed.AddInApplications[0].FullClassName -ne 'BrightVision.HostAcceptance.App' -or $parsed.AddInApplications[0].AllowLoadingIntoExistingSession) { throw 'Unexpected temporary manifest registration.' }
}
catch { Remove-Item -LiteralPath $manifest;throw }
$launch=[ordered]@{runId=$runId;configPath=$configPath;driver=$driver;driverSha256=(Get-FileHash -LiteralPath $driver).Hash.ToLowerInvariant();modelPath=$model;modelSha256=$modelHash;manifestPath=$manifest;manifestSha256=(Get-FileHash -LiteralPath $manifest).Hash.ToLowerInvariant();processId=$null;startedAtUtc=[DateTime]::UtcNow.ToString('o');method='Revit official API integration test, no mouse/keyboard automation';sourceSaved=$false}
[IO.File]::WriteAllText((Join-Path $run 'launch.json'),($launch|ConvertTo-Json -Depth 6),$utf8)
$oldConfig=[Environment]::GetEnvironmentVariable('BRIGHT_HOST_ACCEPTANCE_CONFIG','Process')
$oldRunId=[Environment]::GetEnvironmentVariable('BRIGHT_HOST_ACCEPTANCE_RUN_ID','Process')
try {
    $env:BRIGHT_HOST_ACCEPTANCE_CONFIG=$configPath
    $env:BRIGHT_HOST_ACCEPTANCE_RUN_ID=$runId
    # User explicitly requested opening the interactive Revit application.
    $process=Start-Process -FilePath (Join-Path $env:ProgramFiles 'Autodesk\Revit 2020\Revit.exe') -ArgumentList ('"'+$model+'"') -WindowStyle Normal -PassThru
    $launch.processId=$process.Id
    [IO.File]::WriteAllText((Join-Path $run 'launch.json'),($launch|ConvertTo-Json -Depth 6),$utf8)
}
catch {
    if((Get-FileHash -LiteralPath $manifest).Hash -eq $launch.manifestSha256) { Remove-Item -LiteralPath $manifest }
    throw
}
finally {
    [Environment]::SetEnvironmentVariable('BRIGHT_HOST_ACCEPTANCE_CONFIG',$oldConfig,'Process')
    [Environment]::SetEnvironmentVariable('BRIGHT_HOST_ACCEPTANCE_RUN_ID',$oldRunId,'Process')
}
[pscustomobject]@{Result='Launched';RunDirectory=$run;ProcessId=$launch.processId;Model=$model;OutputDirectory=$output}
