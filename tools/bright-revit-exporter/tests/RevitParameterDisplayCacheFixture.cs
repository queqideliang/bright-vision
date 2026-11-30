using System;
using System.IO;
using System.Text;
using Autodesk.Revit.DB;
using BrightVision.Revit;

internal static class RevitParameterDisplayCacheFixture
{
    private static int checks;
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); checks++; }
    private static bool Throws<T>(Action action) where T : Exception { try { action(); return false; } catch (T) { return true; } }
    private static Element Element(int doc, long type) { return new Element { Doc = new Document(doc), Type = new ElementId(type) }; }
    private static string Format(RevitParameterDisplayCache cache, RevitParameterDisplayCache.ElementContext context, Parameter parameter, string name = "Length", long id = -100)
    { return cache.Format(context, parameter, new ElementId(id), name, id, parameter.AsDouble()); }
    private static void DefaultReuseAndOverrides()
    {
        var cache = new RevitParameterDisplayCache(); var element = Element(1, 10); var parameter = new Parameter { Raw = 5, Display = "5 m" };
        using (var context = cache.Begin(element))
        {
            Check(Format(cache, context, parameter) == "5 m" && Format(cache, context, parameter) == "5 m", "Default formatting must preserve its exact string.");
            Check(cache.Hits == 1 && cache.Misses == 1 && cache.FormatCalls == 1 && parameter.FormatCalls == 1 && parameter.RawReads == 2, "A hit must skip only formatting; the caller still reads every raw double.");
            Check(element.DocumentReads == 1 && element.TypeReads == 1 && element.FormatQueries == 2, "Context reads document/type once but every lookup checks the element override.");
            var options = new FormatOptions(); element.Query = id => options;
            Check(Format(cache, context, parameter) == "5 m" && options.Disposed && element.FormatQueries == 3, "Native options must be queried/disposed even on a hit.");
            element.Query = id => new FormatOptions { Default = false }; parameter.Display = "500 cm custom";
            Check(Format(cache, context, parameter) == "500 cm custom" && cache.Bypasses == 1 && parameter.FormatCalls == 2, "An override on the same element must bypass an existing cache hit.");
            element.Query = id => new FormatOptions(); parameter.Display = "should be cached default";
            Check(Format(cache, context, parameter) == "5 m", "An override result must never overwrite cached default formatting.");
        }
        var second = Element(1, 10); second.Query = id => new FormatOptions { Default = false };
        using (var context = cache.Begin(second)) Check(Format(cache, context, new Parameter { Raw = 5, Display = "instance-specific" }) == "instance-specific", "Instances sharing type and document may still have different overrides.");
        Check(cache.DocumentCount == 1, "Equal Document wrappers must share the runtime ordinal.");
    }
    private static void CompleteKeyAndNull()
    {
        var cache = new RevitParameterDisplayCache(); var p = new Parameter { Raw = 1, Display = "doc1-type1" };
        using (var c = cache.Begin(Element(1, 1))) Check(Format(cache, c, p) == p.Display, "Initial key admission failed.");
        using (var c = cache.Begin(Element(1, 1))) { p.Display = "same wrapper identity"; Check(Format(cache, c, p) == "doc1-type1", "Document.Equals wrapper identity was not reused."); }
        using (var c = cache.Begin(Element(2, 1))) { p.Display = "doc2"; Check(Format(cache, c, p) == "doc2", "Different opened docs with identical paths/hash must not share formatting."); }
        using (var c = cache.Begin(Element(1, 2))) { p.Display = "type2"; Check(Format(cache, c, p) == "type2", "Type context must stay isolated."); }
        using (var c = cache.Begin(Element(1, 1)))
        {
            p.Display = "different name"; Check(Format(cache, c, p, "length") == p.Display, "Definition names are ordinal and case-sensitive.");
            p.Display = "different id"; Check(Format(cache, c, p, "Length", -101) == p.Display, "Parameter ID must stay isolated.");
            p.Raw = 2; p.Display = "different raw"; Check(Format(cache, c, p) == p.Display, "Raw values must stay isolated.");
            p.Raw = 0; p.Display = "+0"; Check(Format(cache, c, p) == "+0", "Positive zero failed.");
            p.Raw = BitConverter.Int64BitsToDouble(Int64.MinValue); p.Display = "-0"; Check(Format(cache, c, p) == "-0", "Raw negative-zero bits must not alias positive zero.");
            p.Raw = 99; p.Display = null; long calls = cache.FormatCalls; Check(Format(cache, c, p) == null && Format(cache, c, p) == null && cache.FormatCalls == calls + 1, "Cached null must be distinguishable from a missing key.");
        }
        using (var other = new RevitParameterDisplayCache()) using (var c = other.Begin(Element(1, 1)))
        { p.Raw = 1; p.Display = "new export units"; Check(Format(other, c, p) == p.Display, "Another export session must not reuse earlier formatting."); }
#if REVIT_2024_OR_GREATER
        using (var c = cache.Begin(Element(1, 5000000000L))) { p.Display = "64-bit IDs"; Check(Format(cache, c, p, "Length", 6000000000L) == p.Display, "2024+ native IDs must remain 64-bit without IntegerValue."); }
#endif
    }
    private static void SafeBypassAndExceptions()
    {
        var cache = new RevitParameterDisplayCache(); var p = new Parameter { Raw = 3, Display = "original" };
        foreach (var element in new[] { Element(1, -1), new Element { Doc = null }, new Element { Doc = new Document(1), Type = null }, new Element { ThrowDocument = true }, new Element { Doc = new Document(1), ThrowType = true }, null })
            using (var c = cache.Begin(element)) Check(Format(cache, c, p) == "original", "Unavailable/typeless context must use original formatting.");
        var available = Element(1, 1);
        using (var c = cache.Begin(available))
        {
            foreach (Func<ElementId, FormatOptions> query in new Func<ElementId, FormatOptions>[] { id => { throw new InvalidOperationException(); }, id => null, id => new FormatOptions { ThrowRead = true }, id => new FormatOptions { ThrowDispose = true } })
            { available.Query = query; int before = p.FormatCalls; Check(Format(cache, c, p) == "original" && p.FormatCalls == before + 1, "Query failure must invoke the original formatter exactly once."); }
            available.Query = id => new FormatOptions();
            foreach (double raw in new[] { Double.NaN, Double.PositiveInfinity, Double.NegativeInfinity }) { p.Raw = raw; Check(Format(cache, c, p) == "original", "Nonfinite raw input must not enter formatting reuse."); }
            p.Raw = 3; int beforeFailure = p.FormatCalls; p.ThrowFormat = true;
            Check(Throws<InvalidOperationException>(() => Format(cache, c, p)) && p.FormatCalls == beforeFailure + 1, "Original formatter failure must propagate once, not retry or become a cached null.");
            Check(Throws<InvalidOperationException>(() => cache.Format(c, p, new ElementId(-999), "Length", -100, 3)) && p.FormatCalls == beforeFailure + 2, "Mismatched ID bypass must not catch/retry a formatter exception.");
            p.ThrowFormat = false;
            using (var other = new RevitParameterDisplayCache()) Check(Format(other, c, p) == "original" && other.Bypasses == 1, "A context cannot be reused by another cache session.");
            c.Dispose(); Check(Format(cache, c, p) == "original", "Disposed element context must bypass.");
        }
        var active = cache.Begin(available); cache.Dispose();
        Check(Format(cache, active, p) == "original" && cache.RetainedBytes == 0 && cache.EntryCount == 0 && cache.DocumentCount == 0, "Disposed export session must release entries and bypass old contexts."); active.Dispose();
        Check(cache.FormatOptionQueryFailures == 3, "Throwing query/read/dispose failures must be counted.");
    }
    private static void AssignmentState()
    {
        using (var cache = new RevitParameterDisplayCache()) using (var context = cache.Begin(Element(1, 1)))
        {
            var parameter = new Parameter { Raw = 0, Display = null, Assigned = false };
            Check(Format(cache, context, parameter) == null && cache.EntryCount == 0 && cache.Bypasses == 1, "Unassigned numeric values must not seed a null result for assigned zero.");
            parameter.Assigned = true; parameter.Display = "0 mm";
            Check(Format(cache, context, parameter) == "0 mm" && cache.EntryCount == 1 && cache.Misses == 1, "Assigned zero must use its actual formatter after unassigned zero.");
            parameter.Assigned = false; parameter.Display = null;
            Check(Format(cache, context, parameter) == null && cache.Hits == 0 && cache.Bypasses == 2, "An existing assigned-zero cache entry must not replace an unassigned null.");
            parameter.ThrowHasValue = true; parameter.Display = "original on assignment query failure";
            int before = parameter.FormatCalls;
            Check(Format(cache, context, parameter) == parameter.Display && parameter.FormatCalls == before + 1 && cache.ValueStateQueryFailures == 1, "HasValue query failure must bypass and format exactly once.");
            Check(cache.FormatOptionQueries == 1, "Ineligible assignment states must never perform a cache lookup or need a unit override query.");
        }
    }
    private static void Budgets()
    {
        var p = new Parameter { Raw = 1, Display = "x" }; long one = 128 + RevitParameterDisplayCache.EntryOverheadBytes + 2 * ("Length".Length + 1);
        using (var cache = new RevitParameterDisplayCache(1, one)) using (var c = cache.Begin(Element(1, 1)))
        {
            Check(Format(cache, c, p) == "x" && cache.EntryCount == 1 && cache.RetainedBytes == one, "Exact byte budget must include document/key/result estimates.");
            p.Raw = 2; p.Display = "y"; Check(Format(cache, c, p) == "y" && cache.EntryCount == 1 && cache.Evictions == 1 && cache.RejectedEntries == 0 && cache.RetainedBytes == one, "Full cache replaces its oldest entry without changing the result or exceeding either budget.");
        }
        using (var cache = new RevitParameterDisplayCache(3, one - 1)) using (var c = cache.Begin(Element(1, 1)))
        { Check(Format(cache, c, p) == "y" && cache.EntryCount == 0 && cache.RejectedEntries == 1, "One-byte-short capacity must reject, not truncate output."); }
        using (var cache = new RevitParameterDisplayCache(2, 512)) using (var c = cache.Begin(Element(1, 1)))
        { p.Display = new string('z', 1000); Check(Format(cache, c, p) == p.Display && cache.EntryCount == 0 && cache.RetainedBytes == 128, "Large formatted strings must bypass storage with exact output retained."); }
        using (var cache = new RevitParameterDisplayCache(1, 1024))
        { using (var c = cache.Begin(Element(1, 1))) Format(cache, c, p); using (var c = cache.Begin(Element(2, 1))) Format(cache, c, p); Check(cache.DocumentCount == 1 && cache.Bypasses == 1, "Document identity registry must also be bounded."); }
        Check(Throws<ArgumentOutOfRangeException>(() => new RevitParameterDisplayCache(0, 1)) && Throws<ArgumentOutOfRangeException>(() => new RevitParameterDisplayCache(16385, 1)) && Throws<ArgumentOutOfRangeException>(() => new RevitParameterDisplayCache(1, 0)) && Throws<ArgumentOutOfRangeException>(() => new RevitParameterDisplayCache(1, 8388609)), "Hard ceilings cannot be exceeded through constructor arguments.");
    }
    private static void EvictionAndPressure()
    {
        long entryBytes = RevitParameterDisplayCache.EntryOverheadBytes + 2 * ("Length".Length + 1);
        using (var cache = new RevitParameterDisplayCache(8, 128 + 2 * entryBytes))
        using (var context = cache.Begin(Element(1, 1)))
        {
            var p = new Parameter { Raw = 1, Display = "a" };
            Format(cache, context, p); p.Raw = 2; p.Display = "b"; Format(cache, context, p);
            p.Raw = 1; p.Display = "wrong"; Check(Format(cache, context, p) == "a", "Hit must refresh recency without replacing its cached value.");
            p.Raw = 3; p.Display = "c"; Format(cache, context, p);
            Check(cache.Evictions == 1 && cache.EntryCount == 2 && cache.RetainedBytes == 128 + 2 * entryBytes,
                "Byte pressure must evict the least recently used value while preserving document accounting.");
            p.Raw = 1; Check(Format(cache, context, p) == "a", "Recently touched value was evicted instead of the oldest.");
            long before = cache.Evictions; p.Raw = 4; p.Display = new string('x', 1000);
            Check(Format(cache, context, p) == p.Display && cache.Evictions == before && cache.EntryCount == 2 && cache.RejectedEntries == 1,
                "An oversized result must be rejected before evicting useful entries.");
            p.Raw = 5; p.ThrowFormat = true;
            Check(Throws<InvalidOperationException>(() => Format(cache, context, p)) && cache.Evictions == before && cache.EntryCount == 2,
                "A formatter exception must not evict entries or get retried.");
            p.ThrowFormat = false; p.Raw = 2; p.Display = "fresh";
            Check(Format(cache, context, p) == "fresh", "An evicted key must use the original formatter anew.");
        }
        using (var cache = new RevitParameterDisplayCache(1, 2048))
        using (var context = cache.Begin(Element(1, 1)))
        {
            var p = new Parameter { Raw = 1, Display = null };
            Format(cache, context, p); p.Raw = 2; p.Display = "other"; Format(cache, context, p);
            p.Raw = 1; p.Display = null; Format(cache, context, p); long calls = cache.FormatCalls;
            Check(Format(cache, context, p) == null && cache.FormatCalls == calls, "Re-admitted null must remain a distinguishable hit.");
        }
        using (var cache = new RevitParameterDisplayCache(4, 8192))
        using (var context = cache.Begin(Element(1, 1)))
        {
            var p = new Parameter();
            for (int i = 0; i < 4; i++) { p.Raw = i; p.Display = "cold" + i; Format(cache, context, p); }
            for (int repeat = 0; repeat < 50; repeat++)
                for (int i = 0; i < 4; i++)
                {
                    p.Raw = 100 + i; p.Display = "hot" + i;
                    Check(Format(cache, context, p) == p.Display, "Cache pressure changed the original display output.");
                    Check(cache.EntryCount <= 4 && cache.RetainedBytes <= 8192, "Pressure replay exceeded hard storage budgets.");
                }
            Check(cache.FormatCalls == 8 && cache.Hits == 196 && cache.Evictions == 4,
                "A later repeated working set must replace stale entries: 8 formats versus 204 for reject-on-full.");
            Check(p.RawReads == 204 && context.Element.FormatQueries == 204,
                "Pressure benefit must retain every original raw read and per-element format override check.");
        }
    }
    private static int Main(string[] args)
    {
        try
        {
            DefaultReuseAndOverrides(); CompleteKeyAndNull(); SafeBypassAndExceptions(); AssignmentState(); Budgets(); EvictionAndPressure();
            File.WriteAllText(args[0], "{\"schema\":\"BV.ParameterDisplayCacheFixture/1\",\"result\":\"PASS\",\"assertions\":" + checks + ",\"nativeHostExecuted\":false,\"scope\":\"API substitutes: document/type/definition/raw-bit isolation, per-lookup override checks, null hits, raw reads, bypass/exception behavior and bounded storage\"}", new UTF8Encoding(false));
            Console.WriteLine("PASS: " + checks + " parameter display cache assertions."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
