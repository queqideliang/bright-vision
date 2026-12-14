using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using BrightVision.Export;

internal static class BinaryGeometryWriterFixture
{
    private static int checks;
    private static string output;
    private static readonly List<object> results = new List<object>();
    private static readonly double NegativeZero = BitConverter.Int64BitsToDouble(Int64.MinValue);
    private static readonly double[] Positions = { NegativeZero, 0, 0, 1.23456789012345, 1e-12, 0, 0, 2, 0 };
    private static readonly int[] Indices = { 0, 1, 2 };
    private static readonly double[] Normals = { 0, 0, 1, 0, 0, 1, 0, 0, 1 };
    private static readonly double[] UV = { 0, 0, 1, 0, 0, 1 };
    private static readonly JavaScriptSerializer JsonReader = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };

    private static int Main(string[] args)
    {
        output = Path.GetFullPath(args[0]); Directory.CreateDirectory(output);
        try
        {
            Run("binary-and-legacy-preserve-geometry-ids-and-all-other-records", DualMode);
            Run("uncompressed-staging-preserves-json-binary-assets-and-compression-metadata", StoredStaging);
            Run("bounded-chunks-and-direct-flush-of-oversized-target-record", ChunkRollover);
            Run("non-finite-invalid-layout-and-out-of-range-indices-rejected", InvalidGeometry);
            Run("buffered-binary-counts-toward-exact-total-budget-and-preserves-old-file", PendingBudget);
            Run("binary-record-hard-limit-rejects-before-buffer-allocation", RecordLimit);
            Run("binary-statistics-include-payload-without-inflating-json-count", Statistics);
            File.WriteAllText(Path.Combine(output, "report.json"), Json.Encode(PackageWriter.Fields("result", "PASS", "checks", checks,
                "tests", results, "scope", "Production C# writer, independent binary parser, no Revit or desktop", "format", "bv-geometry-v1")), new UTF8Encoding(false));
            Console.WriteLine("PASS " + checks + " checks; " + results.Count + " binary writer cases."); return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(output, "report.json"), Json.Encode(PackageWriter.Fields("result", "FAIL", "checks", checks, "tests", results, "error", error.ToString())), new UTF8Encoding(false));
            Console.WriteLine(error); return 1;
        }
    }
    private static void Run(string name, Action test) { test(); results.Add(PackageWriter.Fields("name", name, "result", "PASS")); Console.WriteLine("PASS " + name); }
    private static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
    private static ExportCapacityPolicy Policy(long raw = 1024L * 1024 * 1024)
    { return new ExportCapacityPolicy(1024L * 1024 * 1024, raw, 0, delegate(string path) { return Int64.MaxValue; }); }
    private static InvalidDataException Reject(Action action)
    { try { action(); } catch (InvalidDataException error) { return error; } throw new Exception("Expected InvalidDataException."); }
    private static object Field(object value, string name) { return value.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(value); }
    private static Dictionary<string, byte[]> Entries(string path)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (var file = File.OpenRead(path)) using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
            foreach (var entry in zip.Entries) using (var stream = entry.Open()) using (var bytes = new MemoryStream())
            { stream.CopyTo(bytes); result.Add(entry.FullName, bytes.ToArray()); }
        return result;
    }
    private static Dictionary<string, object> ParseJson(byte[] bytes) { return JsonReader.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(bytes)); }
    private static string Add(PackageWriter writer, double[] positions)
    { return writer.AddGeometry(positions, Indices, Normals, UV); }
    private static void Component(PackageWriter writer, string geometry)
    {
        string node = writer.AddNode(geometry, "default", PackageWriter.Identity(), 1);
        writer.AddProperties("p", PackageWriter.Fields("参数", PackageWriter.Fields("真实精度", "1.23456789012345", "字符串", "某幼儿园")));
        writer.AddComponent(PackageWriter.Fields("Id", "source-uid-1", "name", "门", "type", "测试", "familyName", "族", "familySymbol", "类型",
            "Nodes", new object[] { node }, "Property", "p", "matrix", PackageWriter.Identity()), "一层", 0, "测试");
    }
    private static void Finish(PackageWriter writer) { writer.Complete(PackageWriter.Fields("schema", "Bright.Vision.Model/1", "scope", "synthetic-regression", "lengthUnit", "m")); }

    private sealed class Mesh
    {
        internal string Id;
        internal double[] Positions, Normals, UV;
        internal int[] Indices;
    }
    // Deliberately independent from the writer: consume and assert every header,
    // field, padding byte, range and byte count, then regenerate the hash preimage.
    private static List<Mesh> ReadBinary(byte[] bytes)
    {
        var meshes = new List<Mesh>();
        using (var stream = new MemoryStream(bytes, false)) using (var reader = new BinaryReader(stream, Encoding.UTF8))
        {
            Check(Encoding.ASCII.GetString(reader.ReadBytes(8)) == "BVGEOM01", "Magic");
            uint records = reader.ReadUInt32(); Check(records > 0 && reader.ReadUInt32() == 0, "Header count/reserved");
            for (uint record = 0; record < records; record++)
            {
                long start = stream.Position;
                uint recordBytes = reader.ReadUInt32(), idBytes = reader.ReadUInt32();
                uint p = reader.ReadUInt32(), i = reader.ReadUInt32(), n = reader.ReadUInt32(), uv = reader.ReadUInt32();
                Check(reader.ReadUInt32() == 0 && reader.ReadUInt32() == 0, "Record flags/reserved");
                Check(recordBytes >= 32 && (recordBytes & 7) == 0 && start + recordBytes <= stream.Length, "Record byte range");
                Check(idBytes > 0 && idBytes <= 4096 && p > 0 && p % 3 == 0 && i > 0 && i % 3 == 0 && n == p && uv == p / 3 * 2, "Record counts");
                var mesh = new Mesh { Id = new UTF8Encoding(false, true).GetString(reader.ReadBytes((int)idBytes)) };
                Pad(reader); mesh.Positions = ReadDoubles(reader, p);
                mesh.Indices = new int[i]; for (int index = 0; index < mesh.Indices.Length; index++)
                { uint value = reader.ReadUInt32(); Check(value < p / 3, "Vertex index"); mesh.Indices[index] = (int)value; }
                Pad(reader); mesh.Normals = ReadDoubles(reader, n); mesh.UV = ReadDoubles(reader, uv); Pad(reader);
                Check(stream.Position == start + recordBytes, "Exact record consumption");
                using (var hashBytes = new MemoryStream()) using (var writer = new BinaryWriter(hashBytes))
                {
                    writer.Write(mesh.Positions.Length); foreach (double x in mesh.Positions) writer.Write(x);
                    writer.Write(mesh.Indices.Length); foreach (int x in mesh.Indices) writer.Write(x);
                    foreach (double x in mesh.Normals) writer.Write(x); foreach (double x in mesh.UV) writer.Write(x); writer.Flush();
                    using (var hash = SHA256.Create()) Check(mesh.Id == "g-" + BitConverter.ToString(hash.ComputeHash(hashBytes.ToArray())).Replace("-", "").ToLowerInvariant(), "Existing geometry content hash");
                }
                meshes.Add(mesh);
            }
            Check(stream.Position == stream.Length && bytes.Length <= 64 * 1024 * 1024, "Exact chunk consumption/hard cap");
        }
        return meshes;
    }
    private static double[] ReadDoubles(BinaryReader reader, uint count)
    {
        var values = new double[count];
        for (int i = 0; i < values.Length; i++) { values[i] = reader.ReadDouble(); if (Double.IsNaN(values[i]) || Double.IsInfinity(values[i])) throw new Exception("Non-finite binary value"); }
        return values;
    }
    private static void Pad(BinaryReader reader) { while ((reader.BaseStream.Position & 7) != 0) Check(reader.ReadByte() == 0, "Zero alignment padding"); }
    private static void Bits(double[] actual, double[] expected)
    { Check(actual.Length == expected.Length, "Float64 length"); for (int i = 0; i < actual.Length; i++) Check(BitConverter.DoubleToInt64Bits(actual[i]) == BitConverter.DoubleToInt64Bits(expected[i]), "Float64 bit pattern " + i); }

    private static void StoredStaging()
    {
        string texture = Path.Combine(output, "synthetic-texture.png");
        File.WriteAllBytes(texture, new byte[128 * 1024]);
        Dictionary<string, byte[]> first = null;
        foreach (string mode in new[] { "fastest", "none", "optimal" })
        {
            string path = Path.Combine(output, "compression-" + mode + ".zip");
            using (var writer = new PackageWriter(path, mode == "fastest", Policy(), true, mode == "none"))
            {
                writer.AddFile("texture/fixture.png", texture);
                string firstId = Add(writer, Positions);
                var many = new double[30000];
                writer.AddGeometry(many, Indices, many, new double[20000]);
                Check(firstId == Add(writer, Positions), "Trailing scratch bytes changed the SHA-256 ID");
                Component(writer, firstId);
                for (int i = 0; i < 504; i++)
                    writer.AddProperties("test-" + i, PackageWriter.Fields("control", "测试\u0000\"\\\n\ud83d\ude80",
                        "matrix", new double[] { 1, -1, 0, NegativeZero, 1e-100, Double.Epsilon }));
                Finish(writer);
            }
            var entries = Entries(path);
            Check(entries.Keys.Count(k => k.StartsWith("properties/")) == 2, "Record rollover");
            var stats = (Dictionary<string,object>)ParseJson(entries["manifest.json"])["exportStatistics"];
            Check((string)stats["compression"] == mode, "Compression marker");
            using (var input = File.OpenRead(path))
            using (var zip = new ZipArchive(input, ZipArchiveMode.Read))
            {
                var entry = zip.GetEntry("texture/fixture.png");
                Check((entry.CompressedLength >= entry.Length) == (mode == "none"), "Asset compression differs from selected staging mode");
            }
            if (first == null) first = entries;
            else
            {
                Check(first.Count == entries.Count, "Unexpected compressed entry count");
                foreach (var item in first.Where(i => i.Key != "manifest.json"))
                    Check(entries[item.Key].SequenceEqual(item.Value), "Payload differs " + item.Key);
            }
        }
        var numbers = new double[] { 0, NegativeZero, -1, 1, Double.Epsilon, Double.MaxValue, -1.234567890123 };
        Check(Json.Encode(numbers) == "[" + String.Join(",", numbers.Select(x => x.ToString("R", System.Globalization.CultureInfo.InvariantCulture))) + "]",
            "Numeric JSON differs from original round-trip text");
        Check(Json.Encode("Aa汉字\n\\\"\ud83d\ude80") == "\"Aa汉字\\n\\\\\\\"\\ud83d\\ude80\"", "String escaping changed");
    }

    private static void DualMode()
    {
        string legacyPath = Path.Combine(output, "legacy.zip"), binaryPath = Path.Combine(output, "binary.zip");
        string legacyId, binaryId;
        using (var writer = new PackageWriter(legacyPath, true, Policy())) { legacyId = Add(writer, Positions); Component(writer, legacyId); Finish(writer); }
        using (var writer = new PackageWriter(binaryPath, true, Policy(), true))
        {
            binaryId = Add(writer, Positions); Check(binaryId == Add(writer, Positions), "Identical geometry reused");
            var positive = (double[])Positions.Clone(); positive[0] = 0; string positiveId = Add(writer, positive);
            Check(binaryId != positiveId && writer.GeometryCount == 2, "Negative zero remains distinct in legacy hash");
            Component(writer, binaryId); Finish(writer);
        }
        Check(legacyId == binaryId, "Legacy and binary IDs identical");
        var legacy = Entries(legacyPath); var binary = Entries(binaryPath);
        Check(!ParseJson(legacy["manifest.json"]).ContainsKey("geometryEncoding"), "Old constructor has legacy manifest");
        Check((string)ParseJson(binary["manifest.json"])["geometryEncoding"] == "bv-geometry-v1", "Binary encoding marker");
        foreach (var item in legacy.Where(item => !item.Key.StartsWith("geometries/") && item.Key != "manifest.json"))
            Check(binary.ContainsKey(item.Key) && item.Value.SequenceEqual(binary[item.Key]), "Unchanged nongeometry entry " + item.Key);
        Check(!binary.Keys.Any(name => name.StartsWith("geometries/") && name.EndsWith(".json")), "No duplicated JSON geometry payload");
        var meshes = ReadBinary(binary.Single(item => item.Key.StartsWith("geometries/")).Value);
        Check(meshes.Count == 2 && meshes[0].Id == legacyId, "Two unique geometries, no duplicate mesh");
        Bits(meshes[0].Positions, Positions); Bits(meshes[0].Normals, Normals); Bits(meshes[0].UV, UV);
        Check(meshes[0].Indices.SequenceEqual(Indices), "Indices exact");
        Check(BitConverter.DoubleToInt64Bits(meshes[1].Positions[0]) == 0, "Positive zero preserved");
    }
    private static void ChunkRollover()
    {
        string path = Path.Combine(output, "chunks.zip");
        using (var writer = new PackageWriter(path, true, Policy(), true))
        {
            for (int k = 0; k < 3; k++)
            {
                int vertices = k == 2 ? 300000 : 150000;
                var positions = new double[vertices * 3]; var normals = new double[vertices * 3]; var uv = new double[vertices * 2];
                var indices = new int[vertices]; positions[0] = k;
                for (int i = 0; i < vertices; i++) { positions[i * 3 + 1] = i * 0.0001; normals[i * 3 + 2] = 1; indices[i] = i; }
                string id = writer.AddGeometry(positions, indices, normals, uv);
                if (k == 0) Component(writer, id);
            }
            Check(writer.BinaryGeometryBytes > 16 * 1024 * 1024, "Large record flushed during AddGeometry");
            Finish(writer);
        }
        var entries = Entries(path).Where(item => item.Key.StartsWith("geometries/")).OrderBy(item => item.Key).ToArray();
        Check(entries.Length == 3, "Target-size rollover produces three chunks");
        for (int i = 0; i < entries.Length; i++)
        {
            var meshes = ReadBinary(entries[i].Value); Check(meshes.Count == 1, "Single mesh in chunk");
            Check(meshes[0].Positions.Length == (i == 2 ? 900000 : 450000), "Chunk retains every vertex");
            Check((i == 2) == (entries[i].Value.Length > 16 * 1024 * 1024), "Only indivisible large record exceeds target");
        }
    }
    private static void InvalidGeometry()
    {
        using (var writer = new PackageWriter(Path.Combine(output, "invalid.zip"), true, Policy(), true))
        {
            var positions = (double[])Positions.Clone(); positions[0] = Double.NaN; Reject(delegate { Add(writer, positions); });
            positions[0] = Double.PositiveInfinity; Reject(delegate { Add(writer, positions); });
            var normals = (double[])Normals.Clone(); normals[0] = Double.NegativeInfinity;
            Reject(delegate { writer.AddGeometry(Positions, Indices, normals, UV); });
            Reject(delegate { writer.AddGeometry(Positions, new[] { 0, 1, 3 }, Normals, UV); });
            Reject(delegate { writer.AddGeometry(Positions, new[] { 0, -1, 2 }, Normals, UV); });
            Reject(delegate { writer.AddGeometry(new double[0], new int[0], new double[0], new double[0]); });
            Reject(delegate { writer.AddGeometry(Positions, Indices, new double[0], UV); });
            Check(writer.GeometryCount == 0 && writer.BinaryGeometryBytes == 0, "Rejected data did not change accepted counters");
        }
        Check(!File.Exists(Path.Combine(output, "invalid.zip")), "Incomplete invalid target not published");
    }
    private static void PendingBudget()
    {
        string path = Path.Combine(output, "budget.zip"); File.WriteAllText(path, "ORIGINAL");
        using (var writer = new PackageWriter(path, true, Policy(1024), true))
        {
            Add(writer, Positions); long pending = (long)Field(writer, "bufferedBinaryGeometryBytes");
            Check(pending > 0 && writer.BinaryGeometryBytes == 0, "Buffered bytes separate from written bytes");
            writer.WriteText("metadata/exact.json", new String(' ', 1024 - (int)pending));
            Check(writer.WrittenJsonBytes + pending == 1024, "Exact aggregate uncompressed budget allowed");
            var error = Reject(delegate { writer.WriteText("metadata/over.json", " "); });
            Check(error.Message.Contains("未压缩数据"), "Buffered binary payload participates in budget");
            Reject(delegate { Finish(writer); });
        }
        Check(File.ReadAllText(path) == "ORIGINAL", "Existing target retained");
        Check(Directory.GetFiles(output, ".budget.zip.bright-*.tmp").Length == 0, "Partial temporary removed");
        string asset = Path.Combine(output, "tiny.png"); File.WriteAllBytes(asset, new byte[1024]);
        using (var writer = new PackageWriter(Path.Combine(output, "asset-budget.zip"), true, Policy(1024), true))
        { Add(writer, Positions); Reject(delegate { writer.AddFile("texture/tiny.png", asset); }); Check(writer.AssetBytes == 0, "Pending geometry plus asset budget rejection"); }
    }
    private static void RecordLimit()
    {
        using (var writer = new PackageWriter(Path.Combine(output, "record-limit.zip"), true, Policy(), true))
        {
            object sink = Field(writer, "binaryGeometries"); var method = sink.GetType().GetMethod("CheckSize", BindingFlags.NonPublic | BindingFlags.Instance);
            try { method.Invoke(sink, new object[] { 66, 4000002, 3, 4000002, 2666668 }); throw new Exception("Expected binary hard limit"); }
            catch (TargetInvocationException error) { Check(error.InnerException is InvalidDataException && error.InnerException.Message.Contains("64 MiB"), "Hard record limit"); }
            Check(Field(sink, "buffer") == null, "Oversized record rejected before allocating chunk");
        }
    }
    private static void Statistics()
    {
        string path = Path.Combine(output, "statistics.zip");
        long jsonBytes, binaryBytes;
        using (var writer = new PackageWriter(path, true, Policy(), true))
        { Component(writer, Add(writer, Positions)); Finish(writer); jsonBytes = writer.ModelJsonBytes; binaryBytes = writer.BinaryGeometryBytes; }
        var entries = Entries(path); var statistics = (Dictionary<string, object>)ParseJson(entries["manifest.json"])["exportStatistics"];
        Check(jsonBytes == entries.Where(item => item.Key.EndsWith(".json") && item.Key != "manifest.json").Sum(item => (long)item.Value.Length), "JSON bytes exclude binary and manifest");
        Check(binaryBytes == entries.Where(item => item.Key.EndsWith(".bin")).Sum(item => (long)item.Value.Length), "Binary byte count exact");
        Check(Convert.ToInt64(statistics["binaryGeometryBytes"]) == binaryBytes && Convert.ToInt64(statistics["exportDataBytes"]) == jsonBytes + binaryBytes, "Manifest total includes binary once");
        string summary = ExportStatistics.Summary(new SourceModelSize("available", 99999), false, 500, 100, 50, 1000);
        Check(summary.Contains("二进制几何") && summary.Contains("650 字节") && summary.Contains("56.52%"), "Completion comparison includes binary bytes");
    }
}
