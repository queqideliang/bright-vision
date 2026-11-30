using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using BrightVision.Export;

internal static class ExportTelemetryFixture
{
    private static int checks;
    private static readonly JavaScriptSerializer json = new JavaScriptSerializer();
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); checks++; }
    private static Dictionary<string, object> Read(string path) { return json.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8)); }
    private static ExportTelemetry Create(string path, Func<long> elapsed)
    { return new ExportTelemetry(path, "chosen-model.zip", "合模\"一\n", "三维", "2018", delegate { return new DateTime(2026, 10, 31, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(elapsed()); }, elapsed); }
    private static int Main(string[] args)
    {
        try
        {
            string root = args[0]; long milliseconds = 0;
            var telemetry = Create(Path.Combine(root, "throttle"), delegate { return milliseconds; });
            Check(File.Exists(telemetry.ProgressPath), "Initial progress was not persisted: " + telemetry.DiagnosticError);
            Check(File.ReadAllLines(telemetry.LogPath).Length == 1, "Expected one startup record.");
            Check(telemetry.Latest.Status == "running" && telemetry.Latest.Progress.Stage == "starting", "Initial state is wrong.");
            var previous = telemetry.Latest;
            for (milliseconds = 1; milliseconds < 1000; milliseconds++)
                telemetry.ReportSnapshot(new ExportProgressSnapshot("geometry", milliseconds, milliseconds * 2, milliseconds * 3, milliseconds * 100));
            Check(File.ReadAllLines(telemetry.LogPath).Length == 1, "Sub-second updates were written to disk.");
            Check(telemetry.Latest.Progress.Components == 999 && previous.Progress.Components == 0, "Latest snapshot was stale or earlier snapshot mutated.");
            telemetry.ReportSnapshot(new ExportProgressSnapshot("geometry", 123, 2000001, 44, 5000000000L,
                8000000000L, 0, null, "doc\"A", "link-A", "321", "uid", "墙\n一", "墙", 9000000000L));
            Check(File.ReadAllLines(telemetry.LogPath).Length == 2, "One-second update was not written: " + telemetry.DiagnosticError);
            var recorded = Read(telemetry.ProgressPath);
            Check(Convert.ToInt64(recorded["triangles"]) == 5000000000L && Convert.ToInt64(recorded["modelJsonBytes"]) == 8000000000L, "64-bit counters were truncated.");
            Check(Convert.ToInt64(recorded["binaryGeometryBytes"]) == 9000000000L && telemetry.Latest.Progress.BinaryGeometryBytes == 9000000000L, "Binary byte count must remain distinct and 64-bit.");
            Check(recorded["zipBytes"] == null && Convert.ToInt64(recorded["assetBytes"]) == 0, "Unknown and zero bytes were conflated.");
            Check((string)recorded["modelName"] == "合模\"一\n", "Model metadata was not JSON escaped.");
            var source = (Dictionary<string, object>)recorded["lastSource"];
            Check((string)source["documentScope"] == "doc\"A" && (string)source["linkScope"] == "link-A" && (string)source["elementId"] == "321" && (string)source["name"] == "墙\n一", "Source context was lost.");
            milliseconds = 1001;
            telemetry.ReportSnapshot(new ExportProgressSnapshot("geometry", 124, 2000002, 45, 5000000001L, elementId: "322"));
            telemetry.Fail(new InvalidDataException("node error", new IOException("source detail")), "建议分批导出。");
            Check(File.ReadAllLines(telemetry.LogPath).Length == 3, "Terminal evidence was throttled.");
            recorded = Read(telemetry.ProgressPath);
            Check((string)recorded["status"] == "failed" && Convert.ToInt64(recorded["components"]) == 124, "Failure lost the latest unpublished progress.");
            Check(((string)recorded["exception"]).Contains("source detail") && (string)recorded["hint"] == "建议分批导出。", "Exception or actionable hint was lost.");
            milliseconds = 5000; telemetry.Complete(); telemetry.Cancel(); telemetry.Dispose();
            telemetry.ReportSnapshot(new ExportProgressSnapshot("wrong", 999));
            Check(telemetry.Latest.Status == "failed" && telemetry.ElapsedMilliseconds == 1001 && File.ReadAllLines(telemetry.LogPath).Length == 3, "A terminal state changed or elapsed kept growing.");
            Check(Directory.GetFiles(telemetry.DiagnosticDirectory, "*.tmp").Length == 0, "Atomic snapshot left temporary files.");

            var forecastLog = Create(Path.Combine(root, "forecast-diagnostic"), delegate { return milliseconds; });
            forecastLog.SetForecast(false, "预计导出时间：暂无法估算\n链接读取失败。", "链接读取失败。", null, null, null);
            var forecastRecord = Read(forecastLog.ProgressPath);
            var forecastFields = (Dictionary<string, object>)forecastRecord["forecast"];
            Check(!(bool)forecastFields["available"] && (string)forecastFields["reason"] == "链接读取失败。", "Unavailable forecast cause must be persisted before export starts.");
            Check(forecastFields["candidateElements"] == null && forecastFields["minimumSeconds"] == null && forecastFields["maximumSeconds"] == null, "Unavailable forecast must not invent zero counts or time.");
            Check((string)forecastRecord["exporterVersion"] == typeof(ExportTelemetry).Assembly.GetName().Version.ToString(), "Diagnostics must identify the actual loaded exporter assembly version.");
            forecastLog.SetForecast(true, "初始预计总耗时：约 5 – 10 分钟", "首次粗估", 240674, 300, 600);
            forecastLog.Complete();
            forecastFields = (Dictionary<string, object>)Read(forecastLog.ProgressPath)["forecast"];
            Check((bool)forecastFields["available"] && Convert.ToInt64(forecastFields["candidateElements"]) == 240674 && Convert.ToDouble(forecastFields["maximumSeconds"]) == 600, "Completed diagnostic lost the original workload and range.");
            forecastLog.SetForecast(false, "later", "later", null, null, null);
            Check((bool)((Dictionary<string, object>)Read(forecastLog.ProgressPath)["forecast"])["available"], "Terminal forecast evidence must remain fixed.");

            var cancelled = Create(Path.Combine(root, "cancelled"), delegate { return milliseconds; });
            cancelled.Cancel(); cancelled.Dispose();
            Check((string)Read(cancelled.ProgressPath)["status"] == "cancelled" && File.ReadAllLines(cancelled.LogPath).Length == 2, "Cancel was not persisted exactly once.");
            var completed = Create(Path.Combine(root, "completed"), delegate { return milliseconds; });
            completed.SetPerformanceTimings(new Dictionary<string, object> { { "schemaVersion", 1 }, { "parameterCapture", new Dictionary<string, object> { { "calls", 57071L }, { "milliseconds", 123.5 } } } });
            Check(File.ReadAllLines(completed.LogPath).Length == 1, "Performance capture must not add an unthrottled log write.");
            completed.ReportSnapshot(new ExportProgressSnapshot("committing", 1, 2, 3, 4, 50, 60, 70)); completed.Complete();
            Check((string)Read(completed.ProgressPath)["status"] == "completed" && Convert.ToInt64(Read(completed.ProgressPath)["zipBytes"]) == 70, "Complete did not preserve final measurements.");
            var performance = (Dictionary<string, object>)Read(completed.ProgressPath)["performanceTimings"];
            Check(Convert.ToInt64(((Dictionary<string, object>)performance["parameterCapture"])["calls"]) == 57071L, "Terminal log must retain detached performance counters.");
            completed.SetPerformanceTimings(null);
            Check(Read(completed.ProgressPath)["performanceTimings"] != null, "Terminal timing evidence cannot be replaced after completion.");
            var partial = Create(Path.Combine(root, "partial-scv-failure"), delegate { return milliseconds; });
            partial.ReportSnapshot(new ExportProgressSnapshot("SCV capacity check", 240674, 255739, 49457, 100991979, 2476475607L, 3588600, 588721252));
            partial.Partial(new InvalidDataException("SCV conversion exceeds its memory budget."), "BV ZIP 已保存：chosen-model.zip；SCV 转换未完成。");
            var partialRecord = Read(partial.ProgressPath);
            Check((string)partialRecord["status"] == "partial" && partial.Latest.IsTerminal, "Committed ZIP with failed SCV must be a terminal partial result.");
            Check(Convert.ToInt64(partialRecord["zipBytes"]) == 588721252 && Convert.ToInt64(partialRecord["components"]) == 240674, "Partial result lost committed ZIP counters.");
            Check(((string)partialRecord["hint"]).Contains("BV ZIP 已保存") && ((string)partialRecord["exception"]).Contains("memory budget"), "Partial diagnostics must retain both usable output and failure cause.");
            int partialLines = File.ReadAllLines(partial.LogPath).Length; long partialElapsed = partial.ElapsedMilliseconds;
            milliseconds += 1000; partial.Complete(); partial.Cancel(); partial.Fail(new IOException("later")); partial.Dispose();
            Check(partial.Latest.Status == "partial" && partial.ElapsedMilliseconds == partialElapsed && File.ReadAllLines(partial.LogPath).Length == partialLines, "Later completion, cancellation or disposal changed a partial result into full success/failure.");
            var partialCancelled = Create(Path.Combine(root, "partial-scv-cancelled"), delegate { return milliseconds; });
            partialCancelled.Partial(null, "SCV 转换已取消。BV ZIP 已保存，可正常打开。"); partialCancelled.Dispose();
            Check((string)Read(partialCancelled.ProgressPath)["status"] == "partial" && Read(partialCancelled.ProgressPath)["exception"] == null, "Cancelling only SCV must preserve the successful ZIP without inventing an exception.");
            var abandoned = Create(Path.Combine(root, "abandoned"), delegate { return milliseconds; }); abandoned.Dispose();
            Check(abandoned.Latest.Status == "failed" && Read(abandoned.ProgressPath)["hint"] != null, "Unfinished disposal was reported as success.");

            string blocked = Path.Combine(root, "blocked"); File.WriteAllText(blocked, "directory collision");
            var unavailable = Create(blocked, delegate { return milliseconds; });
            Check(unavailable.DiagnosticError != null && unavailable.Latest.Status == "running", "An unavailable log directory broke export state.");
            unavailable.ReportSnapshot(new ExportProgressSnapshot("geometry", 88)); unavailable.Cancel("取消");
            Check(unavailable.Latest.Status == "cancelled" && unavailable.Latest.Progress.Components == 88 && unavailable.LogDescription.Contains("未能"), "I/O failure prevented cancellation or was hidden.");
            var noDirectory = Create(null, delegate { return milliseconds; }); noDirectory.Complete();
            Check(noDirectory.Latest.Status == "completed" && noDirectory.DiagnosticError != null, "Missing local data directory broke completion.");

            var recover = Create(Path.Combine(root, "recover"), delegate { return milliseconds; });
            string before = File.ReadAllText(recover.ProgressPath);
            using (var locked = new FileStream(recover.ProgressPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                milliseconds += 1000; recover.ReportSnapshot(new ExportProgressSnapshot("geometry", 2));
                Check(recover.DiagnosticError != null, "Atomic replacement of a locked snapshot should degrade gracefully.");
                Check(File.ReadAllText(recover.ProgressPath) == before, "Failed atomic replacement destroyed previous evidence.");
            }
            Check(Directory.GetFiles(recover.DiagnosticDirectory, "*.tmp").Length == 0, "Failed replacement left temporary data.");
            milliseconds += 1000; recover.ReportSnapshot(new ExportProgressSnapshot("geometry", 3));
            Check(recover.DiagnosticError == null && Convert.ToInt64(Read(recover.ProgressPath)["components"]) == 3, "Diagnostics did not recover from temporary I/O failure.");
            recover.Complete();

            var bounded = Create(Path.Combine(root, "bounded"), delegate { return milliseconds; });
            bounded.ReportSnapshot(new ExportProgressSnapshot(new String('s', 5000), elementName: new String('n', 100000), modelJsonBytes: -1));
            bounded.Fail(new InvalidOperationException(new String('e', 100000)), new String('h', 100000));
            recorded = Read(bounded.ProgressPath);
            Check(((string)recorded["exception"]).Length <= 32769 && ((string)recorded["hint"]).Length <= 4097, "Unbounded exception/hint record.");
            Check(bounded.Latest.Progress.ElementName.Length <= 2049 && bounded.Latest.Progress.Stage.Length <= 257 && recorded["modelJsonBytes"] == null, "Unbounded source or invalid byte value.");

            // A concurrent reader uses delete sharing, as Windows atomic replacement requires.
            long tick = 0; var atomic = Create(Path.Combine(root, "atomic"), delegate { return Interlocked.Read(ref tick); });
            int stop = 0, reads = 0; Exception readerFailure = null;
            var readerReady = new ManualResetEvent(false);
            var reader = new Thread(delegate()
            {
                try
                {
                    var parser = new JavaScriptSerializer();
                    while (Interlocked.CompareExchange(ref stop, 0, 0) == 0)
                    {
                        // Windows ReplaceFile can transiently make a name unavailable to a new handle;
                        // existing handles and every successful read must still contain a whole JSON document.
                        try
                        {
                            using (var stream = new FileStream(atomic.ProgressPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                            using (var text = new StreamReader(stream, Encoding.UTF8)) parser.DeserializeObject(text.ReadToEnd());
                        }
                        catch (IOException error)
                        {
                            int code = error.HResult & 0xffff;
                            if (code == 2 || code == 32) continue; // Transient name/sharing race with ReplaceFile.
                            throw;
                        }
                        Interlocked.Increment(ref reads); readerReady.Set();
                    }
                }
                catch (Exception error) { readerFailure = error; readerReady.Set(); }
            });
            reader.Start(); Check(readerReady.WaitOne(5000), "Concurrent reader did not start.");
            for (int i = 1; i <= 50; i++) { Interlocked.Add(ref tick, 1000); atomic.ReportSnapshot(new ExportProgressSnapshot("geometry", i)); }
            Interlocked.Exchange(ref stop, 1); Check(reader.Join(5000), "Concurrent reader did not stop."); readerReady.Dispose(); atomic.Complete();
            Check(readerFailure == null && reads > 0 && atomic.DiagnosticError == null, "Reader observed partial JSON or atomic updates failed: " + readerFailure);
            foreach (string path in Directory.GetFiles(root, "export.log.jsonl", SearchOption.AllDirectories))
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8)) json.DeserializeObject(line);
            Check(true, "All log records parsed as standalone JSON.");
            File.WriteAllText(Path.Combine(root, "report.json"), Json.Encode(new Dictionary<string, object> { { "result", "PASS" }, { "assertions", checks }, { "scope", "C# 5 telemetry state, throttle, atomic JSON, source identity, 64-bit counters and I/O degradation; no Revit or desktop" } }), new UTF8Encoding(false));
            Console.WriteLine("PASS: " + checks + " export telemetry assertions."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
