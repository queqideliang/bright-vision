using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using BrightVision.Export;

internal static class LargeExportWriterFixture
{
    private const long UncompressedLimit = 32L * 1024 * 1024 * 1024;
    private const long ZipLimit = 2147483648L;
    private static readonly List<object> Results = new List<object>();
    private static string output;
    private static int failures;

    private static int Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Expected an isolated output directory.");
        output = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(output);
        Run("fastest-optimal-identical-uncompressed-content-and-progress", CompressionRoundTrip);
        Run("packaging-producer-stages-observe-written-bytes-and-atomic-commit", PackagingProgress);
        Run("throwing-progress-observer-cannot-break-package-transaction", ThrowingProgressObserver);
        Run("packaging-record-failure-stops-before-later-stages", PackagingFailureProgress);
        Run("atomic-commit-failure-never-reports-successful-commit", CommitFailureProgress);
        Run("node-count-exact-boundary-and-sticky-failure", NodeBoundary);
        Run("component-count-exact-boundary-and-sticky-failure", ComponentBoundary);
        Run("combined-record-budget-is-sticky", RecordBoundary);
        Run("uncompressed-byte-boundary-and-sticky-failure", UncompressedBoundary);
        Run("node-flush-failure-does-not-count-unaccepted-node", NodeFlushFailure);
        Run("component-flush-failure-does-not-count-unaccepted-component", ComponentFlushFailure);
        Run("zip-length-boundary-with-small-real-file", ZipBoundary);
        Run("asset-budget-failure-cannot-commit-partial-package", AssetBoundary);
        Run("hardware-auto-manual-custom-and-fallback-capacities", CapacitySelection);
        Run("greater-than-two-GiB-accepted-with-new-exact-limit", LargerZipBoundary);
        Run("custom-expanded-budget-is-independent", CustomExpandedBoundary);
        Run("disk-shortage-before-create-preserves-existing-target", DiskBeforeCreate);
        Run("dynamic-disk-shortage-is-sticky-and-cleans-temporary", DiskDuringExport);
        Run("secondary-dispose-error-preserves-first-failure-and-cleans-temporary", DisposeFailure);
        File.WriteAllText(Path.Combine(output, "report.json"), Json.Encode(PackageWriter.Fields(
            "result", failures == 0 ? "PASS" : "FAIL", "tests", Results, "revitLoaded", false,
            "realLargeFilesWritten", false, "boundaryMethod", "Reflection changes counters; a FileStream subclass reports ZIP length only during its budget check.")), new UTF8Encoding(false));
        Console.WriteLine((failures == 0 ? "PASS" : "FAIL") + ": " + Results.Count + " writer regression cases; " + failures + " failed.");
        return failures == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try { test(); Results.Add(PackageWriter.Fields("name", name, "result", "PASS")); Console.WriteLine("PASS " + name); }
        catch (Exception error) { failures++; Results.Add(PackageWriter.Fields("name", name, "result", "FAIL", "error", error.ToString())); Console.WriteLine("FAIL " + name + ": " + error.Message); }
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception(message); }

    private static ExportCapacityPolicy LegacyPolicy()
    { return new ExportCapacityPolicy(ZipLimit, UncompressedLimit, 0, delegate(string path) { return Int64.MaxValue; }, "injected-legacy-2GiB"); }

    private static void InvalidPolicy(Action action)
    { try { action(); } catch (ArgumentOutOfRangeException) { return; } throw new Exception("Invalid capacity configuration was accepted."); }

    private static void CapacitySelection()
    {
        long g=ExportCapacityPolicy.GiB; Func<string,long> disk=delegate(string path){return Int64.MaxValue;};
        var automatic=ExportCapacityPolicy.Create(null,null,32*g-128*1024*1024,disk);
        Check(automatic.MaximumZipBytes==16*g && automatic.MaximumUncompressedBytes==128*g && !automatic.HardwareFallback,"32 GiB hardware tier");
        foreach(long gib in new long[]{4,8,16,32,64,128,1024})
        {var policy=ExportCapacityPolicy.Create(gib*g,null,32*g,disk);Check(policy.MaximumZipBytes==gib*g && policy.MaximumUncompressedBytes==Math.Max(32*g,gib*g*8),"Manual/custom capacity");}
        var fallback=ExportCapacityPolicy.Create(null,null,0,disk);Check(fallback.MaximumZipBytes==4*g && fallback.HardwareFallback && fallback.Selection=="automatic-fallback","Hardware fallback is not explicit");
        InvalidPolicy(delegate{ExportCapacityPolicy.Create(0,null,32*g,disk);});
        InvalidPolicy(delegate{ExportCapacityPolicy.Create(1024*g+1,null,32*g,disk);});
        InvalidPolicy(delegate{ExportCapacityPolicy.Create(4*g,8*1024*g+1,32*g,disk);});
        var custom=ExportCapacityPolicy.Create(16*g,48*g,32*g,disk);Check(custom.MaximumUncompressedBytes==48*g,"Independent raw policy ignored");
    }

    private static void LargerZipBoundary()
    {
        long limit=4*ExportCapacityPolicy.GiB;
        Preserved("new-zip-boundary",delegate(PackageWriter writer)
        {
            Seed(writer);FileStream original=(FileStream)Field("file").GetValue(writer);
            using(var probe=new LengthProbeStream(Path.Combine(output,"new-length-probe.bin")))
            {
                Set(writer,"file",probe);
                try
                {
                    probe.ReportedLength=3*ExportCapacityPolicy.GiB;writer.WriteText("metadata/above-two.json","{}");Check(writer.CurrentZipBytes==probe.ReportedLength,">2 GiB was rejected");
                    probe.ReportedLength=limit;writer.WriteText("metadata/exact-new-limit.json","{}");Check(writer.CurrentZipBytes==limit,"Exact new ZIP limit rejected");
                    probe.ReportedLength=limit+1;Rejected(delegate{writer.WriteText("metadata/over-new-limit.json","{}");});Sticky(writer,"4 GiB");
                }
                finally{Set(writer,"file",original);}
            }
        },new ExportCapacityPolicy(limit,32*ExportCapacityPolicy.GiB,0,delegate(string path){return Int64.MaxValue;}));
    }

    private static void CustomExpandedBoundary()
    {
        Preserved("custom-expanded",delegate(PackageWriter writer)
        {
            Seed(writer);Set(writer,"jsonBytesWritten",1022L);writer.WriteText("metadata/exact-custom.json","{}");
            Check(writer.WrittenJsonBytes==1024,"Custom raw exact boundary");Rejected(delegate{writer.WriteText("metadata/over-custom.json","{}");});Sticky(writer,"1024 字节");
        },new ExportCapacityPolicy(4*ExportCapacityPolicy.GiB,1024,0,delegate(string path){return Int64.MaxValue;}));
    }

    private static void DiskBeforeCreate()
    {
        string path=Path.Combine(output,"disk-before.zip");File.WriteAllText(path,"UNCHANGED");
        Rejected(delegate{using(var writer=new PackageWriter(path,true,new ExportCapacityPolicy(4*ExportCapacityPolicy.GiB,32*ExportCapacityPolicy.GiB,1024,delegate(string folder){return 1023;}))) { }});
        Check(File.ReadAllText(path)=="UNCHANGED" && Directory.GetFiles(output,".disk-before.zip.bright-*.tmp").Length==0,"Constructor disk rejection touched output");
    }

    private static void DiskDuringExport()
    {
        long free=16*1024*1024;int probes=0;
        Preserved("disk-dynamic",delegate(PackageWriter writer)
        {
            Seed(writer);writer.WriteText("metadata/first.json","{}");free=1024;
            Rejected(delegate{writer.WriteText("metadata/later.json","{}");});Sticky(writer,"剩余空间不足");Check(probes>=3,"Disk space was not checked dynamically");
        },new ExportCapacityPolicy(4*ExportCapacityPolicy.GiB,32*ExportCapacityPolicy.GiB,1024,delegate(string path){probes++;return free;}));
    }

    private sealed class DisposeProbeStream : FileStream
    {
        internal DisposeProbeStream(string path):base(path,FileMode.Create,FileAccess.Write,FileShare.None) { }
        protected override void Dispose(bool disposing) { base.Dispose(disposing); if(disposing)throw new IOException("Injected secondary dispose failure"); }
    }
    private static void DisposeFailure()
    {
        Preserved("dispose-secondary",delegate(PackageWriter writer)
        {
            Seed(writer);Rejected(delegate{writer.Limit("primary test failure");});
            FileStream original=(FileStream)Field("file").GetValue(writer);original.Dispose();
            Set(writer,"file",new DisposeProbeStream(Path.Combine(output,"dispose-probe.bin")));
            writer.Dispose();Check(writer.FailureReason.Contains("primary test failure"),"Secondary dispose replaced primary failure");
        });
    }

    private static InvalidDataException Rejected(Action action)
    {
        try { action(); }
        catch (InvalidDataException error) { return error; }
        throw new Exception("Expected InvalidDataException.");
    }

    private static FieldInfo Field(string name)
    {
        FieldInfo field = typeof(PackageWriter).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        if (field == null) throw new Exception("Missing injection field: " + name);
        return field;
    }

    private static void Set(PackageWriter writer, string name, object value) { Field(name).SetValue(writer, value); }
    private static void Count(PackageWriter writer, string property, int value) { Set(writer, "<" + property + ">k__BackingField", value); }

    private static Dictionary<string, object> Component(string id, object[] nodes)
    {
        return PackageWriter.Fields("Id", id, "name", "回归构件", "type", "测试", "BuildInCategory", "-2000011",
            "familyName", "Writer fixture", "familySymbol", "Triangle", "matrix", PackageWriter.Identity(), "Nodes", nodes,
            "Property", "", "SymbolProperty", "", "FamilyProperty", "");
    }

    private static string Geometry(PackageWriter writer)
    {
        return writer.AddGeometry(new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, new int[] { 0, 1, 2 },
            new double[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 }, new double[] { 0, 0, 1, 0, 0, 1 });
    }

    private static string Seed(PackageWriter writer)
    {
        string geometry = Geometry(writer);
        string node = writer.AddNode(geometry, "default", PackageWriter.Identity(), 1);
        writer.AddComponent(Component("seed", new object[] { node }), "一层", 0, "测试");
        return geometry;
    }

    private sealed class ProgressSample
    {
        internal string Stage;
        internal long JsonBytes, ZipBytes;
        internal int ThreadId;
        internal bool Committed;
    }

    private static void Observe(PackageWriter writer, List<ProgressSample> samples, string stage)
    {
        samples.Add(new ProgressSample { Stage = stage, JsonBytes = writer.WrittenJsonBytes,
            ZipBytes = writer.CurrentZipBytes, ThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId,
            Committed = (bool)Field("completed").GetValue(writer) });
    }

    private static void CheckSuccessfulProgress(List<ProgressSample> samples, string path, int threadId)
    {
        string[] phases = { "packaging-records", "packaging-metadata", "packaging-archive", "packaging-flushing", "committing" };
        int phase = -1; long lastJson = 0, lastZip = 0; int committed = 0;
        foreach (ProgressSample sample in samples)
        {
            int next = Array.IndexOf(phases, sample.Stage);
            Check(next >= 0 && next >= phase && next <= phase + 1, "Skipped, reversed, or invented producer phase: " + sample.Stage);
            phase = next;
            Check(sample.ThreadId == threadId, "Progress callback left the producing thread.");
            Check(sample.JsonBytes >= lastJson && sample.ZipBytes >= lastZip, "Written bytes decreased across producer checkpoints.");
            lastJson = sample.JsonBytes; lastZip = sample.ZipBytes;
            if (sample.Committed) { committed++; Check(sample.Stage == "committing", "Commit was reported before its phase."); }
        }
        Check(phase == phases.Length - 1 && committed == 1 && samples[samples.Count - 1].Committed, "Successful transaction did not finish with exactly one committed checkpoint.");
        Check(samples[0].JsonBytes == 0 && samples[0].ZipBytes == 0, "Buffered input was already reported as written before flushing.");
        ProgressSample metadata = samples.Find(delegate(ProgressSample sample) { return sample.Stage == "packaging-metadata"; });
        ProgressSample archiveStart = samples.Find(delegate(ProgressSample sample) { return sample.Stage == "packaging-archive"; });
        ProgressSample flushStart = samples.Find(delegate(ProgressSample sample) { return sample.Stage == "packaging-flushing"; });
        Check(metadata.JsonBytes > 0 && archiveStart.JsonBytes > metadata.JsonBytes, "Records and metadata did not publish their completed byte counts.");
        Check(flushStart.ZipBytes > archiveStart.ZipBytes, "Central-directory bytes were not published before disk flush.");
        Check(lastZip == new FileInfo(path).Length && lastZip > 0, "Committed checkpoint lost the final ZIP length after closing its handle.");
        Dictionary<string, byte[]> entries = ReadZip(path); long jsonBytes = 0;
        foreach (byte[] bytes in entries.Values) jsonBytes += bytes.Length;
        Check(entries.ContainsKey("manifest.json") && lastJson == jsonBytes, "Observed committed data is not a complete readable package.");
    }

    private static void PackagingProgressRoundTrip(string name, bool throwObserver)
    {
        string path = Path.Combine(output, name + ".zip");
        List<ProgressSample> samples = new List<ProgressSample>();
        int producerThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
        using (PackageWriter writer = new PackageWriter(path, true, LegacyPolicy()))
        {
            writer.ProgressChanged = delegate(string stage)
            {
                Observe(writer, samples, stage);
                if (throwObserver) throw new InvalidOperationException("Injected optional observer failure");
            };
            Seed(writer); writer.AddProperties("property", PackageWriter.Fields("name", "测试"));
            Check(samples.Count == 0, "Buffered geometry emission unexpectedly invoked packaging observations.");
            writer.Complete(PackageWriter.Fields("schema", "Bright.Vision.Model/1"));
            Check(String.IsNullOrEmpty(writer.FailureReason), "Observer failure poisoned the transaction.");
        }
        CheckSuccessfulProgress(samples, path, producerThread);
        Check(Directory.GetFiles(output, "." + Path.GetFileName(path) + ".bright-*.tmp").Length == 0, "Successful observed export retained temporary output.");
    }

    private static void PackagingProgress() { PackagingProgressRoundTrip("progress", false); }
    private static void ThrowingProgressObserver() { PackagingProgressRoundTrip("progress-throwing", true); }

    private static void PackagingFailureProgress()
    {
        List<ProgressSample> samples = new List<ProgressSample>();
        Preserved("progress-record-failure", delegate(PackageWriter writer)
        {
            Seed(writer); Set(writer, "jsonBytesWritten", UncompressedLimit);
            writer.ProgressChanged = delegate(string stage) { Observe(writer, samples, stage); };
            Rejected(delegate { writer.Complete(PackageWriter.Fields()); });
            Check(samples.Count == 1 && samples[0].Stage == "packaging-records" && !samples[0].Committed,
                "Failed record flush announced a finished phase or a later stage.");
        });
        Check(samples.Count == 1, "Failure cleanup announced further packaging progress.");
    }

    private static void CommitFailureProgress()
    {
        List<ProgressSample> samples = new List<ProgressSample>();
        Preserved("progress-commit-failure", delegate(PackageWriter writer)
        {
            Seed(writer); writer.ProgressChanged = delegate(string stage) { Observe(writer, samples, stage); };
            // Windows denies replacing a destination opened without delete sharing.
            // This exercises the real atomic commit, without injecting a false writer state.
            using (FileStream locked = new FileStream(Path.Combine(output, "progress-commit-failure.zip"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                bool failed = false;
                try { writer.Complete(PackageWriter.Fields()); }
                catch (IOException) { failed = true; }
                Check(failed, "Locked destination did not reject atomic replacement.");
            }
            Check(samples.FindAll(delegate(ProgressSample sample) { return sample.Stage == "committing"; }).Count == 1,
                "Failed atomic replacement reported a completed commit checkpoint.");
            Check(!samples.Exists(delegate(ProgressSample sample) { return sample.Committed; }), "Failed export reported committed state.");
            Check(writer.CurrentZipBytes > 0, "Commit failure lost the final archive byte count.");
        });
    }

    private static void Sticky(PackageWriter writer, string reason)
    {
        Check(!String.IsNullOrEmpty(writer.FailureReason), "Budget failure was not remembered.");
        Check(writer.FailureReason.Contains(reason), "Unexpected failure reason: " + writer.FailureReason);
        string original = writer.FailureReason;
        InvalidDataException second = Rejected(delegate { writer.Complete(PackageWriter.Fields("schema", "Bright.Vision.Model/1")); });
        Check(second.Message == original, "Complete lost the original budget failure.");
    }

    private static void Preserved(string name, Action<PackageWriter> action, ExportCapacityPolicy policy = null)
    {
        string target = Path.Combine(output, name + ".zip");
        byte[] sentinel = Encoding.UTF8.GetBytes("EXISTING USER TARGET\n" + name);
        File.WriteAllBytes(target, sentinel);
        PackageWriter writer = new PackageWriter(target, true, policy ?? LegacyPolicy());
        try { action(writer); }
        finally
        {
            writer.Dispose();
            Check(Convert.ToBase64String(File.ReadAllBytes(target)) == Convert.ToBase64String(sentinel), "Failed export replaced an existing target.");
            Check(Directory.GetFiles(output, "." + Path.GetFileName(target) + ".bright-*.tmp").Length == 0, "Failed export left a temporary file.");
        }
    }

    private static void NodeBoundary()
    {
        Preserved("node-boundary", delegate(PackageWriter writer)
        {
            string geometry = Seed(writer);
            Count(writer, "NodeCount", 1999999);
            string last = writer.AddNode(geometry, "default", PackageWriter.Identity(), 1);
            Check(last == "n-002000000" && writer.NodeCount == 2000000, "The last allowed node was rejected or misnumbered.");
            long triangles = writer.TriangleCount;
            Rejected(delegate { writer.AddNode(geometry, "default", PackageWriter.Identity(), 9); });
            Check(writer.NodeCount == 2000000 && writer.TriangleCount == triangles, "A rejected node changed accepted counts.");
            Sticky(writer, "200 万");
        });
    }

    private static void ComponentBoundary()
    {
        Preserved("component-boundary", delegate(PackageWriter writer)
        {
            Seed(writer); Count(writer, "ComponentCount", 499999);
            writer.AddComponent(Component("last", new object[0]), "一层", 0, "测试");
            Check(writer.ComponentCount == 500000, "The last allowed component was not accepted.");
            Rejected(delegate { writer.AddComponent(Component("rejected", new object[0]), "一层", 0, "测试"); });
            Check(writer.ComponentCount == 500000, "Rejected component changed its count.");
            Sticky(writer, "50 万");
        });
    }

    private static void RecordBoundary()
    {
        Preserved("records-boundary", delegate(PackageWriter writer)
        {
            Seed(writer); Set(writer, "recordCount", 7999999L);
            writer.AddProperties("last", PackageWriter.Fields("v", 1));
            Check((long)Field("recordCount").GetValue(writer) == 8000000L, "Last record was not counted.");
            int nodes = writer.NodeCount;
            Rejected(delegate { writer.AddNode("test", "default", PackageWriter.Identity(), 1); });
            Check(writer.NodeCount == nodes, "Combined record failure changed node count.");
            Sticky(writer, "800 万");
        });
    }

    private static void UncompressedBoundary()
    {
        Preserved("bytes-boundary", delegate(PackageWriter writer)
        {
            Seed(writer);
            string value = "{\"value\":\"中文\"}";
            int bytes = Encoding.UTF8.GetByteCount(value);
            Set(writer, "jsonBytesWritten", UncompressedLimit - bytes);
            writer.WriteText("metadata/exact-limit.json", value);
            Check(writer.WrittenJsonBytes == UncompressedLimit, "UTF-8 exact byte boundary was not allowed.");
            Rejected(delegate { writer.WriteText("metadata/over-limit.json", "{}"); });
            Check(writer.WrittenJsonBytes == UncompressedLimit, "Rejected bytes changed progress.");
            Sticky(writer, "32 GiB");
        });
    }

    private static void NodeFlushFailure()
    {
        Preserved("node-flush", delegate(PackageWriter writer)
        {
            string geometry = Seed(writer);
            for (int i = 1; i < 500; i++) writer.AddNode(geometry, "default", PackageWriter.Identity(), 1);
            int accepted = writer.NodeCount;
            Set(writer, "jsonBytesWritten", UncompressedLimit);
            Rejected(delegate { writer.AddNode(geometry, "default", PackageWriter.Identity(), 1); });
            Sticky(writer, "32 GiB");
            Check(writer.NodeCount == accepted, "Node that could not enter the next chunk was counted: " + writer.NodeCount + " instead of " + accepted);
        });
    }

    private static void ComponentFlushFailure()
    {
        Preserved("component-flush", delegate(PackageWriter writer)
        {
            Seed(writer);
            for (int i = 1; i < 500; i++) writer.AddComponent(Component("c" + i, new object[0]), "一层", 0, "测试");
            int accepted = writer.ComponentCount;
            Set(writer, "jsonBytesWritten", UncompressedLimit);
            Rejected(delegate { writer.AddComponent(Component("rejected", new object[0]), "一层", 0, "测试"); });
            Sticky(writer, "32 GiB");
            Check(writer.ComponentCount == accepted, "Component that could not enter the next chunk was counted.");
        });
    }

    // Only this test object lies about Length. The production ZipArchive keeps
    // writing to its original small FileStream, restored before disposal.
    private sealed class LengthProbeStream : FileStream
    {
        internal long ReportedLength;
        internal LengthProbeStream(string path) : base(path, FileMode.Create, FileAccess.Write, FileShare.None) { }
        public override long Length { get { return ReportedLength; } }
    }

    private static void ZipBoundary()
    {
        Preserved("zip-boundary", delegate(PackageWriter writer)
        {
            Seed(writer);
            FileStream original = (FileStream)Field("file").GetValue(writer);
            using (LengthProbeStream probe = new LengthProbeStream(Path.Combine(output, "length-probe.bin")))
            {
                Set(writer, "file", probe);
                try
                {
                    probe.ReportedLength = ZipLimit;
                    writer.WriteText("metadata/exact-zip-limit.json", "{}");
                    Check(writer.CurrentZipBytes == ZipLimit, "Exact ZIP boundary was not allowed.");
                    probe.ReportedLength = ZipLimit + 1;
                    Rejected(delegate { writer.WriteText("metadata/over-zip-limit.json", "{}"); });
                    Sticky(writer, "2 GiB");
                }
                finally { Set(writer, "file", original); }
            }
            Check(new FileInfo(Path.Combine(output, "length-probe.bin")).Length == 0, "Length probe wrote a real large file.");
            Check(writer.CurrentZipBytes < 1048576, "Real fixture ZIP unexpectedly exceeded 1 MiB.");
        });
    }

    private static void AssetBoundary()
    {
        string asset = Path.Combine(output, "one-byte.png"); File.WriteAllBytes(asset, new byte[] { 1 });
        Preserved("asset-boundary", delegate(PackageWriter writer)
        {
            Seed(writer); Set(writer, "<AssetBytes>k__BackingField", UncompressedLimit);
            Rejected(delegate { writer.AddFile("texture/one-byte.png", asset); });
            Check(writer.AssetCount == 0 && writer.AssetBytes == UncompressedLimit, "Rejected asset changed accepted totals.");
            Check(!String.IsNullOrEmpty(writer.FailureReason), "Asset size failure was not remembered; Complete could publish a partial package.");
            string failure = writer.FailureReason;
            Check(Rejected(delegate { writer.Complete(PackageWriter.Fields()); }).Message == failure, "Asset failure did not block completion.");
        });
    }

    private static Dictionary<string, byte[]> ReadZip(string path)
    {
        Dictionary<string, byte[]> contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (FileStream file = File.OpenRead(path))
        using (ZipArchive zip = new ZipArchive(file, ZipArchiveMode.Read))
        foreach (ZipArchiveEntry entry in zip.Entries)
        using (Stream source = entry.Open())
        using (MemoryStream bytes = new MemoryStream()) { source.CopyTo(bytes); contents.Add(entry.FullName, bytes.ToArray()); }
        return contents;
    }

    private static object Canonical(object value)
    {
        IDictionary<string, object> fields = value as IDictionary<string, object>;
        if (fields != null)
        {
            SortedDictionary<string, object> sorted = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object> pair in fields) sorted.Add(pair.Key, Canonical(pair.Value));
            return sorted;
        }
        if (!(value is string) && value is IEnumerable)
        { List<object> list = new List<object>(); foreach (object item in (IEnumerable)value) list.Add(Canonical(item)); return list; }
        return value;
    }

    private static string NormalManifest(byte[] bytes, string compression)
    {
        Dictionary<string, object> manifest = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(bytes));
        Dictionary<string, object> stats = (Dictionary<string, object>)manifest["exportStatistics"];
        Check((string)stats["compression"] == compression, "Manifest selected the wrong compression mode.");
        foreach (string name in new string[] { "recordSerializationMilliseconds", "zipWriteMilliseconds", "geometryValidationAndHashMilliseconds" })
        { Check(Convert.ToDouble(stats[name]) >= 0, "Negative diagnostic time."); stats.Remove(name); }
        stats.Remove("compression");
        return Json.Encode(Canonical(manifest));
    }

    private static void WriteRoundTrip(string path, bool fast)
    {
        PackageWriter writer = new PackageWriter(path, fast, LegacyPolicy());
        try
        {
            Check(writer.WrittenJsonBytes == 0 && writer.CurrentZipBytes == 0, "A buffered constructor should not report written JSON.");
            string geometry = Geometry(writer); List<object> nodeIds = new List<object>();
            for (int i = 0; i < 601; i++)
            {
                double[] matrix = PackageWriter.Identity(); matrix[12] = i * 0.125;
                nodeIds.Add(writer.AddNode(geometry, "default", matrix, 1));
                writer.AddProperties("p" + i, PackageWriter.Fields("参数", PackageWriter.Fields("说明", "中文与转义\n\"文本", "序号", i)));
            }
            Check(writer.WrittenJsonBytes > 0 && writer.CurrentZipBytes > 0, "Progress remained zero after actual chunk flushes.");
            writer.AddComponent(Component("one", nodeIds.ToArray()), "一层", 0, "测试");
            writer.AddJsonFile("metadata/fixture.json", PackageWriter.Fields("fixture", true, "empty", null));
            writer.Complete(PackageWriter.Fields("schema", "Bright.Vision.Model/1", "fixture", "large-writer-regression"));
            Check(writer.CurrentZipBytes == new FileInfo(path).Length, "Completed progress differs from actual disk bytes.");
            Dictionary<string, byte[]> contents = ReadZip(path); long jsonBytes = 0;
            foreach (KeyValuePair<string, byte[]> pair in contents) jsonBytes += pair.Value.Length;
            Check(writer.WrittenJsonBytes == jsonBytes, "WrittenJsonBytes differs from decompressed bytes.");
            Check(writer.ModelJsonBytes == jsonBytes - contents["manifest.json"].Length, "ModelJsonBytes should exclude only manifest.");
            long final = writer.CurrentZipBytes; writer.Dispose();
            Check(writer.CurrentZipBytes == final, "Progress became unreadable after disposal.");
            Check(Directory.GetFiles(output, "." + Path.GetFileName(path) + ".bright-*.tmp").Length == 0, "Successful export retained its temporary file.");
        }
        finally { writer.Dispose(); }
    }

    private static void CompressionRoundTrip()
    {
        string fast = Path.Combine(output, "fastest.zip"), optimal = Path.Combine(output, "optimal.zip");
        WriteRoundTrip(fast, true); WriteRoundTrip(optimal, false);
        Dictionary<string, byte[]> a = ReadZip(fast), b = ReadZip(optimal);
        Check(a.Count == b.Count, "Compression mode changed the number of entries.");
        foreach (KeyValuePair<string, byte[]> entry in a)
        {
            Check(b.ContainsKey(entry.Key), "Compression mode changed entry names.");
            if (entry.Key == "manifest.json") Check(NormalManifest(entry.Value, "fastest") == NormalManifest(b[entry.Key], "optimal"), "Compression changed model metadata beyond documented diagnostic fields.");
            else Check(Convert.ToBase64String(entry.Value) == Convert.ToBase64String(b[entry.Key]), "Compression changed decompressed content: " + entry.Key);
        }
    }
}
