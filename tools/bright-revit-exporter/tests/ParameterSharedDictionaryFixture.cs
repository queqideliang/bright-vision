using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using System.Web.Script.Serialization;
using Autodesk.Revit.DB;
using BrightVision.Export;
using BrightVision.Revit;

internal static class ParameterSharedDictionaryFixture
{
    private static int assertions, failures;
    private static string output;
    private static readonly List<object> results = new List<object>();
    private static readonly JavaScriptSerializer parser = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
    private static Dictionary<string, object> D(params object[] pairs) { return PackageWriter.Fields(pairs); }
    private static void Check(bool condition, string message) { assertions++; if (!condition) throw new Exception(message); }
    private static void Reject<T>(Action action, string message) where T : Exception
    { try { action(); } catch (T) { assertions++; return; } throw new Exception("Expected " + typeof(T).Name + ": " + message); }
    private static Parameter P(string name, long id, StorageType type, object value, string display = null)
    { return new Parameter(name, id, type, value, display); }
    private static int[] Capture(ParameterSharedDictionary dictionary, Element element)
    {
        RevitParameterReader.ParameterRecord[] records = RevitParameterReader.CaptureRecords(element);
        int[] rows = new int[records.Length * 4];
        for (int i = 0; i < records.Length; i++)
        {
            var record = records[i];
            dictionary.Add(rows, i * 4, record.Name, record.SourceName, record.Group, record.Unit,
                record.ParameterId, (int)record.StorageType, record.Value, record.Raw);
        }
        return rows;
    }
    private static void Add(ParameterSharedDictionary dictionary, int[] rows, int offset, string name, object value, double? raw)
    { dictionary.Add(rows, offset, name, name, "group", "unit", 7, value is int ? 1 : raw.HasValue ? 2 : 3, value, raw); }
    private static Dictionary<string, object> Source(string uniqueId, string elementId, string document, string link)
    { return D("UniqueId", uniqueId, "ElementId", elementId, "DocumentScope", document, "LinkInstanceScope", link); }
    private static ExportCapacityPolicy Policy()
    { return new ExportCapacityPolicy(4L * 1024 * 1024 * 1024, 32L * 1024 * 1024 * 1024, 0, delegate(string path) { return Int64.MaxValue; }); }
    private static string SeedGeometry(PackageWriter writer)
    {
        // 固定的单三角形仅用于生成可由真实查看器打开的测试包，不涉及几何优化。
        return writer.AddGeometry(new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, new int[] { 0, 1, 2 },
            new double[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 }, new double[] { 0, 0, 1, 0, 0, 1 });
    }
    private static void Component(PackageWriter writer, string geometry, string id, string property)
    {
        string node = writer.AddNode(geometry, "default", PackageWriter.Identity(), 1);
        writer.AddComponent(D("Id", id, "name", "共享参数测试 " + id, "type", "测试构件", "BuildInCategory", "-2000011",
            "familyName", "Parameter fixture", "familySymbol", "Triangle", "matrix", PackageWriter.Identity(),
            "Nodes", new object[] { node }, "Property", property, "SymbolProperty", "", "FamilyProperty", ""), "一层", 0.0, "测试构件");
    }
    private static Dictionary<string, object> Manifest(bool indexed)
    {
        var value = D("schema", "Bright.Vision.Model/1", "sourceDocument", "Synthetic parameter fixture", "scope", "synthetic-test-data");
        if (indexed) value.Add("parameterEncoding", ParameterSharedDictionary.Encoding);
        return value;
    }
    private sealed class Archive
    {
        internal readonly Dictionary<string, object> Properties = new Dictionary<string, object>();
        internal readonly Dictionary<string, SortedDictionary<int, object>> Tables = new Dictionary<string, SortedDictionary<int, object>>();
        internal readonly Dictionary<string, string> Texts = new Dictionary<string, string>();
        internal long TableBytes, PropertyBytes;
        internal int TableChunks(string table)
        { int count = 0; foreach (string name in Texts.Keys) if (name.StartsWith("parameterDictionary/" + table, StringComparison.Ordinal)) count++; return count; }
        internal object At(string table, object index) { return Tables[table][Convert.ToInt32(index, CultureInfo.InvariantCulture)]; }
        internal Dictionary<string, object> Decode(object record)
        {
            var value = (Dictionary<string, object>)record;
            object[] rows = (object[])value["rows"];
            var display = new Dictionary<string, object>(); var raw = new Dictionary<string, object>();
            for (int i = 0; i < rows.Length; i += 4)
            {
                object[] definition = (object[])At("definitions", rows[i]);
                string name = (string)At("names", definition[0]);
                int kind = Convert.ToInt32(rows[i + 1], CultureInfo.InvariantCulture);
                object actual = kind == 0 ? null : At(kind == 1 ? "strings" : "numbers", rows[i + 2]);
                if (kind == 2) actual = Convert.ToInt32(actual, CultureInfo.InvariantCulture);
                display.Add(name, actual);
                if (Convert.ToInt32(rows[i + 3], CultureInfo.InvariantCulture) != -1)
                    raw.Add(name, Convert.ToDouble(At("numbers", rows[i + 3]), CultureInfo.InvariantCulture));
            }
            var decoded = D("参数", display, "数值原始值（Revit 内部单位）", raw);
            object source;
            if (value.TryGetValue("source", out source))
            {
                object[] indices = (object[])source;
                decoded.Add("来源标识", Source((string)At("strings", indices[0]), (string)At("strings", indices[1]),
                    (string)At("strings", indices[2]), (string)At("strings", indices[3])));
            }
            return decoded;
        }
    }
    private static Archive Read(string path)
    {
        var result = new Archive();
        using (var file = File.OpenRead(path)) using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                if (!entry.FullName.EndsWith(".json", StringComparison.Ordinal)) continue;
                string text; using (var reader = new StreamReader(entry.Open(), Encoding.UTF8)) text = reader.ReadToEnd();
                result.Texts.Add(entry.FullName, text);
                if (entry.FullName.StartsWith("properties/", StringComparison.Ordinal))
                {
                    result.PropertyBytes += entry.Length;
                    foreach (var pair in (Dictionary<string, object>)parser.DeserializeObject(text)) result.Properties.Add(pair.Key, pair.Value);
                }
                else if (entry.FullName.StartsWith("parameterDictionary/", StringComparison.Ordinal))
                {
                    result.TableBytes += entry.Length;
                    string stem = Path.GetFileNameWithoutExtension(entry.FullName), table = stem.Substring(0, stem.Length - 5);
                    SortedDictionary<int, object> values;
                    if (!result.Tables.TryGetValue(table, out values)) { values = new SortedDictionary<int, object>(); result.Tables.Add(table, values); }
                    foreach (var pair in (Dictionary<string, object>)parser.DeserializeObject(text)) values.Add(Int32.Parse(pair.Key, CultureInfo.InvariantCulture), pair.Value);
                }
            }
        foreach (var table in result.Tables)
        { int index = 0; foreach (int actual in table.Value.Keys) Check(actual == index++, "Dictionary table is not contiguous: " + table.Key); }
        return result;
    }
    private static Element SmallElement()
    {
        var parameters = new List<Parameter> {
            P("重复", 1, StorageType.Double, 1.2345678901234567, "1.235 m"), P("重复", 2, StorageType.String, "重复字符串"),
            P("重复 [2]", 3, StorageType.String, "literal suffix"), P("空字符串", 4, StorageType.String, ""),
            P("空值", 5, StorageType.String, null), P("整数最大", 6, StorageType.Integer, Int32.MaxValue),
            P("整数最小", 7, StorageType.Integer, Int32.MinValue), P("转义", 8, StorageType.String, "中文\n\"\\😀"),
            P("同显示", 9, StorageType.Double, 2.001, "2"), P("同显示", 9, StorageType.Double, 2.002, "2"),
            P("无类型", 10, StorageType.None, null), P("元素引用", 11, StorageType.ElementId, 123L) };
#if REVIT_2024_OR_GREATER
        parameters.Add(P("64位参数", 9007199254740993L, StorageType.ElementId, 9007199254740995L));
#endif
        return new Element(parameters);
    }
    private static void RoundTrip()
    {
        Element element = SmallElement(); var dictionary = new ParameterSharedDictionary();
        int[] first = Capture(dictionary, element);
        int definitions = dictionary.DefinitionCount, strings = dictionary.StringCount, numbers = dictionary.NumberCount;
        int[] second = Capture(dictionary, element);
        Check(Json.Encode(first) == Json.Encode(second), "Repeated parameters changed indices.");
        Check(dictionary.DefinitionCount == definitions && dictionary.StringCount == strings && dictionary.NumberCount == numbers, "Repeated parameter data failed to deduplicate.");
        string indexed = Path.Combine(output, "indexed-fixture.zip"), legacy = Path.Combine(output, "legacy-fixture.zip");
        var expected = new Dictionary<string, Dictionary<string, object>>();
        using (var a = new PackageWriter(indexed, true, Policy())) using (var b = new PackageWriter(legacy, true, Policy()))
        {
            string ga = SeedGeometry(a), gb = SeedGeometry(b);
            Check(ga == gb, "Fixture geometry hash changed.");
            for (int i = 0; i < 3; i++)
            {
                string id = "p-" + i, uid = "unique-" + i, eid = (i + 1).ToString(CultureInfo.InvariantCulture), link = i == 2 ? "link-1" : "root";
                var old = RevitParameterReader.Capture(element);
                if (i != 1) old.Add("来源标识", Source(uid, eid, "document", link));
                expected.Add(id, old); b.AddProperties(id, old);
                a.AddProperties(id, i == 1 ? dictionary.Record(second) : dictionary.Record(first, uid, eid, "document", link));
                Component(a, ga, eid, id); Component(b, gb, eid, id);
            }
            dictionary.Write(a); a.Complete(Manifest(true)); b.Complete(Manifest(false));
        }
        Archive actual = Read(indexed), baseline = Read(legacy);
        foreach (var pair in expected)
        {
            Check(Json.Encode(actual.Decode(actual.Properties[pair.Key])) == Json.Encode(pair.Value), "Indexed property differs from Capture: " + pair.Key);
            Check(Json.Encode(baseline.Properties[pair.Key]) == Json.Encode(pair.Value), "Legacy fixture differs from Capture.");
        }
        foreach (var pair in actual.Texts)
            if (pair.Key.StartsWith("geometries/", StringComparison.Ordinal) || pair.Key.StartsWith("nodes/", StringComparison.Ordinal) || pair.Key.StartsWith("materials/", StringComparison.Ordinal))
                Check(baseline.Texts[pair.Key] == pair.Value, "Non-parameter payload changed: " + pair.Key);
#if REVIT_2024_OR_GREATER
        bool found = false;
        foreach (object value in actual.Tables["definitions"].Values)
        { object[] definition = (object[])value; if ((string)actual.At("strings", definition[5]) == "9007199254740993") found = true; }
        Check(found, "Int64 parameter ID lost precision in shared strings.");
#endif
        Check(dictionary.RenamedParameterCount > 0, "Collision statistics omitted renamed parameters.");
        var expectedJson = new Dictionary<string, object>();
        foreach (var pair in expected) expectedJson.Add(pair.Key, pair.Value);
        File.WriteAllText(Path.Combine(output, "fixture-expected.json"), Json.Encode(expectedJson), new UTF8Encoding(false));
    }
    private static void Permutations()
    {
        Parameter[] parameters = { P("A", 1, StorageType.Integer, 1), P("A", 2, StorageType.Double, 2.5, "2.5"),
            P("A [2]", 3, StorageType.String, "literal"), P("A", 1, StorageType.Integer, 2) };
        var dictionary = new ParameterSharedDictionary(); string baseline = null; int count = 0;
        Permute(parameters, 0, delegate(Parameter[] order)
        {
            string encoded = Json.Encode(dictionary.Record(Capture(dictionary, new Element(order))));
            if (baseline == null) baseline = encoded;
            Check(encoded == baseline, "Parameter permutation changed final integer indices."); count++;
        });
        Check(count == 24 && dictionary.DefinitionCount == 4, "Permutation fixture did not preserve four shared definitions.");
    }
    private static void Permute(Parameter[] items, int at, Action<Parameter[]> action)
    {
        if (at == items.Length) { action(items); return; }
        for (int i = at; i < items.Length; i++)
        { Parameter save = items[at]; items[at] = items[i]; items[i] = save; Permute(items, at + 1, action); save = items[at]; items[at] = items[i]; items[i] = save; }
    }
    private static void InvalidData()
    {
        Reject<ArgumentOutOfRangeException>(delegate { new ParameterSharedDictionary(0); }, "zero memory budget");
        var dictionary = new ParameterSharedDictionary(); int[] row = new int[4]; Add(dictionary, row, 0, "A", "", null);
        Reject<ArgumentNullException>(delegate { Add(dictionary, null, 0, "A", "", null); }, "null rows");
        Reject<ArgumentOutOfRangeException>(delegate { Add(dictionary, row, 1, "A", "", null); }, "unaligned offset");
        Reject<ArgumentOutOfRangeException>(delegate { Add(dictionary, row, 4, "A", "", null); }, "past final row");
        Reject<InvalidDataException>(delegate { dictionary.Add(row, 0, "A", "A", "", "", 1, 5, null, null); }, "unknown storage type");
        Reject<InvalidDataException>(delegate { Add(dictionary, row, 0, "A", 1.5, null); }, "unsupported display type");
        foreach (double bad in new[] { Double.NaN, Double.NegativeInfinity, Double.PositiveInfinity })
            Reject<InvalidDataException>(delegate { Add(dictionary, row, 0, "A", "x", bad); }, "nonfinite raw");
        Reject<InvalidDataException>(delegate { dictionary.Record(new int[3]); }, "partial row");
        Reject<InvalidDataException>(delegate { dictionary.Record(new int[8004]); }, "more than 2000 parameters");
        foreach (int[] bad in new[] { new[] { -1, 0, -1, -1 }, new[] { 999, 0, -1, -1 }, new[] { 0, 3, 0, -1 },
            new[] { 0, 0, 0, -1 }, new[] { 0, 1, 999, -1 }, new[] { 0, 2, 999, -1 }, new[] { 0, 0, -1, -2 }, new[] { 0, 0, -1, 0 } })
            Reject<InvalidDataException>(delegate { Json.Encode(dictionary.Record(bad)); }, "invalid row index/kind");
        int[] duplicate = new int[8]; Add(dictionary, duplicate, 0, "A", 1, null); Add(dictionary, duplicate, 4, "A", 2, null);
        Reject<InvalidDataException>(delegate { Json.Encode(dictionary.Record(duplicate)); }, "duplicate assigned name");
        Reject<ArgumentNullException>(delegate { dictionary.Record(row, null, "1", "doc", "root"); }, "null source identity");
        Check(Json.Encode(dictionary.Record(new int[0])) == "{\"rows\":[]}", "Empty parameter snapshot changed.");
        var limited = new ParameterSharedDictionary(1); int[] untouched = { -9, -9, -9, -9 };
        Reject<InvalidDataException>(delegate { Add(limited, untouched, 0, "A", "value", null); }, "retained memory budget");
        Check(untouched[0] == -9 && limited.ParameterCount == 0 && limited.RetainedBytes == 0, "Budget rejection emitted a partial row.");
        string path = Path.Combine(output, "budget-preserves-existing.zip"); File.WriteAllText(path, "ORIGINAL");
        Reject<InvalidDataException>(delegate
        {
            using (var writer = new PackageWriter(path, true, Policy()))
            { SeedGeometry(writer); var small = new ParameterSharedDictionary(1); Add(small, new int[4], 0, "A", "value", null); }
        }, "budget rollback");
        Check(File.ReadAllText(path) == "ORIGINAL" && Directory.GetFiles(output, ".budget-preserves-existing.zip.bright-*.tmp").Length == 0, "Failed parameter capture replaced target or leaked temp.");
    }
    private static void ChunksAndSealing()
    {
        string path = Path.Combine(output, "indexed-chunks.zip"); var dictionary = new ParameterSharedDictionary();
        var expected = new Dictionary<string, Dictionary<string, object>>();
        using (var writer = new PackageWriter(path, true, Policy()))
        {
            string geometry = SeedGeometry(writer);
            for (int i = 0; i < 501; i++)
            {
                Parameter parameter = P("分块参数-" + i, i, StorageType.Double, i + 0.125, "显示-" + i);
                parameter.Definition.Group = "group-" + i; parameter.Unit = "unit-" + i;
                Element element = new Element(new[] { parameter }); string id = "p-" + i;
                expected.Add(id, RevitParameterReader.Capture(element));
                writer.AddProperties(id, dictionary.Record(Capture(dictionary, element)));
                Component(writer, geometry, i.ToString(CultureInfo.InvariantCulture), id);
            }
            dictionary.Write(writer);
            Reject<InvalidOperationException>(delegate { dictionary.Write(writer); }, "duplicate dictionary write");
            Reject<InvalidOperationException>(delegate { Add(dictionary, new int[4], 0, "new", "value", null); }, "mutate sealed dictionary");
            writer.Complete(Manifest(true));
        }
        Archive archive = Read(path);
        Check(archive.Properties.Count == 501 && archive.Texts.ContainsKey("properties/p00002.json"), "Property records were not chunked at 500.");
        foreach (string table in new[] { "names", "groups", "units", "strings", "numbers", "definitions" })
            Check(archive.TableChunks(table) >= 2, "Shared table was not chunked: " + table);
        foreach (var pair in expected) Check(Json.Encode(archive.Decode(archive.Properties[pair.Key])) == Json.Encode(pair.Value), "Chunk roundtrip mismatch: " + pair.Key);
    }
    private static void ExactNumbers()
    {
        var dictionary = new ParameterSharedDictionary(); int[] rows = new int[20]; double negativeZero = BitConverter.Int64BitsToDouble(Int64.MinValue);
        Add(dictionary, rows, 0, "negative-zero", "-0", negativeZero); Add(dictionary, rows, 4, "positive-zero", "0", 0.0);
        Add(dictionary, rows, 8, "precision", "precise", 1.2345678901234567); Add(dictionary, rows, 12, "int-min", Int32.MinValue, null);
        Check(rows[3] != rows[7] && dictionary.NumberCount == 4, "IEEE distinct values were incorrectly deduplicated.");
        double legacyRoundtripFailure = BitConverter.Int64BitsToDouble(0x40412d453daa5e3aL);
        Add(dictionary, rows, 16, "legacy-R-failure", "length", legacyRoundtripFailure);
        string path = Path.Combine(output, "exact-numbers.zip");
        using (var writer = new PackageWriter(path, true, Policy()))
        { string geometry = SeedGeometry(writer); writer.AddProperties("p", dictionary.Record(rows)); Component(writer, geometry, "1", "p"); dictionary.Write(writer); writer.Complete(Manifest(true)); }
        Archive archive = Read(path); var decoded = archive.Decode(archive.Properties["p"]);
        var raw = (Dictionary<string, object>)decoded["数值原始值（Revit 内部单位）"];
        Check(BitConverter.DoubleToInt64Bits((double)raw["precision"]) == BitConverter.DoubleToInt64Bits(1.2345678901234567), "Raw double precision lost.");
        Check((int)((Dictionary<string, object>)decoded["参数"])["int-min"] == Int32.MinValue, "Int32 display precision lost.");
        // .NET Framework 的 JavaScriptSerializer 不保留负零符号；独立检查 JSON 数值
        // 字面量，真实 JS 查看器另用 Object.is(value, -0) 验证端到端符号。
        Check(archive.Texts["parameterDictionary/numbers00001.json"].Contains("\"" + rows[3] + "\":-0"), "Negative zero sign lost on wire.");
        Check(archive.Texts["parameterDictionary/numbers00001.json"].Contains("\"" + rows[19] + "\":34.353675563991104"),
            "Parameter numbers must use cross-runtime G17 precision instead of legacy R.");
    }
    private static void Cancellation()
    {
        // 同时验证未写入前取消和已写出完整共享表分块后取消：异常必须穿过
        // 参数写出层，让 PackageWriter.Dispose 回滚临时 ZIP，保留原有目标。
        foreach (int stopAt in new[] { 1, 3 })
        {
            var dictionary = new ParameterSharedDictionary(); int[] rows = new int[1001 * 4];
            for (int i = 0; i < 1001; i++)
                dictionary.Add(rows, i * 4, "cancel-" + i, "cancel-" + i, "group", "unit", i, 3, "value", null);
            string path = Path.Combine(output, "cancel-" + stopAt + ".zip"); File.WriteAllText(path, "ORIGINAL");
            int calls = 0; long writtenAtCancel = -1;
            Reject<OperationCanceledException>(delegate
            {
                using (var writer = new PackageWriter(path, true, Policy()))
                {
                    string geometry = SeedGeometry(writer); Component(writer, geometry, "1", "p");
                    writer.AddProperties("p", dictionary.Record(rows));
                    dictionary.Write(writer, delegate
                    {
                        calls++;
                        if (calls == stopAt) { writtenAtCancel = writer.WrittenJsonBytes; throw new OperationCanceledException("Fixture cancellation"); }
                    });
                    writer.Complete(Manifest(true));
                }
            }, "dictionary checkpoint cancellation");
            Check(calls == stopAt, "Cancellation continued into later checkpoints.");
            Check(stopAt == 1 ? writtenAtCancel == 0 : writtenAtCancel > 0, "Cancellation did not exercise intended write boundary.");
            Check(File.ReadAllText(path) == "ORIGINAL" && Directory.GetFiles(output, ".cancel-" + stopAt + ".zip.bright-*.tmp").Length == 0,
                "Canceled dictionary write replaced the target or leaked temporary ZIP.");
        }
        string completed = Path.Combine(output, "checkpoint-final.zip"); int completedCalls = 0; long finalBytes = 0;
        using (var writer = new PackageWriter(completed, true, Policy()))
        {
            var dictionary = new ParameterSharedDictionary(); int[] rows = new int[4]; Add(dictionary, rows, 0, "A", "value", 1.0);
            string geometry = SeedGeometry(writer); Component(writer, geometry, "1", "p"); writer.AddProperties("p", dictionary.Record(rows));
            dictionary.Write(writer, delegate { completedCalls++; finalBytes = writer.WrittenJsonBytes; });
            // 六个非空表各一个起始检查点，全部 Flush 之后仍需一次最终检查。
            Check(completedCalls == 7 && finalBytes > 0, "Missing table-boundary or final checkpoint.");
            writer.Complete(Manifest(true));
        }
        string empty = Path.Combine(output, "checkpoint-empty.zip"); int emptyCalls = 0;
        using (var writer = new PackageWriter(empty, true, Policy()))
        {
            string geometry = SeedGeometry(writer); Component(writer, geometry, "1", "");
            new ParameterSharedDictionary().Write(writer, delegate { emptyCalls++; });
            Check(emptyCalls == 1, "Empty dictionary omitted its final cancellation checkpoint.");
            writer.Complete(Manifest(true));
        }
    }
    private static Element BenchmarkElement()
    {
        var parameters = new List<Parameter>();
        for (int i = 0; i < 24; i++)
        {
            string name = "工程共享参数_具有重复定义的较长参数名称_" + i;
            if (i < 12) parameters.Add(P(name, i, StorageType.String, "重复的工程属性文本与材料说明_" + new string((char)('a' + i), 120)));
            else if (i < 20) parameters.Add(P(name, i, StorageType.Double, i + 0.123456789, i + ".123 m"));
            else parameters.Add(P(name, i, StorageType.Integer, i));
        }
        return new Element(parameters);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Dictionary<string, object> MeasureLegacy(Element element, int count)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); long before = GC.GetTotalMemory(true), bytes = 0;
        var retained = new List<Dictionary<string, object>>(count);
        for (int i = 0; i < count; i++) retained.Add(RevitParameterReader.Capture(element));
        long memory = Math.Max(0, GC.GetTotalMemory(true) - before);
        foreach (var value in retained) bytes += Encoding.UTF8.GetByteCount(Json.Encode(value));
        GC.KeepAlive(retained); return D("retainedManagedBytes", memory, "metadataJsonBytes", bytes);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Dictionary<string, object> MeasureIndexed(Element element, int count)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); long before = GC.GetTotalMemory(true), bytes = 0;
        var dictionary = new ParameterSharedDictionary(); var retained = new List<int[]>(count);
        for (int i = 0; i < count; i++) retained.Add(Capture(dictionary, element));
        long memory = Math.Max(0, GC.GetTotalMemory(true) - before);
        foreach (int[] value in retained) bytes += Encoding.UTF8.GetByteCount(Json.Encode(dictionary.Record(value)));
        string path = Path.Combine(output, "benchmark-tables-" + count + ".zip");
        using (var writer = new PackageWriter(path, true, Policy()))
        { string geometry = SeedGeometry(writer); Component(writer, geometry, "1", ""); dictionary.Write(writer); writer.Complete(Manifest(true)); }
        bytes += Read(path).TableBytes;
        GC.KeepAlive(retained); GC.KeepAlive(dictionary);
        return D("retainedManagedBytes", memory, "metadataJsonBytes", bytes, "definitions", dictionary.DefinitionCount,
            "strings", dictionary.StringCount, "estimatedDictionaryRetainedBytes", dictionary.RetainedBytes);
    }
    private static void Benchmark()
    {
        var reports = new List<object>(); Element element = BenchmarkElement();
        foreach (int count in new[] { 1000, 10000 })
        {
            var legacy = MeasureLegacy(element, count); var indexed = MeasureIndexed(element, count);
            Check((long)indexed["metadataJsonBytes"] < (long)legacy["metadataJsonBytes"], "Shared JSON did not reduce repeated metadata.");
            Check((int)indexed["definitions"] == 24, "Benchmark grew definitions per element.");
            reports.Add(D("elements", count, "parametersPerElement", 24, "legacy", legacy, "indexed", indexed,
                "jsonReductionPercent", 100.0 * (1.0 - (double)(long)indexed["metadataJsonBytes"] / (long)legacy["metadataJsonBytes"]),
                "retainedManagedReductionPercent", 100.0 * (1.0 - (double)(long)indexed["retainedManagedBytes"] / Math.Max(1, (long)legacy["retainedManagedBytes"]))));
        }
        File.WriteAllText(Path.Combine(output, "synthetic-memory-json.json"), Json.Encode(D("scope", "Synthetic retained managed parameter snapshots; GC.GetTotalMemory after full GC; excludes native Revit, geometry, source identities and export timing. JSON bytes include rows plus all shared tables, excluding ZIP/container overhead.", "runs", reports)), new UTF8Encoding(false));
    }
    private static void Run(string name, Action action)
    {
        try { action(); results.Add(D("name", name, "result", "PASS")); Console.WriteLine("PASS " + name); }
        catch (Exception error) { failures++; results.Add(D("name", name, "result", "FAIL", "error", error.ToString())); Console.WriteLine("FAIL " + name + ": " + error.Message); }
    }
    private static int Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Provide an isolated output directory.");
        output = Path.GetFullPath(args[0]); Directory.CreateDirectory(output);
        Run("capture-indexed-zip-legacy-equivalence-and-sources", RoundTrip);
        Run("parameter-permutations-produce-identical-indices", Permutations);
        Run("invalid-indices-null-empty-collisions-and-budget-rollback", InvalidData);
        Run("501-record-table-and-property-chunks-and-sealing", ChunksAndSealing);
        Run("integer-double-and-signed-zero-wire-exactness", ExactNumbers);
        Run("dictionary-cancellation-checkpoints-preserve-original-target", Cancellation);
        Run("synthetic-1000-and-10000-element-memory-json", Benchmark);
        File.WriteAllText(Path.Combine(output, "report.json"), Json.Encode(D("result", failures == 0 ? "PASS" : "FAIL", "assertions", assertions,
            "failures", failures, "tests", results, "revitExecuted", false)), new UTF8Encoding(false));
        return failures == 0 ? 0 : 1;
    }
}
