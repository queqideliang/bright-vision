#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$RevitInstall = (Join-Path $env:ProgramFiles 'Autodesk\Revit 2020'),
    [string]$OutputPath = (Join-Path $PSScriptRoot 'artifacts\net48-revit2020')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..'))
$outputDirectory = [IO.Path]::GetFullPath($OutputPath)
if (!$outputDirectory.StartsWith($workspaceRoot.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Host test build output must stay inside this workspace.'
}
$source = Join-Path $PSScriptRoot 'HostAcceptanceApp.cs'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$framework = 'C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$references = @((Join-Path $RevitInstall 'RevitAPI.dll'), (Join-Path $RevitInstall 'RevitAPIUI.dll'))
foreach ($referencePath in $references) {
    if (!(Test-Path -LiteralPath $referencePath -PathType Leaf)) { throw "Real host API reference missing: $referencePath" }
    if ((Get-Item -LiteralPath $referencePath).VersionInfo.FileMajorPart -ne 20) { throw "Expected Revit 2020 API: $referencePath" }
}
foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll','System.Web.Extensions.dll')) {
    $references += Join-Path $framework $name
}
foreach ($requiredPath in @($source,$compiler) + $references) {
    if (!(Test-Path -LiteralPath $requiredPath -PathType Leaf)) { throw "Build prerequisite missing: $requiredPath" }
}
[void][IO.Directory]::CreateDirectory($outputDirectory)
$assembly = Join-Path $outputDirectory 'Bright.Vision.HostAcceptance.dll'
$arguments = @('/nologo','/noconfig','/target:library','/platform:x64','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',"/out:$assembly")
$arguments += @($references | ForEach-Object { "/reference:$_" })
$arguments += $source
& $compiler @arguments
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $assembly -PathType Leaf)) { throw 'Isolated Revit host test compilation failed.' }
$manifest = [ordered]@{
    schemaVersion = 1
    testOnly = $true
    assemblyPath = $assembly
    fullClassName = 'BrightVision.HostAcceptance.App'
    runtime = 'net48'
    host = 'Revit2020'
    source = [ordered]@{path=$source;sha256=(Get-FileHash -LiteralPath $source).Hash.ToLowerInvariant()}
    assembly = [ordered]@{version=[Reflection.AssemblyName]::GetAssemblyName($assembly).Version.ToString();sha256=(Get-FileHash -LiteralPath $assembly).Hash.ToLowerInvariant();bytes=(Get-Item -LiteralPath $assembly).Length}
    sourceApi = @($references[0..1] | ForEach-Object { [ordered]@{path=$_;version=(Get-Item -LiteralPath $_).VersionInfo.FileVersion;sha256=(Get-FileHash -LiteralPath $_).Hash.ToLowerInvariant()} })
    configuredEnvironment = @('BRIGHT_HOST_ACCEPTANCE_CONFIG','BRIGHT_HOST_ACCEPTANCE_RUN_ID')
    configFields = @('runId','modelPath','outputDirectory','exporterPath','expectedExporterSha256')
    registered = $false
    hostStarted = $false
    hostVerified = $false
}
$manifestPath = Join-Path $outputDirectory 'build-manifest.json'
[IO.File]::WriteAllText($manifestPath,($manifest | ConvertTo-Json -Depth 10),(New-Object Text.UTF8Encoding($false)))
[pscustomobject]@{Result='Built';Assembly=$assembly;FullClassName=$manifest.fullClassName;Manifest=$manifestPath;Registered=$false;HostStarted=$false}
