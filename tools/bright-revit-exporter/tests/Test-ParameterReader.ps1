#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$OutputPath,
    [string]$ReferenceCache = (Join-Path $PSScriptRoot '..\..\revit-reference-cache'),
    [switch]$PropertyProfileOnly
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputPath)
if (Test-Path -LiteralPath (Join-Path $output 'report.json')) { throw 'Choose a fresh output directory.' }
$null = [IO.Directory]::CreateDirectory($output)
$module = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$framework = Join-Path ([IO.Path]::GetFullPath($ReferenceCache)) 'framework\net45'
$sources = @('Json.cs','PackageWriter.cs','ExportCapacityPolicy.cs','RevitParameterDisplayCache.cs','RevitParameterReader.cs') | ForEach-Object { Join-Path $module $_ }
$sources += @('ParameterReaderApiStubs.cs','ParameterReaderFixture.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$runs = @()
foreach ($variant in @('legacy','2024')) {
    $exe = Join-Path $output ('ParameterReader-' + $variant + '.exe')
    $arguments = @('/nologo','/noconfig','/target:exe','/platform:anycpu','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:' + $exe))
    if ($variant -eq '2024') { $arguments += '/define:REVIT_2024_OR_GREATER' }
    foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll','System.IO.Compression.dll')) { $arguments += '/reference:' + (Join-Path $framework $name) }
    & (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') @arguments @sources
    if ($LASTEXITCODE -ne 0) { throw 'Parameter reader fixture compilation failed.' }
    # 独立隐藏的子进程捕获输出，避免新建控制台进程影响外层自动化管道生命周期。
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $exe; $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    if ($PropertyProfileOnly) { $start.Arguments = '--property-profile' }
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $fixtureProcess = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $fixtureProcess.StandardOutput.ReadToEndAsync(); $stderr = $fixtureProcess.StandardError.ReadToEndAsync()
        $fixtureProcess.WaitForExit()
        $result = $stdout.GetAwaiter().GetResult()
        if ($fixtureProcess.ExitCode -ne 0) { throw ('Parameter reader fixture failed: ' + $stderr.GetAwaiter().GetResult()) }
        if (!$result.Trim()) { throw 'Parameter reader fixture returned no report.' }
    } finally { $fixtureProcess.Dispose() }
    $runs += [ordered]@{ variant=$variant; output=($result -join "`n") }
}
$report = [ordered]@{ result='PASS'; scope='Production parameter reader with fake Revit API; no host execution'; sourceFiles=@($sources | ForEach-Object { @{name=[IO.Path]::GetFileName($_);sha256=(Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant()} }); runs=$runs }
[IO.File]::WriteAllText((Join-Path $output 'report.json'),($report | ConvertTo-Json -Depth 8),(New-Object Text.UTF8Encoding($false)))
$runs | ConvertTo-Json -Depth 4
