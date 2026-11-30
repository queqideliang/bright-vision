#requires -Version 5.1
[CmdletBinding()]
param([string]$OutputDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$installerRoot = Split-Path $PSScriptRoot -Parent
$workRoot = [IO.Path]::GetFullPath((Join-Path $installerRoot '.test-work'))
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $workRoot ('setup-diagnostics-ui-' + [Guid]::NewGuid().ToString('N'))
}
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (!$output.StartsWith($workRoot.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Fixture output must remain inside this installer .test-work directory.'
}
if (Test-Path -LiteralPath $output) { throw "Choose a fresh fixture directory: $output" }
[void][IO.Directory]::CreateDirectory($output)

# Only a single inert text resource is embedded. No install module is copied.
Add-Type -AssemblyName System.IO.Compression
$zipPath = Join-Path $output 'fixture-module.zip'
$zipFile = [IO.File]::Open($zipPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
try {
    $zip = New-Object IO.Compression.ZipArchive($zipFile, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        $entry = $zip.CreateEntry('fixture-only.txt')
        $stream = $entry.Open()
        try {
            $bytes = [Text.Encoding]::UTF8.GetBytes('INERT UI TEST FIXTURE: NO INSTALL SCRIPTS')
            $stream.Write($bytes, 0, $bytes.Length)
        } finally { $stream.Dispose() }
    } finally { $zip.Dispose() }
} finally { $zipFile.Dispose() }

$source = Join-Path $installerRoot 'BrightVisionSetup.cs'
$fixture = Join-Path $PSScriptRoot 'SetupDiagnosticsUiFixture.cs'
$library = Join-Path $output 'BrightVision.SetupDiagnosticsFixture.dll'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$arguments = @('/nologo', '/target:library', '/platform:anycpu', '/codepage:65001',
    '/reference:System.dll', '/reference:System.Core.dll', '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll', '/reference:System.IO.Compression.dll', '/reference:System.Web.Extensions.dll',
    "/resource:$zipPath,BrightVision.Module.zip", "/out:$library", $source, $fixture)
& $compiler @arguments
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $library)) { throw 'UI fixture library compilation failed.' }

# This calls only the fixture entry point, never the installer's Program.Main.
$assembly = [Reflection.Assembly]::LoadFrom($library)
$fixtureType = $assembly.GetType('SetupDiagnosticsUiFixture', $true)
$json = $fixtureType.GetMethod('Run').Invoke($null, @($output))
$result = $json | ConvertFrom-Json
if (!$result.success -or $result.assertions -lt 40) { throw 'UI fixture did not complete its expected checks.' }
$report = Join-Path $output 'result.json'
[IO.File]::WriteAllText($report, [string]$json + [Environment]::NewLine, (New-Object Text.UTF8Encoding($false)))
[pscustomobject]@{
    Success = $true
    Assertions = $result.assertions
    Report = $report
    Preview = (Join-Path $output 'setup-diagnostics-ui.png')
    NoRevitPreview = (Join-Path $output 'setup-no-revit.png')
    Scope = $result.scope
}
