#requires -Version 5.1
[CmdletBinding()]
param([string]$ReferenceCache)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$moduleDirectory = Split-Path $PSScriptRoot -Parent
if (!$ReferenceCache) { $ReferenceCache = Join-Path (Split-Path $moduleDirectory -Parent) 'revit-reference-cache' }
$testOutput = Join-Path $moduleDirectory ('artifacts\tests\drawing-attachments-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testOutput)
$sourcePath = Join-Path $moduleDirectory 'ExportAttachments.cs'
$source = [IO.File]::ReadAllText($sourcePath)
$start = $source.IndexOf('        internal void Write(Document root)', [StringComparison]::Ordinal)
$end = $source.IndexOf('        private static List<object> Values(', [StringComparison]::Ordinal)
if ($start -lt 0 -or $end -le $start) { throw 'Could not locate the production drawing attachment methods.' }
# Compile the exact production Write/WriteDrawings methods against test API
# doubles. The target Revit assemblies are neither loaded nor executed.
$methods = $source.Substring($start, $end - $start)
$slice = @'
using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.Revit.DB;
using BrightVision.Export;
namespace BrightVision.Revit {
internal sealed class ExportAttachments {
 internal PackageWriter writer;
 internal ExportOptions options;
 internal readonly Dictionary<string, Dictionary<string, object>> systems = new Dictionary<string, Dictionary<string, object>>();
 internal readonly Dictionary<string, Dictionary<string, object>> spaces = new Dictionary<string, Dictionary<string, object>>();
 internal readonly Dictionary<string, Dictionary<string, object>> disciplines = new Dictionary<string, Dictionary<string, object>>();
 internal readonly List<object> grids = new List<object>(), drawings = new List<object>();
 internal int spaceUnassigned, drawingFileCount;
 internal bool cancelled;
 private void CheckCancel() { if (cancelled) throw new OperationCanceledException(); }
 private void Warn(string message) { writer.Warnings.Add(message); }
 private static List<object> Values(Dictionary<string, Dictionary<string, object>> values) { return new List<object>(); }
'@
$slice += $methods + "`n} }"
$slicePath = Join-Path $testOutput 'ProductionDrawingMethods.cs'
[IO.File]::WriteAllText($slicePath, $slice, [Text.UTF8Encoding]::new($false))
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$fixture = Join-Path $testOutput 'DrawingAttachmentsFixture.exe'
$arguments = @('/nologo','/noconfig','/target:exe','/platform:anycpu','/optimize+','/codepage:65001','/langversion:5','/nostdlib+',('/out:' + $fixture))
foreach ($name in @('mscorlib.dll','System.dll','System.Core.dll','System.Runtime.Serialization.dll','System.Xml.dll')) {
 $arguments += '/reference:' + (Join-Path $ReferenceCache ('framework\net45\' + $name))
}
$arguments += $slicePath
$arguments += Join-Path $moduleDirectory 'ExportOptions.cs'
$arguments += Join-Path $moduleDirectory 'ExportForecast.cs'
$arguments += Join-Path $PSScriptRoot 'DrawingAttachmentsFixture.cs'
& $compiler @arguments
if ($LASTEXITCODE -ne 0) { throw 'Drawing fixture compilation failed.' }
& $fixture $testOutput
if ($LASTEXITCODE -ne 0) { throw 'Drawing attachment verification failed.' }
[pscustomobject]@{ Result='PASS'; Output=$testOutput; SourceSha256=(Get-FileHash -LiteralPath $sourcePath -Algorithm SHA256).Hash; Scope='Production drawing methods with fake Revit and package sinks; no native DWG export.' }
