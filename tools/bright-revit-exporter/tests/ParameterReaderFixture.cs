using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Autodesk.Revit.DB;
using BrightVision.Export;
using BrightVision.Revit;

internal static class ParameterReaderFixture
{
    private static int assertions, permutations;
    private static void Check(bool ok, string message) { assertions++; if (!ok) throw new Exception(message); }
    private static Parameter P(string name, long id, StorageType type, object value, string display = null)
    { return new Parameter(name, id, type, value, display); }
    private static Dictionary<string, object> D(params object[] pairs) { return PackageWriter.Fields(pairs); }
    private static void Verify(Parameter[] parameters, Dictionary<string, object> expectedValues, Dictionary<string, object> expectedRaw)
    {
        string firstJson = null;
        Permute(parameters, 0, delegate(Parameter[] order)
        {
            var reads = new Dictionary<Parameter, int>();
            foreach (Parameter p in order) reads[p] = p.DoubleReads;
            Dictionary<string, object> result = RevitParameterReader.Capture(new Element(order));
            var values = (Dictionary<string, object>)result["参数"];
            var raw = (Dictionary<string, object>)result["数值原始值（Revit 内部单位）"];
            Check(values.Count == expectedValues.Count, "Display parameter count changed.");
            Check(raw.Count == expectedRaw.Count, "Raw parameter count changed.");
            foreach (var pair in expectedValues) Check(values.ContainsKey(pair.Key) && Object.Equals(values[pair.Key], pair.Value), "Wrong display mapping: " + pair.Key);
            foreach (var pair in expectedRaw) Check(raw.ContainsKey(pair.Key) && Object.Equals(raw[pair.Key], pair.Value), "Wrong raw mapping: " + pair.Key);
            foreach (Parameter p in order) Check(p.DoubleReads - reads[p] == (p.Definition != null && p.StorageType == StorageType.Double ? 1 : 0), "Raw value must be read once.");
            string json = Json.Encode(result);
            if (firstJson == null) firstJson = json;
            Check(firstJson == json, "Parameter permutation changed serialized output.");
            permutations++;
        });
    }
    private static void Permute(Parameter[] items, int at, Action<Parameter[]> action)
    {
        if (at == items.Length) { action(items); return; }
        for (int i = at; i < items.Length; i++)
        {
            Parameter save = items[at]; items[at] = items[i]; items[i] = save;
            Permute(items, at + 1, action);
            save = items[at]; items[at] = items[i]; items[i] = save;
        }
    }
    private static void Reject(Action action, string message)
    {
        try { action(); } catch (InvalidDataException) { Check(true, message); return; }
        throw new Exception("Expected rejection: " + message);
    }
    private static void DisplayCacheIntegration()
    {
        var doc = new Document();
        Parameter first = P("长度", -1, StorageType.Double, 10.0, "3048 mm");
        Parameter second = P("长度", -1, StorageType.Double, 10.0, "3048 mm");
        var a = new Element(new[] { first }) { Document = doc, TypeId = new ElementId(10) };
        var b = new Element(new[] { second }) { Document = doc, TypeId = new ElementId(10) };
        string expected = Json.Encode(RevitParameterReader.Capture(a));
        using (var displays = new RevitParameterDisplayCache())
        {
            Check(Json.Encode(RevitParameterReader.Capture(a, displays)) == expected, "Cached capture preserves complete metadata on miss.");
            Check(Json.Encode(RevitParameterReader.Capture(b, displays)) == expected && second.FormatReads == 0
                && second.DoubleReads == 1 && displays.Hits == 1, "Cached capture retains fresh raw value and avoids repeated display formatting.");
            b.DefaultFormat = false; second.Display = "custom override";
            Check(Json.Encode(RevitParameterReader.Capture(b, displays)).Contains("custom override") && second.FormatReads == 1,
                "Element format override bypasses an already populated numeric display cache.");
            b.DefaultFormat = true; second.HasValue = false; second.Display = null;
            string uncached = Json.Encode(RevitParameterReader.Capture(b));
            Check(Json.Encode(RevitParameterReader.Capture(b, displays)) == uncached,
                "Unassigned value fallback stays identical with formatting cache enabled.");
        }
    }
    private static Parameter Metadata(Parameter parameter, string group, string unit)
    { parameter.Definition.Group = group; parameter.Unit = unit; return parameter; }
    private static void RecordIntegration()
    {
        // 相同名称和 ID 的别名必须先按组/单位身份排序；不能由原始数值或
        // ParameterSet 排列决定哪条记录得到无后缀的显示名称。
        Parameter[] parameters = new[] {
            Metadata(P("别名", 7, StorageType.Double, 11.0, "first"), "B", "A"),
            Metadata(P("别名", 7, StorageType.Double, 22.0, "second"), "A", "B"),
            Metadata(P("别名", 7, StorageType.Double, 33.0, "third"), "A", "A") };
        Verify(parameters, D("别名", "third", "别名 [7]", "second", "别名 [7] [7]", "first"),
            D("别名", 33.0, "别名 [7]", 22.0, "别名 [7] [7]", 11.0));
        string baseline = null;
        Permute(parameters, 0, delegate(Parameter[] order)
        {
            RevitParameterReader.ParameterRecord[] records = RevitParameterReader.CaptureRecords(new Element(order));
            Check(records.Length == 3, "Managed record count.");
            var projected = new List<object>();
            foreach (RevitParameterReader.ParameterRecord record in records)
            {
                Check(record.SourceName == "别名" && record.ParameterId == 7 && record.StorageType == StorageType.Double,
                    "Managed record must retain original parameter identity.");
                projected.Add(D("name", record.Name, "source", record.SourceName, "id", record.ParameterId,
                    "type", (int)record.StorageType, "group", record.Group, "unit", record.Unit, "display", record.Value, "raw", record.Raw));
            }
            string actual = Json.Encode(projected);
            if (baseline == null) baseline = actual;
            Check(actual == baseline, "Managed record identity depends on enumeration order.");
            permutations++;
        });
        Parameter unsupported = P("未知元数据", 9, StorageType.Double, 1.5, "1.5");
        unsupported.Definition.MetadataUnavailable = true; unsupported.MetadataUnavailable = true;
        RevitParameterReader.ParameterRecord item = RevitParameterReader.CaptureRecords(new Element(new[] { unsupported }))[0];
        Check(item.Group == String.Empty && item.Unit == String.Empty && item.Raw == 1.5 && (string)item.Value == "1.5",
            "Unavailable optional metadata must preserve display and raw values.");
        Parameter modern = Metadata(P("版本", 10, StorageType.Double, 2.0, "2"), "modern-group", "modern-unit");
        modern.Definition.LegacyGroup = "legacy-group"; modern.LegacyUnit = "legacy-unit";
        item = RevitParameterReader.CaptureRecords(new Element(new[] { modern }))[0];
#if REVIT_2024_OR_GREATER
        Check(item.Group == "modern-group" && item.Unit == "modern-unit", "Modern API identifiers take precedence.");
#else
        Check(item.Group == "legacy-group" && item.Unit == "legacy-unit", "Legacy API metadata fallback.");
#endif
        Parameter noId = P("无ID", 1, StorageType.Integer, 1); noId.Id = null;
        Reject(delegate { RevitParameterReader.CaptureRecords(new Element(new[] { noId })); }, "Null parameter ID is rejected.");
        double negativeZero = BitConverter.Int64BitsToDouble(Int64.MinValue);
        Parameter[] zeros = new[] { P("零", 1, StorageType.Double, 0.0, "a"), P("零", 1, StorageType.Double, negativeZero, "z") };
        Permute(zeros, 0, delegate(Parameter[] order)
        {
            RevitParameterReader.ParameterRecord[] records = RevitParameterReader.CaptureRecords(new Element(order));
            Check(BitConverter.DoubleToInt64Bits(records[0].Raw.Value) == Int64.MinValue && (string)records[0].Value == "z",
                "Signed zero identity must sort before display text and be permutation invariant.");
            Check(BitConverter.DoubleToInt64Bits(records[1].Raw.Value) == 0, "Positive zero raw bits changed.");
            permutations++;
        });
    }
    private static void VisibleScopeIntegration()
    {
        Parameter hidden = P("Hidden value", 37, StorageType.Double, 9.0, "9");
        Parameter core = P("Volume", (long)BuiltInParameter.HOST_VOLUME_COMPUTED, StorageType.Double, 2.0, "2 m3");
        var all = new EvolvingParameters(new[] { hidden });
        var element = new Element(all) { Document = new Document(), TypeId = new ElementId(84) };
        element.AdditionalParameters.Add(BuiltInParameter.HOST_VOLUME_COMPUTED, core);
        double precise = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(0.5) + 1);
        var first = Metadata(P("Size", 61, StorageType.Double, precise, "150 mm"), "PG_GEOMETRY", "DUT_MILLIMETERS");
        var second = Metadata(P("Size", 61, StorageType.Double, 0.5, "150 mm"), "PG_GEOMETRY", "DUT_MILLIMETERS");
        var literal = P("Size [61]", 62, StorageType.String, "custom name");
        element.OrderedParameters = new[] { literal, first, second };
        using (var displays = new RevitParameterDisplayCache())
        {
            var visible = RevitParameterReader.CaptureVisibleRecords(element, displays);
            Check(visible.Length == 3 && element.OrderedReads == 1, "Read the visible collection exactly once.");
            Check(visible[0].Name == "Size" && visible[1].Name == "Size [61] [61]" && visible[2].Name == "Size [61]",
                "Preserve same-ID aliases and a visible literal suffix without overwriting a name.");
            Check(visible[1].Raw.HasValue && BitConverter.DoubleToInt64Bits(visible[1].Raw.Value) == BitConverter.DoubleToInt64Bits(precise)
                && (string)visible[1].Value == "150 mm" && visible[1].Unit == "DUT_MILLIMETERS" && visible[1].Group == "PG_GEOMETRY",
                "Visible values retain the native raw bits, display, unit and group.");
            Check(first.DoubleReads == 1 && second.DoubleReads == 1, "Read each visible raw double once.");
            element.OrderedParameters = new Parameter[0];
            Check(RevitParameterReader.CaptureVisibleRecords(element, displays).Length == 0,
                "An empty visible collection stays empty when hidden properties exist.");
        }
        Check(all.Enumerations == 0 && element.CoreLookups == 0 && hidden.DoubleReads == 0 && core.DoubleReads == 0,
            "Visible capture must not enumerate all parameters or request hidden built-ins.");
        var complete = RevitParameterReader.CaptureRecords(element);
        Check(complete.Length == 2 && hidden.DoubleReads == 1 && core.DoubleReads == 1 && element.OrderedReads == 2,
            "The original full capture still enumerates and supplements hidden parameters.");
        element.OrderedParameters = new Parameter[2001];
        Reject(delegate { RevitParameterReader.CaptureVisibleRecords(element); }, "Visible parameters also respect the element limit.");
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length > 0 && (args.Length != 1 || args[0] != "--property-profile"))
                throw new ArgumentException("Expected --property-profile or no arguments.");
            VisibleScopeIntegration();
            if (args.Length == 1)
            {
                Console.WriteLine("{\"result\":\"PASS\",\"case\":\"property-profile\",\"assertions\":" + assertions + ",\"revitExecuted\":false}");
                return 0;
            }
            Verify(new[] { P("设计选项", -1013200, StorageType.ElementId, 5L, "主模型"), P("设计选项", -1013201, StorageType.ElementId, -1L) },
                D("设计选项", "-1", "设计选项 [-1013200]", "主模型"), D());
            Verify(new[] { P("类别", -1140362, StorageType.String, "结构基础"), P("类别", -1140363, StorageType.String, "结构基础") },
                D("类别", "结构基础", "类别 [-1140362]", "结构基础"), D());
            Verify(new[] { P("混合", 3, StorageType.String, "text"), P("混合", 2, StorageType.Double, 2.5), P("混合", 1, StorageType.Double, 1.25, "1.25 m") },
                D("混合", "1.25 m", "混合 [2]", "2.5", "混合 [3]", "text"), D("混合", 1.25, "混合 [2]", 2.5));
            Verify(new[] { P("X", 1, StorageType.Integer, 11), P("X", 2, StorageType.Double, 22.0), P("X [2]", 3, StorageType.String, "literal"), P("X [2] [2]", 4, StorageType.Integer, 44), P("X [2]", 5, StorageType.Integer, 55) },
                D("X", 11, "X [2] [2] [2]", "22", "X [2]", "literal", "X [2] [2]", 44, "X [2] [5]", 55), D("X [2] [2] [2]", 22.0));
            CultureInfo previous = CultureInfo.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new CultureInfo("tr-TR");
                Verify(new[] { P("i", 1, StorageType.String, "a"), P("I", 2, StorageType.String, "b"), P("ı", 3, StorageType.String, "c"), P("İ", 4, StorageType.String, "d") }, D("i", "a", "I", "b", "ı", "c", "İ", "d"), D());
            }
            finally { System.Threading.Thread.CurrentThread.CurrentCulture = previous; }
            Verify(new[] { P("空", 1, StorageType.None, null), P("长文本", 2, StorageType.String, new string('x', 4097)) }, D("空", null, "长文本", new string('x', 4096)), D());
            Parameter missing = P("忽略", 3, StorageType.String, "ignored"); missing.Definition = null;
            Verify(new[] { missing, P("保留", 2, StorageType.Integer, 7) }, D("保留", 7), D());
            Check(missing.StorageTypeReads == 0, "An entry without a definition must be skipped before observing its storage type.");
#if REVIT_2024_OR_GREATER
            Verify(new[] { P("大ID", 4294967297L, StorageType.ElementId, 8589934593L), P("大ID", 4294967298L, StorageType.Integer, 8) },
                D("大ID", "8589934593", "大ID [4294967298]", 8), D());
#endif
            Verify(new[] { P("A", -1017005, StorageType.Integer, 1), P("B", -1017005, StorageType.Double, 2.0) }, D("A", 1, "B", "2"), D("B", 2.0));
            Verify(new[] { P("A", 1, StorageType.Integer, 1), P("A", 1, StorageType.Integer, 2) }, D("A", 1, "A [1]", 2), D());
            Verify(new[] { P("钢筋长度", -1017016, StorageType.Double, 2.5, "2.50 m"), P("钢筋长度", -1017016, StorageType.Double, 1.25, "1.25 m"), P("钢筋长度", -1017016, StorageType.Double, 2.5, "2.50 m") },
                D("钢筋长度", "1.25 m", "钢筋长度 [-1017016]", "2.50 m", "钢筋长度 [-1017016] [-1017016]", "2.50 m"),
                D("钢筋长度", 1.25, "钢筋长度 [-1017016]", 2.5, "钢筋长度 [-1017016] [-1017016]", 2.5));
            Verify(new[] { P("同显示值", 7, StorageType.Double, 2.001, "2"), P("同显示值", 7, StorageType.Double, 2.002, "2") },
                D("同显示值", "2", "同显示值 [7]", "2"), D("同显示值", 2.001, "同显示值 [7]", 2.002));
            var many = new List<Parameter>();
            for (int i = 0; i < 2000; i++) many.Add(P("P" + i, i, StorageType.Integer, i));
            Check(((Dictionary<string, object>)RevitParameterReader.Capture(new Element(many))["参数"]).Count == 2000, "2000 parameter boundary changed.");
            many.Add(missing);
            Reject(delegate { RevitParameterReader.Capture(new Element(many)); }, "Limit includes undefined parameters.");
            DisplayCacheIntegration();
            RecordIntegration();
            // 原生集合漏列、但按内置 ID 实际可读的参数，必须进入同一套排序和 raw 映射。
            Parameter offset = P("Middle Elevation", -1114132, StorageType.Double, 2.5, "762 mm");
            var sparse = new Element(new[] { P("Base", 1, StorageType.Integer, 7) });
            sparse.AdditionalParameters.Add(BuiltInParameter.RBS_OFFSET_PARAM, offset);
            var supplemented = RevitParameterReader.CaptureRecords(sparse);
            Check(supplemented.Length == 2, "Missing native-enumeration offset must be supplemented.");
            Check(supplemented[1].ParameterId == -1114132 && supplemented[1].Supplemented && supplemented[1].Raw == 2.5
                && (string)supplemented[1].Value == "762 mm", "Supplement preserves native identity, display and raw value.");
            Check(offset.DoubleReads == 1, "Supplement reads the raw value once.");
            Check(offset.StorageTypeReads == 1, "Supplement reads the storage type once after validating its identity.");
            var aliases = new Element(new[] { offset, P("Middle Elevation", -1114132, StorageType.Double, 3.0, "914 mm") });
            aliases.AdditionalParameters.Add(BuiltInParameter.RBS_OFFSET_PARAM, offset);
            var aliasRecords = RevitParameterReader.CaptureRecords(aliases);
            Check(aliasRecords.Length == 2 && !aliasRecords[0].Supplemented && !aliasRecords[1].Supplemented,
                "Already enumerated aliases remain distinct and are not supplemented again.");
            string stableCore = null;
            for (int mask = 0; mask < 4; mask++)
            {
                Parameter familyName = P("Family Name", -1002002, StorageType.String, "Basic Wall");
                Parameter volume = P("Volume", -1012806, StorageType.Double, 12.5, "12.5 m3");
                var visible = new List<Parameter> { P("Base", 1, StorageType.Integer, 7) };
                if ((mask & 1) != 0) visible.Add(familyName);
                if ((mask & 2) != 0) visible.Add(volume);
                var element = new Element(visible);
                element.AdditionalParameters.Add(BuiltInParameter.SYMBOL_FAMILY_NAME_PARAM, familyName);
                element.AdditionalParameters.Add(BuiltInParameter.HOST_VOLUME_COMPUTED, volume);
                string actual = Json.Encode(RevitParameterReader.Capture(element));
                if (stableCore == null) stableCore = actual;
                Check(actual == stableCore, "Core identity and quantity values must not depend on enumeration cache visibility.");
                Check(volume.DoubleReads == 1, "Core quantity must be read only once even when already enumerated.");
            }
            Parameter baseValue = P("Base", 1, StorageType.Double, 2.0, "2 m");
            Parameter attached = P("Top is Attached", -1001117, StorageType.Integer, 1);
            var evolving = new EvolvingParameters(new[] { baseValue }, new[] { baseValue, attached });
            var recovered = RevitParameterReader.CaptureRecords(new Element(evolving));
            Check(recovered.Length == 2 && recovered[1].RecoveredAfterEnumeration, "New native parameter must be captured after lazy materialization.");
            Check(baseValue.DoubleReads == 1, "Repeated enumeration must not repeat existing numeric reads.");
            Check(evolving.Enumerations == 3, "Enumeration must stop after the first unchanged identity set.");
            Check(baseValue.StorageTypeReads == 3 && attached.StorageTypeReads == 2,
                "Storage type must be read once per occurrence, including newly recovered entries and the convergence pass.");
            Reject(delegate {
                RevitParameterReader.CaptureRecords(new Element(new EvolvingParameters(
                    new[] { baseValue }, new[] { baseValue, attached }, new[] { baseValue, attached, P("X", 2, StorageType.Integer, 2) },
                    new[] { baseValue, attached, P("X", 2, StorageType.Integer, 2), P("Y", 3, StorageType.Integer, 3) })));
            }, "Non-converging native parameter collection must fail instead of silently dropping values.");
            var quantityElement = new Element(new Parameter[0]) { Document = new Document(), TypeId = new ElementId(7) };
            Parameter observedVolume = P("Volume", (long)BuiltInParameter.HOST_VOLUME_COMPUTED, StorageType.Double, 900.0, "900");
            observedVolume.HasValue = false;
            quantityElement.AdditionalParameters.Add(BuiltInParameter.HOST_VOLUME_COMPUTED, observedVolume);
            using (var displays = new RevitParameterDisplayCache())
            {
                var state = RevitParameterReader.CaptureRecords(quantityElement, displays)[0];
                Check(state.Supplemented && state.QuantityBuiltInConfirmed && state.ObservedAssignment == false && state.Raw == 900.0,
                    "An unset supplemental quantity must retain its observed false assignment separately from its raw value.");
                Check(observedVolume.DoubleReads == 1 && observedVolume.FormatReads == 1,
                    "Assignment observation must not add native numeric or formatting calls.");
                observedVolume.HasValue = true;
                state = RevitParameterReader.CaptureRecords(quantityElement, displays)[0];
                Check(state.ObservedAssignment == true, "Assigned quantity observation was lost.");
            }
            Check(!RevitParameterReader.CaptureRecords(quantityElement)[0].ObservedAssignment.HasValue,
                "A read without the formatter cannot invent an assignment observation.");
            var enumeratedQuantity = new Element(new[] { observedVolume }) { Document = new Document(), TypeId = new ElementId(8) };
            using (var displays = new RevitParameterDisplayCache())
            {
                var state = RevitParameterReader.CaptureRecords(enumeratedQuantity, displays)[0];
                Check(!state.Supplemented && state.QuantityBuiltInConfirmed && state.ObservedAssignment == true,
                    "An enumerated quantity must require the same native built-in definition proof.");
                ((InternalDefinition)observedVolume.Definition).BuiltIn = BuiltInParameter.INVALID;
                Check(!RevitParameterReader.CaptureRecords(enumeratedQuantity, displays)[0].QuantityBuiltInConfirmed,
                    "Matching numeric ID alone cannot replace native built-in definition proof.");
            }
            Console.WriteLine("{\"result\":\"PASS\",\"assertions\":" + assertions + ",\"permutations\":" + permutations + ",\"revitExecuted\":false}");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
    private sealed class EvolvingParameters : System.Collections.Generic.IEnumerable<Parameter>
    {
        private readonly Parameter[][] snapshots;
        internal int Enumerations;
        internal EvolvingParameters(params Parameter[][] snapshots) { this.snapshots = snapshots; }
        public System.Collections.Generic.IEnumerator<Parameter> GetEnumerator()
        { int index = Math.Min(Enumerations++, snapshots.Length - 1); return ((System.Collections.Generic.IEnumerable<Parameter>)snapshots[index]).GetEnumerator(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() { return GetEnumerator(); }
    }
}
