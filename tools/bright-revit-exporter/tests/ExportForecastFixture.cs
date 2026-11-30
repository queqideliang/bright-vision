using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using BrightVision.Export;

internal static class ExportForecastFixture
{
    private static int checks;
    private static readonly DateTime Now = new DateTime(2026, 11, 13, 5, 0, 0, DateTimeKind.Utc);
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); checks++; }
    private static bool Near(double a, double b) { return Math.Abs(a - b) < 0.00001; }
    private static ExportForecastRequest Request(long count = 10000)
    { return new ExportForecastRequest { ProfileKey = new String('a', 64), CandidateElements = count, IncludeTextures = true, OptimizeMeshes = true, FastCompression = true }; }
    private static ExportForecastEstimate Estimate(ExportForecastRequest request, IList<ExportForecastSample> history = null)
    { return ExportForecast.Calculate(request, history, Now); }
    private static ExportForecastSample Sample(ExportForecastRequest request, double ratio, DateTime when)
    { return new ExportForecastSample { Request = request.Copy(), ElapsedSeconds = ExportForecast.BaselineSeconds(request) * ratio, UtcTicks = when.Ticks }; }
    private static void Range(ExportForecastEstimate estimate)
    {
        Check(estimate.IsAvailable && ExportForecast.Finite(estimate.ExpectedSeconds) && ExportForecast.Finite(estimate.MinimumSeconds)
            && ExportForecast.Finite(estimate.MaximumSeconds), "Forecast must contain finite available values.");
        Check(estimate.MinimumSeconds > 0 && estimate.MinimumSeconds <= estimate.ExpectedSeconds && estimate.ExpectedSeconds <= estimate.MaximumSeconds,
            "The expected value must remain within a positive uncertainty range.");
        Check(estimate.RangeText.StartsWith("约 ") && estimate.RangeText.Contains(" – "), "User-visible forecast must be an approximate range.");
    }
    private static string SerializeSample(ExportForecastSample sample)
    {
        using (var stream = new MemoryStream()) {
            new DataContractJsonSerializer(typeof(ExportForecastSample)).WriteObject(stream, sample);
            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }
    private static int Main(string[] args)
    {
        try {
            string root = args[0];
            var request = Request(); var baseline = Estimate(request); Range(baseline);
            Check(baseline.CalibrationSamples == 0 && baseline.BasisText.Contains("粗估"), "A first export must say that the estimate is not calibrated.");
            Check(Estimate(Request(20000)).ExpectedSeconds > baseline.ExpectedSeconds, "Larger candidate count must increase the baseline.");
            var empty = Estimate(Request(0)); Range(empty);
            Check(empty.ExpectedSeconds < baseline.ExpectedSeconds, "Empty selection should retain overhead, not full model work.");
            Range(ExportForecast.Calculate(request, null, DateTime.MinValue));
            Range(ExportForecast.Calculate(request, null, DateTime.MaxValue));
            var tiny = Request(0);
            Range(Estimate(tiny, new List<ExportForecastSample> { new ExportForecastSample { Request=tiny.Copy(), ElapsedSeconds=0.1, UtcTicks=Now.Ticks } }));
            var drawings = request.Copy(); drawings.DrawingCount = 3;
            Check(Estimate(drawings).ExpectedSeconds > baseline.ExpectedSeconds, "DWG export work was omitted.");
            var scv = request.Copy(); scv.ExportScv = true;
            Check(Estimate(scv).ExpectedSeconds > baseline.ExpectedSeconds, "SCV conversion work was omitted.");
            var both = drawings.Copy(); both.ExportScv = true;
            Check(Estimate(both).ExpectedSeconds > Estimate(drawings).ExpectedSeconds && Estimate(both).ExpectedSeconds > Estimate(scv).ExpectedSeconds,
                "DWG and SCV must both contribute when selected together.");
            var withoutTextures = request.Copy(); withoutTextures.IncludeTextures = false;
            Check(Estimate(withoutTextures).ExpectedSeconds < baseline.ExpectedSeconds, "Texture work was not reflected.");
            var slowerZip = request.Copy(); slowerZip.FastCompression = false;
            Check(Estimate(slowerZip).ExpectedSeconds > baseline.ExpectedSeconds, "Compression choice was ignored.");
            var binary = request.Copy(); binary.BinaryGeometry = true;
            Check(Estimate(binary).ExpectedSeconds < baseline.ExpectedSeconds, "Binary serialization choice was ignored.");
            var prepass = request.Copy(); prepass.ReuseInstances = true;
            Check(Estimate(prepass).ExpectedSeconds > baseline.ExpectedSeconds, "Instance preparation pass was omitted.");
            var coarse = request.Copy(); coarse.TessellationLevel = 4;
            var fine = request.Copy(); fine.TessellationLevel = 15;
            Check(Estimate(coarse).ExpectedSeconds < Estimate(fine).ExpectedSeconds, "Tessellation work should grow monotonically.");
            var links = request.Copy(); links.HasLinks = true; links.IncompleteLinks = true;
            var linkedEstimate = Estimate(links); Range(linkedEstimate);
            Check(linkedEstimate.MaximumSeconds - linkedEstimate.MinimumSeconds > baseline.MaximumSeconds - baseline.MinimumSeconds
                && linkedEstimate.BasisText.Contains("链接统计不完整"), "Incomplete linked scope must widen uncertainty and be visible.");

            var history = new List<ExportForecastSample> {
                Sample(request, .2, Now.AddMinutes(-5)), Sample(request, .3, Now.AddMinutes(-4)), Sample(request, .3, Now.AddMinutes(-3)),
                Sample(request, .4, Now.AddMinutes(-2)), Sample(request, 80, Now.AddMinutes(-1))
            };
            var calibrated = Estimate(request, history); Range(calibrated);
            Check(calibrated.CalibrationSamples == 5 && Near(calibrated.ExpectedSeconds, baseline.ExpectedSeconds * .3), "Median calibration must resist one severe outlier.");
            Check(calibrated.BasisText.Contains("5 次成功导出校准") && !calibrated.BasisText.Contains("首次粗估"), "Calibration basis must reflect actual matched history.");
            var other = request.Copy(); other.ProfileKey = new String('b', 64);
            Check(Estimate(other, history).CalibrationSamples == 0, "History from another model/view/options profile leaked into this estimate.");
            Check(Estimate(scv, history).CalibrationSamples == 0 && Estimate(drawings, history).CalibrationSamples == 0,
                "Even a mistakenly reused profile hash must not mix different work options.");
            Check(Estimate(Request(500000), history).CalibrationSamples == 0, "Incomparable model sizes must not reuse throughput.");
            var stale = new List<ExportForecastSample> { Sample(request, .3, Now.AddDays(-91)), Sample(request, .3, Now.AddDays(2)) };
            Check(Estimate(request, stale).CalibrationSamples == 0, "Expired or future history must not calibrate.");
            var many = new List<ExportForecastSample>();
            for (int i = 0; i < 20; i++) many.Add(Sample(request, .3, Now.AddMinutes(i - 20)));
            Check(Estimate(request, many).CalibrationSamples == ExportForecast.CalibrationLimit, "Calibration sample scan must be bounded.");
            var poison = new List<ExportForecastSample> { null, Sample(request, .3, Now) };
            poison[1].ElapsedSeconds = Double.NaN;
            Check(Estimate(request, poison).CalibrationSamples == 0, "Non-finite history must be ignored.");
            poison[1].ElapsedSeconds = Double.PositiveInfinity;
            Check(Estimate(request, poison).CalibrationSamples == 0, "Infinite durations must be ignored.");
            Check(!Estimate(null).IsAvailable && !Estimate(Request(-1)).IsAvailable && !Estimate(Request(Int64.MaxValue)).IsAvailable,
                "Unknown, missing and absurd candidate counts must not produce fabricated estimates.");
            var failedProbe = Request(-1); failedProbe.UnavailableReason = "检测到循环链接，无法确定完整候选总量。";
            Check(Estimate(failedProbe).BasisText == failedProbe.UnavailableReason, "Specific probe failure was replaced by a generic estimate failure.");
            Check(ExportForecast.ProgressText(Estimate(failedProbe)).Contains(failedProbe.UnavailableReason)
                && ExportForecast.ProgressText(Estimate(failedProbe)).StartsWith("预计导出时间：暂无法估算"), "Unavailable progress text must remain explicit with its reason.");
            Check(ExportForecast.ProgressText(null) == "预计导出时间：暂无法估算\n尚未取得预估数据。", "Missing forecast must not become a hidden or empty progress message.");
            Check(ExportForecast.ProgressText(ExportForecast.Unavailable(null)).Contains("尚未取得预估数据。"), "Blank failure reason must have a fallback explanation.");
            Check(ExportForecast.ProgressText(baseline) == "初始预计总耗时：" + baseline.RangeText + "\n" + baseline.BasisText, "Available progress text must preserve range and basis.");
            var rounding = Request(2300); rounding.IncludeTextures = false;
            var rounded = Estimate(rounding);
            Check(Near(rounded.ExpectedSeconds, 31.6) && rounded.MinimumSeconds == 1 && rounded.MaximumSeconds == 90
                && rounded.RangeText == "约 1 秒 – 1 分 30 秒", "Visible rounded range and numeric progress boundaries must match without rounding the expected duration.");
            var dayRounding = Request(3000000); dayRounding.IncludeTextures = false;
            var roundedDay = Estimate(dayRounding);
            Check(Near(roundedDay.ExpectedSeconds, 36004) && roundedDay.MinimumSeconds == 14400 && roundedDay.MaximumSeconds == 93600
                && roundedDay.RangeText == "约 4 小时 – 1 天 2 小时", "Day-level text drops minutes, so numeric bounds must be rounded to whole hours too.");
            var cappedRange = Estimate(Request(20000000));
            Check(cappedRange.IsAvailable && cappedRange.MaximumSeconds == ExportForecast.MaximumSeconds
                && cappedRange.RangeText.EndsWith("7 天"), "Rounding must preserve the seven-day upper boundary.");
            var ephemeral = request.Copy(); ephemeral.UnavailableReason = "ephemeral failure must not enter history";
            Check(!SerializeSample(new ExportForecastSample { Request = ephemeral, ElapsedSeconds = 10, UtcTicks = Now.Ticks }).Contains("ephemeral failure"), "Probe diagnostic must not be persisted in forecast calibration history.");
            var invalid = request.Copy(); invalid.DrawingCount = -1;
            Check(!Estimate(invalid).IsAvailable, "Negative drawing counts must be rejected.");
            invalid = request.Copy(); invalid.TessellationLevel = 16;
            Check(!Estimate(invalid).IsAvailable, "Invalid tessellation must be rejected.");
            invalid = Request(ExportForecast.MaximumCandidateElements); invalid.DrawingCount = ExportForecast.MaximumDrawingCount; invalid.ReuseInstances = true;
            Check(!Estimate(invalid).IsAvailable, "Unbounded baseline duration should be reported unavailable.");
            var noKey = request.Copy(); noKey.ProfileKey = null;
            Check(Estimate(noKey).IsAvailable && Estimate(noKey, history).CalibrationSamples == 0, "Missing identity permits a rough estimate but not calibration.");

            string path = Path.Combine(root, "history", "history-v1.json");
            Check(ExportForecastHistory.Load(path).Count == 0 && ExportForecastHistory.Load(null).Count == 0, "Missing history must fall back safely.");
            Check(ExportForecastHistory.RecordSuccess(path, request, 55, Now), "Could not save a successful calibration sample.");
            var loaded = ExportForecastHistory.Load(path);
            Check(loaded.Count == 1 && loaded[0].ElapsedSeconds == 55 && loaded[0].Request.CandidateElements == request.CandidateElements,
                "History round trip lost counts or actual duration.");
            Range(Estimate(request, loaded));
            Check(Estimate(request, loaded).CalibrationSamples == 1 && Near(Estimate(request, loaded).ExpectedSeconds, 55), "A matching saved sample should calibrate equal-sized work.");
            request.CandidateElements = 20000;
            Check(ExportForecastHistory.Load(path)[0].Request.CandidateElements == 10000, "A saved request must not alias a mutable UI request.");
            request.CandidateElements = 10000;
            string serialized = File.ReadAllText(path, Encoding.UTF8);
            Check(!serialized.Contains(root) && !serialized.Contains("modelName") && !serialized.Contains("outputPath"), "History must not persist model names or output paths.");
            Check(!ExportForecastHistory.RecordSuccess(path, request, Double.NaN, Now)
                && !ExportForecastHistory.RecordSuccess(path, request, Double.PositiveInfinity, Now)
                && !ExportForecastHistory.RecordSuccess(path, request, 0, Now)
                && !ExportForecastHistory.RecordSuccess(path, request, ExportForecast.MaximumSeconds + 1, Now), "Invalid elapsed times must not be recorded.");
            Check(File.ReadAllText(path, Encoding.UTF8) == serialized, "Rejected calibration must preserve the previous history bytes.");
            var leakingKey = request.Copy(); leakingKey.ProfileKey = @"C:\project\secret-model.rvt";
            Check(!ExportForecastHistory.RecordSuccess(path, leakingKey, 55, Now), "Profile values must be SHA256, not raw model paths.");
            Check(!ExportForecastHistory.RecordSuccess(null, request, 55, Now), "Missing history location must not throw or succeed.");

            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                Check(!ExportForecastHistory.RecordSuccess(path, request, 44, Now), "Replacing locked history should fail safely.");
                Check(File.ReadAllText(path, Encoding.UTF8) == serialized, "A failed atomic write destroyed existing history.");
            }
            Check(Directory.GetFiles(Path.GetDirectoryName(path), "*.tmp").Length == 0, "Failed atomic writes must remove only their temporary file.");
            Check(ExportForecastHistory.RecordSuccess(path, request, 44, Now.AddMinutes(1)), "History save did not recover from a temporary I/O failure.");
            string blocked = Path.Combine(root, "blocked"); File.WriteAllText(blocked, "not a directory");
            Check(!ExportForecastHistory.RecordSuccess(Path.Combine(blocked, "history.json"), request, 55, Now), "Directory collisions must fail safely.");
            string malformed = Path.Combine(root, "malformed.json");
            File.WriteAllText(malformed, "{ broken"); Check(ExportForecastHistory.Load(malformed).Count == 0, "Corrupt history did not fall back.");
            File.WriteAllText(malformed, serialized.Substring(0, serialized.Length / 2)); Check(ExportForecastHistory.Load(malformed).Count == 0, "Truncated history did not fall back.");
            File.WriteAllText(malformed, "{\"schemaVersion\":2,\"samples\":[]}"); Check(ExportForecastHistory.Load(malformed).Count == 0, "Unsupported history schema must not be learned.");
            using (var stream = new FileStream(malformed, FileMode.Create)) stream.SetLength(ExportForecastHistory.MaximumFileBytes + 1);
            Check(ExportForecastHistory.Load(malformed).Count == 0, "Oversized history must be rejected before parsing.");
            string sampleText = SerializeSample(Sample(request, .3, Now));
            var samplesText = new string[ExportForecastHistory.SampleLimit + 1];
            for (int i = 0; i < samplesText.Length; i++) samplesText[i] = sampleText;
            File.WriteAllText(malformed, "{\"schemaVersion\":1,\"samples\":[" + String.Join(",", samplesText) + "]}");
            Check(ExportForecastHistory.Load(malformed).Count == 0, "Excess sample count must not allocate unbounded forecast work.");
            Check(ExportForecastHistory.RecordSuccess(malformed, request, 55, Now), "A successful export should recover corrupt history.");
            Check(ExportForecastHistory.Load(malformed).Count == 1, "Recovered history should contain only the new valid sample.");
            string capped = Path.Combine(root, "capped.json");
            for (int i = 0; i < 70; i++) Check(ExportForecastHistory.RecordSuccess(capped, request, 50 + i, Now.AddMinutes(i)), "Bounded history save failed.");
            var cappedSamples = ExportForecastHistory.Load(capped);
            Check(cappedSamples.Count == ExportForecastHistory.SampleLimit && cappedSamples[0].ElapsedSeconds == 56 && cappedSamples[cappedSamples.Count - 1].ElapsedSeconds == 119,
                "History must retain the newest valid successes only.");
            Check(new FileInfo(capped).Length <= ExportForecastHistory.MaximumFileBytes, "History exceeded its byte budget.");
            Check(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories).Length == 0, "Fixture left temporary history files behind.");

            string report = "{\"result\":\"PASS\",\"assertions\":" + checks.ToString(CultureInfo.InvariantCulture)
                + ",\"scope\":\"Pure C# forecast ranges, option work, matched success calibration, corruption and bounded atomic local history; no Revit or desktop input\"}";
            File.WriteAllText(Path.Combine(root, "report.json"), report, new UTF8Encoding(false));
            Console.WriteLine("PASS " + checks.ToString(CultureInfo.InvariantCulture) + " forecast assertions");
            return 0;
        } catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
