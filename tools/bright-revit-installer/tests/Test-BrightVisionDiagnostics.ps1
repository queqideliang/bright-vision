#requires -Version 5.1
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$collector = Join-Path (Split-Path $PSScriptRoot -Parent) 'Collect-BrightVisionDiagnostics.ps1'
. $collector
$testRoot = Join-Path (Split-Path $PSScriptRoot -Parent) ('.test-work\diagnostics-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testRoot)
$script:assertions = 0
function Assert([bool]$Condition, [string]$Message) { if (!$Condition) { throw ('ASSERT: ' + $Message) }; $script:assertions++ }
function Rejects([scriptblock]$Action, [string]$Message) { $rejected = $false; try { & $Action | Out-Null } catch { $rejected = $true }; Assert $rejected $Message }
function Write-Text([string]$Path, [string]$Text, [Text.Encoding]$Encoding = (New-Object Text.UTF8Encoding($true))) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    [IO.File]::WriteAllText($Path, $Text, $Encoding)
}
function Snapshot([string]$Root) {
    return ((Get-ChildItem -LiteralPath $Root -Recurse -File -Force | Sort-Object FullName | ForEach-Object { $_.FullName + ':' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }) -join "`n")
}
function Manifest([string]$Assembly, [string]$Class = 'BrightVision.Revit.App', [string]$Id = '6F12FA44-368B-4E47-9197-3DE316D5392A') {
    return '<RevitAddIns><AddIn Type="Application"><Name>BV</Name><Assembly>' + [Security.SecurityElement]::Escape($Assembly) + '</Assembly><AddInId>' + $Id + '</AddInId><FullClassName>' + $Class + '</FullClassName></AddIn></RevitAddIns>'
}

# All observed sources are fixture paths. The process query is replaced by a
# synthetic observation; no host/plugin/model/process is opened or executed.
function Get-BvRevitProcesses([hashtable]$Context) {
    return [pscustomobject]@{ Status = 'Fixture'; Count = 1; Processes = @([pscustomobject]@{ ProcessId = 4242; SessionId = 9; SameSessionAsCollector = $false; StartedUtc = '2026-10-29T01:00:00Z' }); Limitation = 'Fixture only' }
}
$sourceRoot = Join-Path $testRoot 'sources'
$private = 'fixture-private-account'
$context = @{
    AppData = (Join-Path $sourceRoot "$private\AppData\Roaming")
    LocalAppData = (Join-Path $sourceRoot "$private\AppData\Local")
    ProgramData = (Join-Path $sourceRoot 'ProgramData')
    UserProfile = (Join-Path $sourceRoot $private)
    CurrentSessionId = 4
}
$user = Join-Path $context.AppData 'Autodesk\Revit\Addins'
$machine = Join-Path $context.ProgramData 'Autodesk\Revit\Addins'
$dll = Join-Path $user '2020\Bright.Vision.Revit.dll'
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dll))
# Copying a Framework assembly supplies valid PE metadata; it is never loaded.
[IO.File]::Copy([object].Assembly.Location, $dll)
Write-Text (Join-Path $user '2020\Bright.Vision.addin') (Manifest 'Bright.Vision.Revit.dll')
Write-Text (Join-Path $user '2020\legacy-mask.addin') (Manifest 'Bright.Vision.Revit.dll' 'BrightVision.Revit.LegacyMaskApp' '12345678-1234-1234-1234-123456789012')
$missingPath = Join-Path $context.UserProfile 'missing\Bright.Vision.Revit.dll'
Write-Text (Join-Path $machine '2020\duplicate-bv.addin') (Manifest $missingPath)
$state = @{ schemaVersion = 1; packageId = 'BrightVision.RevitExporter'; packageVersion = '1.11.0'; variantId = '2020-net45'; files = @(@{name='Bright.Vision.Revit.dll';sha256='private-hash'}); targetDirectory='DO NOT COPY PRIVATE STATE'; legacyBackups=@(@{path='PRIVATE BACKUP'}) }
Write-Text (Join-Path $user '2020\.BrightVision.RevitExporter.install.json') ($state | ConvertTo-Json -Depth 5)
Write-Text (Join-Path $machine '2021\same-name.addin') (Manifest $dll)
Write-Text (Join-Path $user '2021\same-name.addin') (Manifest $dll 'Unrelated.Plugin.App' '87654321-1234-1234-1234-123456789012')
Write-Text (Join-Path $user '2022\broken.addin') '<RevitAddIns><AddIn'
Write-Text (Join-Path $user '2022\.BrightVision.RevitExporter.install.json') '{ malformed'
Write-Text (Join-Path $user '2023\entity.addin') '<!DOCTYPE RevitAddIns [<!ENTITY secret SYSTEM "file:///PRIVATE_MODEL.rvt">]><RevitAddIns><AddIn>&secret;</AddIn></RevitAddIns>'

$journalRoot = Join-Path $context.LocalAppData 'Autodesk\Revit\Autodesk Revit 2020\Journals'
$privateText = 'H:\clients\SECRET_MODEL.rvt; C:\Users\' + $private + '\PRIVATE_PATH'
$journal = @(
    "unrelated open $privateText",
    "BV startup could not load assembly FileNotFoundException $privateText",
    "API_ERROR external application Failed to load FileLoadException $privateText",
    "Bright.Vision startup TypeLoadException $privateText"
) -join "`r`n"
Write-Text (Join-Path $journalRoot 'journal.0001.txt') $journal ([Text.Encoding]::Unicode)
Write-Text (Join-Path $journalRoot 'journal.0002.txt') (('x' * 1100000) + "`r`nBright.Vision FileLoadException $privateText")
# A third, deliberately older file must not be scanned.
$oldJournal = Join-Path $journalRoot 'journal.0000.txt'
Write-Text $oldJournal 'Bright.Vision NullReferenceException'
[IO.File]::SetLastWriteTimeUtc($oldJournal, [DateTime]::UtcNow.AddDays(-2))
$setupLog = Join-Path $context.LocalAppData 'Bright.Vision\Logs\Setup\private-filename.log'
Write-Text $setupLog ((@{ utc='2026-10-29T02:00:00Z'; action='Install'; stage='module.run'; status='failed'; errorType='System.IO.IOException'; errorMessage=$privateText } | ConvertTo-Json -Compress) + "`n" + 'not-json')
$startupLog = Join-Path $context.LocalAppData 'Bright.Vision\Logs\Revit-2020\private-startup.log'
Write-Text $startupLog (@{ schemaVersion=1; timestampUtc='2026-10-29T03:00:00Z'; stage='ribbon'; status='failed'; hostNumber='2020'; pluginVersion='1.11.1.0'; entryLocation='none'; errorType='System.TypeLoadException'; error=$privateText; detail=$privateText; pluginPath=$privateText } | ConvertTo-Json -Compress)
$knownPath = Join-Path $sourceRoot 'known\build-manifest.json'
Write-Text $knownPath (@{ packageId='BrightVision.RevitExporter'; packageVersion='1.11.0'; variants=@(@{year='2020';id='2020-net45';files=@(@{name='Bright.Vision.Revit.dll';sha256=(Get-FileHash -LiteralPath $dll).Hash})}) } | ConvertTo-Json -Depth 7)
$zoneSupported = $false
try { Set-Content -LiteralPath $dll -Stream Zone.Identifier -Value ("[ZoneTransfer]`r`nZoneId=3`r`nHostUrl=https://private.example/SECRET_MODEL.rvt") -Encoding ASCII -ErrorAction Stop; $zoneSupported = $true } catch { }
$before = Snapshot $sourceRoot

$known = Get-BvKnownBuild $knownPath
$collected = Get-BvDiagnosticReport $context @(2020,2021,2022,2023,2020) $known
$report = $collected.Report
Assert ($report.Years.Count -eq 4) 'Duplicate requested years are collapsed.'
$year2020 = @($report.Years | Where-Object RevitYear -eq 2020)[0]
$year2021 = @($report.Years | Where-Object RevitYear -eq 2021)[0]
$year2022 = @($report.Years | Where-Object RevitYear -eq 2022)[0]
$year2023 = @($report.Years | Where-Object RevitYear -eq 2023)[0]
Assert ($year2020.EffectiveBvApplicationCount -eq 2) 'Duplicate user and machine BV applications are observed, excluding inert legacy masks.'
Assert (@($report.Findings | Where-Object Code -eq 'MultipleBvRegistrations').Count -eq 1) 'Duplicate BV registration is a finding.'
Assert (@($report.Findings | Where-Object Code -eq 'BvAssemblyMissing').Count -eq 1) 'A missing referenced DLL is a finding, not a collection failure.'
$observed = @($year2020.CurrentUser.Registrations | Where-Object FileName -eq 'Bright.Vision.addin')[0].BrightVisionEntries[0].Assembly
Assert ($observed.Exists -and $observed.ReadStatus -eq 'Read' -and $observed.AssemblyVersion -eq '4.0.0.0') 'Valid PE version is read without loading code.'
Assert ($observed.ActualPath -ceq $dll -and $observed.DisplayPath.StartsWith('%APPDATA%')) 'Assembly relative path is resolved and a normalized display path is provided.'
Assert ($observed.KnownBuildMatch -eq $true) 'Optional known-build comparison identifies the explicitly supplied hash.'
if ($zoneSupported) { Assert ($observed.ZoneId -eq 3 -and $observed.ZoneStatus -eq 'Present') 'Zone.Identifier zone is read without copying URLs.' }
Assert ($year2021.EffectiveBvApplicationCount -eq 0 -and !$year2021.AllUsers.Registrations[0].EffectiveForCurrentUser) 'Same-name current-user manifest shadows machine registration even when unrelated.'
Assert ($year2022.CurrentUser.Registrations[0].ParseStatus -eq 'ReadFailed' -and $year2022.CurrentUser.State.Status -eq 'ReadFailed') 'Malformed XML and state are isolated observations.'
Assert ($year2023.CurrentUser.Registrations[0].ParseStatus -eq 'ReadFailed') 'DTD/external entity expansion is prohibited.'
Assert ($year2020.CurrentUser.State.PackageVersion -eq '1.11.0' -and $year2020.CurrentUser.State.OwnedFileCount -eq 1) 'Only a state summary is collected.'
Assert ($year2020.Journals.Files.Count -eq 2) 'Only the two newest Journals are scanned.'
$hits = @($year2020.Journals.Files | ForEach-Object { $_.Matches })
Assert (@($hits | Where-Object { 'FileNotFoundException' -in $_.ExceptionTypes }).Count -eq 1) 'UTF-16 Journal exceptions are recognized.'
Assert (@($hits | Where-Object Association -eq 'GenericMayConcernAnotherAddin').Count -eq 1) 'Generic failures are not attributed to BV without evidence.'
Assert (@($year2020.Journals.Files | Where-Object TailOnly).Count -eq 1) 'Large Journal reads are bounded to the tail.'
Assert ($report.SetupLogs.Files[0].Events[0].action -eq 'Install' -and $report.SetupLogs.Files[0].Events[0].errorType -eq 'System.IO.IOException') 'Setup JSONL whitelist events are retained.'
Assert ($year2020.StartupLogs.Files[0].Events[0].pluginVersion -eq '1.11.1.0' -and $year2020.StartupLogs.Files[0].Events[0].timestampUtc) 'Startup JSONL schema is recognized.'
$serialized = $report | ConvertTo-Json -Depth 18
Assert (!$serialized.Contains('SECRET_MODEL') -and !$serialized.Contains('PRIVATE_PATH') -and !$serialized.Contains('PRIVATE BACKUP') -and !$serialized.Contains('DO NOT COPY')) 'Raw Journals, URLs, error messages and state internals do not leak into report.'
Assert (!$serialized.Contains('private-filename') -and !$serialized.Contains('private-startup')) 'Log filenames are replaced with local indices.'

$future = Get-BvKnownBuild $knownPath
$future.PackageVersion = '9.0.0'
$future.Hashes[0].Sha256 = ('0' * 64)
$different = Get-BvDllObservation $dll '2020' $future $context
Assert ($different.KnownBuildMatch -eq $false -and $different.ReadStatus -eq 'Read') 'Different known-build bytes do not classify another version as damaged.'
$uncompared = Get-BvDllObservation $dll '2020' $null $context
Assert ($null -eq $uncompared.KnownBuildMatch) 'No supplied known version means unknown, not a mismatch.'

$output = Join-Path $testRoot 'report'
$reply = Write-BvDiagnosticReport $collected $output $context @([IO.Path]::GetDirectoryName($knownPath))
Assert ($reply.success -and $reply.action -eq 'Diagnose' -and (Test-Path -LiteralPath $reply.summaryPath)) 'Findings still return success when the report is created.'
$summary = [IO.File]::ReadAllText($reply.summaryPath)
Assert (!$summary.Contains($private) -and !$summary.Contains($sourceRoot) -and !$summary.Contains('SECRET_MODEL')) 'Chinese summary does not include usernames, raw paths or model names.'
Assert ($summary.Contains('未检查其他用户') -and $summary.Contains('机器级')) 'Current-user and machine scope limitations are explicit.'
foreach ($path in @($collector, $reply.summaryPath, $reply.reportPath)) {
    $bytes = [IO.File]::ReadAllBytes($path)
    Assert ($bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191) 'Script and reports have UTF-8 BOM for Windows PowerShell 5.1.'
}
Rejects { Write-BvDiagnosticReport $collected $output $context } 'Existing report directories must never be overwritten.'
Rejects { Write-BvDiagnosticReport $collected (Join-Path $user '2020\report') $context } 'Output cannot be nested in registration inputs.'
Rejects { Write-BvDiagnosticReport $collected (Join-Path $journalRoot 'report') $context } 'Output cannot be nested in Journal inputs.'
Rejects { Write-BvDiagnosticReport $collected (Join-Path $sourceRoot 'known\report') $context @([IO.Path]::GetDirectoryName($knownPath)) } 'Output cannot be nested in a supplied known-build input.'
Assert ((Snapshot $sourceRoot) -ceq $before) 'All fixture input bytes remain unchanged after collection and rejected writes.'
if ($zoneSupported) { Assert ((Get-Content -LiteralPath $dll -Stream Zone.Identifier -Raw).Contains('HostUrl=https://private.example/SECRET_MODEL.rvt')) 'Collection does not modify download-zone metadata.' }

$customRoot = Join-Path $sourceRoot 'custom-current-user-addins'
$context.UserAddinsRoot = $customRoot
$custom = Get-BvDiagnosticReport $context @(2020) $null
Assert ($custom.Report.Years[0].CurrentUser.Directory -eq $customRoot+'\2020') 'Explicit user root overrides only the read-only user scope.'
Assert ($custom.Report.Years[0].AllUsers.Directory.StartsWith('%PROGRAMDATA%')) 'Machine scope remains distinct under a user-root override.'

$result = [ordered]@{ Result='PASS'; Assertions=$script:assertions; FixtureRoot=$testRoot; ZoneIdentifierTested=$zoneSupported; Scope='Isolated files and synthetic processes only; no registry/AppData writes, no Revit, no model reads, no DLL/EXE execution.' }
[IO.File]::WriteAllText((Join-Path $testRoot 'test-report.json'), ($result | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding($true)))
[pscustomobject]$result
