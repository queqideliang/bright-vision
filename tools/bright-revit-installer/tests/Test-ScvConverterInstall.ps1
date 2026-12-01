#requires -Version 5.1
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$BundlePath)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$manager = Join-Path $root 'Manage-BrightVisionPlugin.ps1'
$bundle = (Resolve-Path -LiteralPath $BundlePath).ProviderPath
$testRoot = Join-Path $root ('.test-work\scv-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testRoot)
$target = Join-Path $testRoot 'addins'
$utf8 = New-Object Text.UTF8Encoding($false)
$script:checks = 0
# Only process observation is mocked. Every installation path is a new workspace fixture.
function Get-Process { [CmdletBinding()]param([string]$Name) if ($Name -ne 'Revit') { throw 'Unexpected process query.' } }
function Assert([bool]$Value,[string]$Message) { if (!$Value) { throw $Message }; $script:checks++ }
function Rejects([scriptblock]$Operation,[string]$Message) { $failed=$false; try { & $Operation | Out-Null } catch { $failed=$true }; Assert $failed $Message }
function Write-Json([string]$Path,$Value) { [IO.File]::WriteAllText($Path,($Value | ConvertTo-Json -Depth 16),$utf8) }
function Snapshot([string]$Path) { return ((Get-ChildItem -LiteralPath $Path -Recurse -Force -File | Sort-Object FullName | ForEach-Object { $_.FullName+':'+(Get-FileHash -LiteralPath $_.FullName).Hash }) -join "`n") }
$validated = & $manager -Action Validate -BundlePath $bundle
Assert ([version]$validated.PackageVersion -ge [version]'1.15.2') 'Expected a package with SCV support.'
$original = [IO.File]::ReadAllText((Join-Path $bundle 'bundle.json'))
$meta = $original | ConvertFrom-Json
$variant = @($meta.variants | Where-Object id -eq '2026-net10')[0]
$converterNames = @($variant.files | Where-Object { $_.name -like 'Bright.Vision.Converter.*' } | ForEach-Object name)
Assert ($converterNames.Count -eq 4 -and @($variant.files).Count -eq 8) 'Converter must be packaged with all four files.'
$converterDirectory = if ($meta.schemaVersion -eq 3) {
    $shared = Join-Path $bundle 'payload\shared-scv'
    Assert (@(Get-ChildItem -LiteralPath $bundle -Recurse -File -Filter 'Bright.Vision.Converter.*').Count -eq 4) 'Archive should carry exactly one converter for all targets.'
    $shared
} else { Join-Path $bundle 'payload\2026-net10' }

# Synthetic previous ownership version, using real DLL/legal bytes without the optional helper.
$baseline = Join-Path $testRoot 'baseline'
$baselinePayload = Join-Path $baseline 'payload\2026-net10'
[void][IO.Directory]::CreateDirectory($baselinePayload)
$previous = $original | ConvertFrom-Json
$oldVariant = @($previous.variants | Where-Object id -eq '2026-net10')[0]
$oldVariant.files = @($oldVariant.files | Where-Object { $_.name -notin $converterNames })
$previous.variants = @($oldVariant); $previous.schemaVersion = 2
$previous.packageVersion = if ($meta.schemaVersion -eq 3) { '1.15.6' } else { '1.15.1' }
foreach ($file in $oldVariant.files) { Copy-Item -LiteralPath (Join-Path $bundle ('payload\2026-net10\'+$file.name)) -Destination (Join-Path $baselinePayload $file.name) }
Write-Json (Join-Path $baseline 'bundle.json') $previous
$common = @{ RevitVersions=@('2026'); AddinsRoot=$target; RuntimeOverrides=@{'2026'='net10'}; Confirm=$false }
$null = & $manager -Action Install -BundlePath $baseline @common
$before = Snapshot $target
$partial = Join-Path $testRoot 'partial'
[void][IO.Directory]::CreateDirectory($partial)
$invalid = $original | ConvertFrom-Json
$invalid.variants = @($invalid.variants | Where-Object id -eq '2026-net10')
$invalid.variants[0].files = @($invalid.variants[0].files | Where-Object name -ne 'Bright.Vision.Converter.LICENSE')
Write-Json (Join-Path $partial 'bundle.json') $invalid
Rejects { & $manager -Action Install -BundlePath $partial @common } 'A partial converter must be rejected.'
Assert ((Snapshot $target) -ceq $before) 'Rejected installation must leave previous bytes intact.'

$upgrade = @(& $manager -Action Install -BundlePath $bundle @common)[0]
Assert ($upgrade.Status -ceq 'Upgraded') 'Newer version must add the converter to an owned installation.'
$directory = Join-Path $target '2026'
$statePath = Join-Path $directory '.BrightVision.RevitExporter.install.json'
$state = [IO.File]::ReadAllText($statePath) | ConvertFrom-Json
Assert (@($state.files).Count -eq 8) 'All eight files must be owned.'
foreach ($file in $variant.files | Where-Object name -ne 'Bright.Vision.addin') {
    Assert ((Get-FileHash -LiteralPath (Join-Path $directory $file.name)).Hash -ieq $file.sha256) ('Installed bytes match: '+$file.name)
}
$before = Snapshot $target
$repeat = @(& $manager -Action Install -BundlePath $bundle @common)[0]
Assert ($repeat.Status -ceq 'AlreadyInstalled' -and (Snapshot $target) -ceq $before) 'Repeated installation must be idempotent.'
$unrelated = Join-Path $directory 'unrelated.txt'
[IO.File]::WriteAllText($unrelated,'KEEP',$utf8)
$changed = Join-Path $directory 'Bright.Vision.Converter.cjs'
[IO.File]::AppendAllText($changed,"`n// user change",$utf8)
$removed = @(& $manager -Action Uninstall -BundlePath $bundle @common)[0]
Assert ($removed.Status -ceq 'PreservedModified') 'Uninstall must preserve a user-modified converter.'
Assert ((Test-Path -LiteralPath $changed) -and [IO.File]::ReadAllText($unrelated) -ceq 'KEEP') 'Modified and unrelated files must remain.'
$state = [IO.File]::ReadAllText($statePath) | ConvertFrom-Json
Assert (@($state.files).Count -eq 1 -and $state.files[0].name -ceq 'Bright.Vision.Converter.cjs') 'Remaining ownership must describe only the modified file.'
Copy-Item -LiteralPath (Join-Path $converterDirectory 'Bright.Vision.Converter.cjs') -Destination $changed -Force
$null = & $manager -Action Uninstall -BundlePath $bundle @common
Assert (!(Test-Path -LiteralPath $statePath) -and !(Test-Path -LiteralPath $changed)) 'Restoring original bytes permits complete uninstall.'
Assert ([IO.File]::ReadAllText($unrelated) -ceq 'KEEP') 'Unrelated file survives complete uninstall.'

$null = & $manager -Action Install -BundlePath $bundle @common
if ($meta.schemaVersion -eq 3) {
    $previous.packageVersion = '1.15.8'
    Write-Json (Join-Path $baseline 'bundle.json') $previous
    Rejects { & $manager -Action Install -BundlePath $baseline @common } 'A lightweight bundle cannot retire required SCV files on an upgrade.'
    foreach ($name in $converterNames) { Assert (Test-Path -LiteralPath (Join-Path $directory $name)) ('Required file preserved: '+$name) }
} else {
    $oldVersion = [version]$meta.packageVersion
    $previous.packageVersion = '{0}.{1}.{2}' -f $oldVersion.Major, $oldVersion.Minor, ($oldVersion.Build + 1)
    Write-Json (Join-Path $baseline 'bundle.json') $previous
    $retired = @(& $manager -Action Install -BundlePath $baseline @common)[0]
    Assert ($retired.Status -ceq 'Upgraded') 'A newer legacy package may explicitly retire the optional converter.'
    foreach ($name in $converterNames) { Assert (!(Test-Path -LiteralPath (Join-Path $directory $name))) ('Retired file removed: '+$name) }
    $state = [IO.File]::ReadAllText($statePath) | ConvertFrom-Json
    Assert (@($state.files).Count -eq 4) 'Retirement updates ownership to the four base files.'
}
$null = & $manager -Action Uninstall -BundlePath $baseline @common
Assert ([IO.File]::ReadAllText($unrelated) -ceq 'KEEP') 'Final cleanup retains unrelated data.'
Assert ([IO.File]::ReadAllText((Join-Path $bundle 'bundle.json')) -ceq $original) 'Candidate bundle metadata is unchanged.'
$report = [ordered]@{ result='PASS'; assertions=$script:checks; fixtureRoot=$testRoot; bundle=$bundle; scope='Workspace install/upgrade/uninstall with real payload; Revit process observation mocked; no real registration or host execution.' }
Write-Json (Join-Path $testRoot 'report.json') $report
[pscustomobject]$report
