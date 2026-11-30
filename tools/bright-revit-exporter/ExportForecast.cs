// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace BrightVision.Export
{
    // Detached scalar inputs only. Revit objects must never enter history or the
    // progress-window thread. ProfileKey is a caller-generated SHA-256 digest of
    // the model/view/host/options identity, never a document name or path.
    [DataContract]
    internal sealed class ExportForecastRequest
    {
        [DataMember(Name = "profileKey", Order = 0)] internal string ProfileKey;
        [DataMember(Name = "candidateElements", Order = 1)] internal long CandidateElements;
        [DataMember(Name = "drawingCount", Order = 2)] internal int DrawingCount;
        [DataMember(Name = "hasLinks", Order = 3)] internal bool HasLinks;
        [DataMember(Name = "incompleteLinks", Order = 4)] internal bool IncompleteLinks;
        [DataMember(Name = "includeTextures", Order = 5)] internal bool IncludeTextures;
        [DataMember(Name = "exportScv", Order = 6)] internal bool ExportScv;
        [DataMember(Name = "optimizeMeshes", Order = 7)] internal bool OptimizeMeshes;
        [DataMember(Name = "reuseInstances", Order = 8)] internal bool ReuseInstances;
        [DataMember(Name = "binaryGeometry", Order = 9)] internal bool BinaryGeometry;
        [DataMember(Name = "fastCompression", Order = 10)] internal bool FastCompression;
        [DataMember(Name = "tessellationLevel", Order = 11)] internal int TessellationLevel;
        // Ephemeral probe diagnostics are not calibration data or model identity.
        internal string UnavailableReason;

        internal ExportForecastRequest Copy()
        { return (ExportForecastRequest)MemberwiseClone(); }
    }

    internal sealed class ExportForecastEstimate
    {
        internal bool IsAvailable;
        internal double ExpectedSeconds, MinimumSeconds, MaximumSeconds;
        internal int CalibrationSamples;
        internal string RangeText, BasisText;
    }

    [DataContract]
    internal sealed class ExportForecastSample
    {
        [DataMember(Name = "request", Order = 0)] internal ExportForecastRequest Request;
        [DataMember(Name = "elapsedSeconds", Order = 1)] internal double ElapsedSeconds;
        [DataMember(Name = "utcTicks", Order = 2)] internal long UtcTicks;
    }

    internal static class ExportForecast
    {
        internal const long MaximumCandidateElements = 50000000;
        internal const int MaximumDrawingCount = 10000;
        internal const double MaximumSeconds = 7 * 24 * 60 * 60;
        internal const int CalibrationLimit = 12;

        internal static ExportForecastEstimate Calculate(ExportForecastRequest request, IList<ExportForecastSample> history)
        { return Calculate(request, history, DateTime.UtcNow); }

        internal static ExportForecastEstimate Calculate(ExportForecastRequest request, IList<ExportForecastSample> history, DateTime utcNow)
        {
            if (!ValidRequest(request)) return Unavailable(request != null && !String.IsNullOrWhiteSpace(request.UnavailableReason)
                ? request.UnavailableReason : "未取得有效的构件数量；仍可正常导出。");
            double baseline = BaselineSeconds(request);
            if (!Finite(baseline) || baseline > MaximumSeconds) return Unavailable("模型规模超出当前预估范围；仍可正常导出。");
            var ratios = new List<double>();
            if (ValidProfile(request.ProfileKey) && history != null)
            {
                long newest = utcNow.Ticks + TimeSpan.TicksPerDay;
                long oldest = Math.Max(0, utcNow.Ticks - 90 * TimeSpan.TicksPerDay);
                // History is stored oldest first; the most recent matching
                // successful exports have authority. The scan itself is bounded.
                int first = Math.Max(0, history.Count - ExportForecastHistory.SampleLimit);
                for (int i = history.Count - 1; i >= first && ratios.Count < CalibrationLimit; i--)
                {
                    ExportForecastSample sample = history[i];
                    if (!ValidSample(sample) || sample.UtcTicks < oldest || sample.UtcTicks > newest
                        || !String.Equals(sample.Request.ProfileKey, request.ProfileKey, StringComparison.OrdinalIgnoreCase)
                        || !SameOptions(sample.Request, request) || !ComparableSize(sample.Request, request)) continue;
                    double ratio = sample.ElapsedSeconds / BaselineSeconds(sample.Request);
                    // Very small/large ratios usually indicate a different timer
                    // scope. Keep a broad allowed range; never learn NaN or zero.
                    if (Finite(ratio) && ratio >= 0.02 && ratio <= 100) ratios.Add(ratio);
                }
            }
            ratios.Sort();
            double factor = ratios.Count == 0 ? 1 : Median(ratios);
            double expected = Math.Max(1, Math.Min(MaximumSeconds, baseline * factor));
            double lower = ratios.Count == 0 ? 0.4 : ratios.Count < 3 ? 0.5 : 0.65;
            double upper = ratios.Count == 0 ? 2.5 : ratios.Count < 3 ? 2.0 : 1.65;
            if (request.HasLinks) { lower = Math.Min(lower, 0.4); upper = Math.Max(upper, 2.5); }
            if (request.IncompleteLinks) { lower = Math.Min(lower, 0.25); upper = Math.Max(upper, 4); }
            double minimum = expected * lower, maximum = expected * upper;
            if (ratios.Count >= 3)
            {
                minimum = Math.Min(minimum, baseline * ratios[(ratios.Count - 1) / 4] * 0.8);
                maximum = Math.Max(maximum, baseline * ratios[((ratios.Count - 1) * 3) / 4] * 1.2);
            }
            minimum = Math.Max(1, minimum);
            maximum = Math.Min(MaximumSeconds, Math.Max(minimum + 1, maximum));
            // The progress window compares elapsed time with these boundaries.
            // Round once here so the visible range and overrun clock agree.
            long quantum = maximum < 60 ? 5 : maximum < 3600 ? 30 : maximum < 86400 ? 300 : 3600;
            minimum = Math.Max(1, Math.Floor(minimum / quantum) * quantum);
            maximum = Math.Min(MaximumSeconds, Math.Max(minimum + 1, Math.Ceiling(maximum / quantum) * quantum));
            string basis = ratios.Count == 0
                ? "首次粗估，尚无本机相同模型、视图及选项的成功记录。"
                : "根据本机相同模型、视图及选项的 " + ratios.Count.ToString(CultureInfo.InvariantCulture) + " 次成功导出校准。";
            if (request.IncompleteLinks) basis += " 链接统计不完整，误差可能较大。";
            else if (request.HasLinks) basis += " 链接构件按候选数量估算。";
            basis += " 复杂曲面、图纸和磁盘速度可能使实际耗时超出区间。";
            return new ExportForecastEstimate {
                IsAvailable = true, ExpectedSeconds = expected, MinimumSeconds = minimum, MaximumSeconds = maximum,
                CalibrationSamples = ratios.Count, RangeText = FormatRange(minimum, maximum), BasisText = basis
            };
        }

        // Deliberately conservative BV heuristics, not measured throughput or
        // another exporter's constants. Successful exports calibrate the whole
        // command wall-clock duration, so nested performance counters are not added.
        internal static double BaselineSeconds(ExportForecastRequest request)
        {
            double geometry = request.CandidateElements * 0.010;
            if (request.IncludeTextures) geometry *= 1.2;
            if (!request.OptimizeMeshes) geometry *= 1.15;
            if (request.ReuseInstances) geometry *= 1.4;
            if (request.TessellationLevel > 0) geometry *= 0.6 + request.TessellationLevel * 0.05;
            double packaging = request.CandidateElements * (request.FastCompression ? 0.002 : 0.004);
            if (request.BinaryGeometry) packaging *= 0.75;
            double drawings = request.DrawingCount * 15.0;
            double scv = request.ExportScv ? 3 + request.CandidateElements * 0.003 : 0;
            return 4 + geometry + packaging + drawings + scv;
        }

        internal static bool ValidRequest(ExportForecastRequest request)
        {
            return request != null && request.CandidateElements >= 0 && request.CandidateElements <= MaximumCandidateElements
                && request.DrawingCount >= 0 && request.DrawingCount <= MaximumDrawingCount
                && request.TessellationLevel >= 0 && request.TessellationLevel <= 15;
        }
        internal static bool ValidProfile(string key)
        {
            if (key == null || key.Length != 64) return false;
            foreach (char c in key) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
            return true;
        }
        internal static bool ValidSample(ExportForecastSample sample)
        {
            return sample != null && ValidRequest(sample.Request) && ValidProfile(sample.Request.ProfileKey)
                && Finite(sample.ElapsedSeconds) && sample.ElapsedSeconds >= 0.1 && sample.ElapsedSeconds <= MaximumSeconds
                && sample.UtcTicks > 0 && sample.UtcTicks <= DateTime.MaxValue.Ticks;
        }
        private static bool SameOptions(ExportForecastRequest a, ExportForecastRequest b)
        {
            return a.DrawingCount == b.DrawingCount && a.HasLinks == b.HasLinks && a.IncompleteLinks == b.IncompleteLinks
                && a.IncludeTextures == b.IncludeTextures && a.ExportScv == b.ExportScv && a.OptimizeMeshes == b.OptimizeMeshes
                && a.ReuseInstances == b.ReuseInstances && a.BinaryGeometry == b.BinaryGeometry
                && a.FastCompression == b.FastCompression && a.TessellationLevel == b.TessellationLevel;
        }
        private static bool ComparableSize(ExportForecastRequest a, ExportForecastRequest b)
        {
            if (a.CandidateElements == 0 || b.CandidateElements == 0) return a.CandidateElements == b.CandidateElements;
            double factor = (double)b.CandidateElements / a.CandidateElements;
            return factor >= 0.25 && factor <= 4;
        }
        private static double Median(List<double> sorted)
        { int middle = sorted.Count / 2; return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2; }
        internal static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
        internal static ExportForecastEstimate Unavailable(string reason)
        { return new ExportForecastEstimate { IsAvailable = false, RangeText = "暂无法预估", BasisText = reason }; }
        internal static string ProgressText(ExportForecastEstimate estimate)
        {
            if (estimate != null && estimate.IsAvailable)
                return "初始预计总耗时：" + estimate.RangeText + "\n" + estimate.BasisText;
            return "预计导出时间：暂无法估算\n" + (estimate != null && !String.IsNullOrWhiteSpace(estimate.BasisText)
                ? estimate.BasisText : "尚未取得预估数据。");
        }
        private static string FormatRange(double minimum, double maximum)
        {
            return "约 " + FormatSeconds((long)minimum) + " – " + FormatSeconds((long)maximum);
        }
        private static string FormatSeconds(long seconds)
        {
            if (seconds < 60) return seconds.ToString(CultureInfo.InvariantCulture) + " 秒";
            long minutes = seconds / 60;
            if (minutes < 60) return minutes.ToString(CultureInfo.InvariantCulture) + " 分" + (seconds % 60 == 0 ? "钟" : " " + (seconds % 60).ToString(CultureInfo.InvariantCulture) + " 秒");
            long hours = minutes / 60;
            if (hours < 24) return hours.ToString(CultureInfo.InvariantCulture) + " 小时" + (minutes % 60 == 0 ? "" : " " + (minutes % 60).ToString(CultureInfo.InvariantCulture) + " 分");
            return (hours / 24).ToString(CultureInfo.InvariantCulture) + " 天" + (hours % 24 == 0 ? "" : " " + (hours % 24).ToString(CultureInfo.InvariantCulture) + " 小时");
        }
    }

    internal static class ExportForecastHistory
    {
        internal const int SampleLimit = 64;
        internal const int MaximumFileBytes = 131072;
        [DataContract]
        private sealed class HistoryFile
        {
            [DataMember(Name = "schemaVersion", Order = 0)] internal int SchemaVersion;
            [DataMember(Name = "samples", Order = 1)] internal List<ExportForecastSample> Samples;
        }
        internal static string DefaultPath
        {
            get {
                try {
                    string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    return String.IsNullOrWhiteSpace(local) ? null : Path.Combine(local, "BrightVision", "ExportForecast", "history-v1.json");
                } catch (Exception) { return null; }
            }
        }
        private static DataContractJsonSerializer Serializer()
        { return new DataContractJsonSerializer(typeof(HistoryFile), new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = 4096 }); }

        internal static IList<ExportForecastSample> Load(string path)
        {
            var valid = new List<ExportForecastSample>();
            try {
                if (String.IsNullOrWhiteSpace(path) || !File.Exists(path) || !SafePath(path)) return valid;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                    if (stream.Length <= 0 || stream.Length > MaximumFileBytes) return valid;
                    HistoryFile data = Serializer().ReadObject(stream) as HistoryFile;
                    if (data == null || data.SchemaVersion != 1 || data.Samples == null || data.Samples.Count > SampleLimit) return valid;
                    foreach (var sample in data.Samples) if (ExportForecast.ValidSample(sample)) valid.Add(sample);
                }
                valid.Sort(delegate(ExportForecastSample a, ExportForecastSample b) { return a.UtcTicks.CompareTo(b.UtcTicks); });
            } catch (Exception) { valid.Clear(); }
            return valid;
        }

        // Called only after the entire requested export has succeeded. Failure to
        // retain calibration is advisory and must never turn a saved model into a
        // failed export. Atomic replace preserves the previous file on I/O errors.
        internal static bool RecordSuccess(string path, ExportForecastRequest request, double elapsedSeconds)
        { return RecordSuccess(path, request, elapsedSeconds, DateTime.UtcNow); }
        internal static bool RecordSuccess(string path, ExportForecastRequest request, double elapsedSeconds, DateTime utcNow)
        {
            string temporary = null;
            try {
                var sample = new ExportForecastSample { Request = request == null ? null : request.Copy(), ElapsedSeconds = elapsedSeconds, UtcTicks = utcNow.Ticks };
                if (!ExportForecast.ValidSample(sample) || String.IsNullOrWhiteSpace(path) || !SafePath(path)) return false;
                var samples = new List<ExportForecastSample>(Load(path));
                samples.Add(sample);
                samples.Sort(delegate(ExportForecastSample a, ExportForecastSample b) { return a.UtcTicks.CompareTo(b.UtcTicks); });
                if (samples.Count > SampleLimit) samples.RemoveRange(0, samples.Count - SampleLimit);
                byte[] bytes;
                using (var stream = new MemoryStream()) {
                    Serializer().WriteObject(stream, new HistoryFile { SchemaVersion = 1, Samples = samples });
                    if (stream.Length > MaximumFileBytes) return false;
                    bytes = stream.ToArray();
                }
                string full = Path.GetFullPath(path), directory = Path.GetDirectoryName(full);
                Directory.CreateDirectory(directory);
                temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
                // Both files are our own advisory cache in the same directory.
                // Some Windows filesystems deny ACL/metadata merging although
                // replacement is allowed; this flag keeps replacement atomic
                // while allowing the new file's inherited metadata in that case.
                if (File.Exists(full)) File.Replace(temporary, full, null, true);
                else File.Move(temporary, full);
                temporary = null;
                return true;
            } catch (Exception) { return false; }
            finally { if (temporary != null) { try { File.Delete(temporary); } catch (Exception) { } } }
        }
        private static bool SafePath(string path)
        {
            string full = Path.GetFullPath(path);
            if (full.Substring(Path.GetPathRoot(full).Length).Contains(":")) return false;
            for (string cursor = full; !String.IsNullOrEmpty(cursor); cursor = Path.GetDirectoryName(cursor)) {
                if ((File.Exists(cursor) || Directory.Exists(cursor)) && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0) return false;
            }
            return true;
        }
    }
}
