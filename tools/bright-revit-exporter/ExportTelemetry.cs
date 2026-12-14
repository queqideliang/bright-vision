// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace BrightVision.Export
{
    // Immutable values only: safe for the progress window to read on its own STA.
    // Unknown byte counts stay null; counters describe work completed, not a percentage.
    internal sealed class ExportProgressSnapshot
    {
        internal string Stage { get; private set; }
        internal long Components { get; private set; }
        internal long Nodes { get; private set; }
        internal long Meshes { get; private set; }
        internal long Triangles { get; private set; }
        internal long? ModelJsonBytes { get; private set; }
        internal long? BinaryGeometryBytes { get; private set; }
        internal long? AssetBytes { get; private set; }
        internal long? ZipBytes { get; private set; }
        internal string DocumentScope { get; private set; }
        internal string LinkScope { get; private set; }
        internal string ElementId { get; private set; }
        internal string UniqueId { get; private set; }
        internal string ElementName { get; private set; }
        internal string Category { get; private set; }

        internal ExportProgressSnapshot(string stage, long components = 0, long nodes = 0, long meshes = 0, long triangles = 0,
            long? modelJsonBytes = null, long? assetBytes = null, long? zipBytes = null,
            string documentScope = null, string linkScope = null, string elementId = null,
            string uniqueId = null, string elementName = null, string category = null, long? binaryGeometryBytes = null)
        {
            Stage = ExportTelemetry.Bound(stage, 256); Components = Math.Max(0, components); Nodes = Math.Max(0, nodes);
            Meshes = Math.Max(0, meshes); Triangles = Math.Max(0, triangles);
            ModelJsonBytes = NonNegative(modelJsonBytes); AssetBytes = NonNegative(assetBytes); ZipBytes = NonNegative(zipBytes);
            BinaryGeometryBytes = NonNegative(binaryGeometryBytes);
            DocumentScope = ExportTelemetry.Bound(documentScope, 4096); LinkScope = ExportTelemetry.Bound(linkScope, 4096);
            ElementId = ExportTelemetry.Bound(elementId, 256); UniqueId = ExportTelemetry.Bound(uniqueId, 512);
            ElementName = ExportTelemetry.Bound(elementName, 2048); Category = ExportTelemetry.Bound(category, 1024);
        }
        private static long? NonNegative(long? value) { return value.HasValue && value.Value >= 0 ? value : null; }
    }

    internal sealed class ExportTelemetryState
    {
        internal string Status { get; private set; }
        internal DateTime TimestampUtc { get; private set; }
        internal long ElapsedMilliseconds { get; private set; }
        internal ExportProgressSnapshot Progress { get; private set; }
        internal string Exception { get; private set; }
        internal string Hint { get; private set; }
        internal bool IsTerminal { get { return Status != "running"; } }
        internal ExportTelemetryState(string status, DateTime timestamp, long elapsed, ExportProgressSnapshot progress, string error, string hint)
        { Status = status; TimestampUtc = timestamp; ElapsedMilliseconds = elapsed; Progress = progress; Exception = error; Hint = hint; }
    }

    // One producer (the export thread), any number of read-only snapshot consumers.
    // No Revit dependency, no model access, no timer and no background file writes.
    internal sealed class ExportTelemetry : IDisposable
    {
        private readonly Func<DateTime> utcNow;
        private readonly Func<long> elapsed;
        private readonly string outputPath, modelName, viewName, hostVersion;
        private volatile ExportTelemetryState latest;
        private volatile string diagnosticError;
        private volatile bool hasWritten;
        private long nextWriteMilliseconds;
        private const long LogLimitBytes = 32L * 1024 * 1024;
        private long logBytes;
        private bool logTruncated;
        private IDictionary<string, object> performanceTimings;
        private IDictionary<string, object> forecast;
        internal string DiagnosticDirectory { get; private set; }
        internal string ModelName { get { return modelName; } }
        internal string OutputPath { get { return outputPath; } }
        internal string ProgressPath { get { return DiagnosticDirectory == null ? null : Path.Combine(DiagnosticDirectory, "progress.json"); } }
        internal string LogPath { get { return DiagnosticDirectory == null ? null : Path.Combine(DiagnosticDirectory, "export.log.jsonl"); } }
        internal ExportTelemetryState Latest { get { return latest; } }
        internal long ElapsedMilliseconds { get { var state = latest; return state.IsTerminal ? state.ElapsedMilliseconds : Math.Max(0, elapsed()); } }
        internal string DiagnosticError { get { return diagnosticError; } }
        internal string LogDescription
        {
            get
            {
                if (diagnosticError != null) return "导出诊断未能完整写入：" + diagnosticError + (hasWritten ? "\n已有记录：" + DiagnosticDirectory : "");
                return hasWritten ? "导出诊断：" + DiagnosticDirectory : "导出诊断尚未写入。";
            }
        }

        internal static ExportTelemetry Start(string outputPath, string modelName, string viewName, string hostVersion)
        {
            Stopwatch watch = Stopwatch.StartNew();
            string local = null;
            try { local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } catch (Exception) { }
            string directory = String.IsNullOrWhiteSpace(local) ? null : Path.Combine(local, "BrightVision", "Diagnostics", "Exports",
                DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
            return new ExportTelemetry(directory, outputPath, modelName, viewName, hostVersion,
                delegate { return DateTime.UtcNow; }, delegate { return watch.ElapsedMilliseconds; });
        }

        // Explicit directory/clock injection keeps fixtures local and deterministic.
        internal ExportTelemetry(string directory, string outputPath, string modelName, string viewName, string hostVersion,
            Func<DateTime> utcNow, Func<long> elapsedMilliseconds)
        {
            DiagnosticDirectory = directory; this.outputPath = Bound(outputPath, 4096); this.modelName = Bound(modelName, 2048);
            this.viewName = Bound(viewName, 2048); this.hostVersion = Bound(hostVersion, 256);
            this.utcNow = utcNow; elapsed = elapsedMilliseconds;
            latest = State("running", new ExportProgressSnapshot("starting"), null, null);
            Persist(latest);
        }

        internal void ReportSnapshot(ExportProgressSnapshot snapshot)
        {
            if (snapshot == null || latest.IsTerminal) return;
            ExportTelemetryState state = State("running", snapshot, null, null);
            latest = state; // Publish before I/O, so readers never wait on disk.
            if (state.ElapsedMilliseconds >= nextWriteMilliseconds) Persist(state);
        }
        // Detached values captured at manifest/failure time on the export thread.
        // No extra log write and no per-face snapshot allocation.
        internal void SetPerformanceTimings(IDictionary<string, object> fields)
        { if (!latest.IsTerminal) performanceTimings = fields; }
        internal void SetForecast(bool available, string displayText, string reason, long? candidateElements,
            double? minimumSeconds, double? maximumSeconds)
        {
            if (latest.IsTerminal) return;
            forecast = Fields("available", available, "displayText", Bound(displayText, 4096), "reason", Bound(reason, 4096),
                "candidateElements", candidateElements, "minimumSeconds", minimumSeconds, "maximumSeconds", maximumSeconds);
            Persist(latest);
        }
        internal void Complete(string hint = null) { Finish("completed", null, hint); }
        // A committed BV ZIP remains usable when a later requested step fails
        // or is cancelled. This is terminal, but never full-request success.
        internal void Partial(Exception error, string hint) { Finish("partial", ErrorText(error), hint); }
        internal void Fail(Exception error, string hint = null) { Finish("failed", ErrorText(error), hint); }
        internal void Cancel(string hint = null) { Finish("cancelled", null, hint ?? "用户取消导出，未生成完成状态的模型包。"); }
        public void Dispose()
        {
            if (!latest.IsTerminal) Fail(new InvalidOperationException("Export ended without a terminal status."), "导出流程提前结束，请查看最后记录的阶段和构件。");
        }
        private void Finish(string status, string error, string hint)
        {
            if (latest.IsTerminal) return; // The first terminal state is authoritative.
            ExportTelemetryState state = State(status, latest.Progress, Bound(error, 32768), Bound(hint, 4096));
            latest = state;
            Persist(state); // Terminal evidence must not be lost to the one-second throttle.
        }
        private ExportTelemetryState State(string status, ExportProgressSnapshot progress, string error, string hint)
        { return new ExportTelemetryState(status, utcNow(), Math.Max(0, elapsed()), progress, error, hint); }

        private void Persist(ExportTelemetryState state)
        {
            nextWriteMilliseconds = state.ElapsedMilliseconds + 1000;
            if (String.IsNullOrWhiteSpace(DiagnosticDirectory)) { diagnosticError = "本地应用数据目录不可用。"; return; }
            string temporary = null;
            try
            {
                Directory.CreateDirectory(DiagnosticDirectory);
                string json = Json.Encode(ToFields(state));
                temporary = ProgressPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temporary, json, new UTF8Encoding(false));
                if (File.Exists(ProgressPath)) File.Replace(temporary, ProgressPath, null);
                else File.Move(temporary, ProgressPath);
                temporary = null; hasWritten = true;
                string line = json + Environment.NewLine;
                long bytes = Encoding.UTF8.GetByteCount(line);
                if (state.IsTerminal || logBytes + bytes <= LogLimitBytes)
                {
                    File.AppendAllText(LogPath, line, new UTF8Encoding(false)); logBytes += bytes;
                }
                else logTruncated = true; // Keep updating progress.json; reserve one final log record.
                diagnosticError = null;
            }
            catch (Exception error) { diagnosticError = Bound(error.GetType().Name + ": " + error.Message, 2048); }
            finally
            {
                if (temporary != null) { try { File.Delete(temporary); } catch (Exception) { } }
            }
        }

        private IDictionary<string, object> ToFields(ExportTelemetryState state)
        {
            ExportProgressSnapshot p = state.Progress;
            return Fields("schemaVersion", 1, "product", "BRIGHT VISION", "timestampUtc", state.TimestampUtc.ToString("o", CultureInfo.InvariantCulture),
                "exporterVersion", typeof(ExportTelemetry).Assembly.GetName().Version.ToString(), "forecast", forecast,
                "status", state.Status, "stage", p.Stage, "elapsedMilliseconds", state.ElapsedMilliseconds,
                "outputPath", outputPath, "modelName", modelName, "viewName", viewName, "hostVersion", hostVersion,
                "components", p.Components, "nodes", p.Nodes, "meshes", p.Meshes, "triangles", p.Triangles,
                "modelJsonBytes", p.ModelJsonBytes, "binaryGeometryBytes", p.BinaryGeometryBytes, "assetBytes", p.AssetBytes, "zipBytes", p.ZipBytes,
                "lastSource", Fields("documentScope", p.DocumentScope, "linkScope", p.LinkScope, "elementId", p.ElementId,
                    "uniqueId", p.UniqueId, "name", p.ElementName, "category", p.Category),
                "performanceTimings", performanceTimings,
                "exception", state.Exception, "hint", state.Hint, "logTruncated", logTruncated);
        }
        private static Dictionary<string, object> Fields(params object[] pairs)
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i < pairs.Length; i += 2) result.Add((string)pairs[i], pairs[i + 1]);
            return result;
        }
        private static string ErrorText(Exception error)
        {
            if (error == null) return null;
            try { return Bound(error.ToString(), 32768); }
            catch (Exception) { return "Exception details could not be formatted."; }
        }
        internal static string Bound(string value, int length)
        { return value == null || value.Length <= length ? value : value.Substring(0, length) + "…"; }
    }
}
