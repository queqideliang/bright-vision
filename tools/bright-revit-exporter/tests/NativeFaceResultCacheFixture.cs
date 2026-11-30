using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BrightVision.Export;

// Pure-value stand-in for the production result; no Autodesk assembly loaded.
namespace BrightVision.Export
{
    internal sealed class OptimizedFaceMesh
    {
        internal readonly double[] Positions, Normals, Uv;
        internal readonly int[] Indices;
        internal OptimizedFaceMesh(double[] positions, double[] normals, double[] uv, int[] indices)
        { Positions = positions; Normals = normals; Uv = uv; Indices = indices; }
    }
}
internal static class NativeFaceResultCacheFixture
{
    private static int checks;
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); checks++; }
    private static bool Throws<T>(Action action) where T : Exception { try { action(); return false; } catch (T) { return true; } }
    private static OptimizedFaceMesh Mesh(double marker)
    { return new OptimizedFaceMesh(new[] { marker, 0, 0, 1, 0, 0, 0, 1, 0 }, new double[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 }, new double[6], new[] { 0, 1, 2 }); }
    private static long Bytes(string key, OptimizedFaceMesh mesh)
    { return 512L + 2L * key.Length + 8L * (mesh.Positions.Length + (long)mesh.Normals.Length + mesh.Uv.Length) + 4L * mesh.Indices.Length; }
    private static void ValuesAndIdentity()
    {
        var cache = new NativeFaceResultCache(); OptimizedFaceMesh result;
        Check(cache.MaximumBytes == 67108864 && cache.MaximumEntries == 4096, "Default byte/entry limits changed.");
        Check(!cache.TryGet(null, out result) && result == null && !cache.TryGet("missing", out result) && cache.Misses == 2, "Unknown keys cannot produce a mesh.");
        var input = Mesh(7); input.Positions[1] = BitConverter.Int64BitsToDouble(Int64.MinValue);
        string key = "doc-A|face-1|raw-sha|material-sha|lod-sha";
        Check(cache.TryAdd(key, input) && cache.RetainedBytes == Bytes(key, input) && cache.EntryCount == 1, "Admission must account actual array lengths and full UTF16 key.");
        input.Positions[0] = 100; input.Normals[2] = 100; input.Uv[0] = 100; input.Indices[0] = 2;
        Check(cache.TryGet(key, out result) && result.Positions[0] == 7 && result.Normals[2] == 1 && result.Uv[0] == 0 && result.Indices[0] == 0, "Original array mutation changed owned cached data.");
        Check(BitConverter.DoubleToInt64Bits(result.Positions[1]) == Int64.MinValue, "Clone must preserve exact negative-zero bits.");
        Check(!Object.ReferenceEquals(result, input) && !Object.ReferenceEquals(result.Positions, input.Positions) && !Object.ReferenceEquals(result.Normals, input.Normals) && !Object.ReferenceEquals(result.Uv, input.Uv) && !Object.ReferenceEquals(result.Indices, input.Indices), "Cache must own all four arrays.");
        OptimizedFaceMesh again;
        Check(cache.TryGet(key, out again) && Object.ReferenceEquals(again, result), "Read-only hits should borrow the same owned value, not re-clone.");
        Check(!cache.TryAdd(key, Mesh(999)) && cache.DuplicateAdds == 1 && cache.TryGet(key, out again) && again.Positions[0] == 7, "Duplicate key must not silently overwrite its result.");
        foreach (string other in new[] { "doc-B|face-1|raw-sha|material-sha|lod-sha", "doc-A|face-2|raw-sha|material-sha|lod-sha", "doc-A|face-1|raw-sha-X|material-sha|lod-sha", "doc-A|face-1|raw-sha|material-sha-X|lod-sha", "doc-A|face-1|raw-sha|material-sha|lod-sha-X", key.ToUpperInvariant(), key + "\0" })
            Check(!cache.TryGet(other, out again) && again == null, "No cross-key reuse is permitted: " + other);
        string prefix = new string('x', 2048);
        Check(cache.TryAdd(prefix + "A", Mesh(1)) && cache.TryAdd(prefix + "B", Mesh(2)) && cache.TryGet(prefix + "A", out again) && again.Positions[0] == 1 && cache.TryGet(prefix + "B", out again) && again.Positions[0] == 2, "Long keys must not be truncated into collisions.");
    }
    private static void BoundsAndRecency()
    {
        var mesh = Mesh(1); long one = Bytes("A", mesh); OptimizedFaceMesh result;
        var bytes = new NativeFaceResultCache(one * 2, 4096);
        Check(bytes.TryAdd("A", mesh) && bytes.TryAdd("B", Mesh(2)) && bytes.RetainedBytes == one * 2, "Byte boundary must admit exactly fitting entries.");
        Check(bytes.TryGet("A", out result) && bytes.TryAdd("C", Mesh(3)) && bytes.Evictions == 1 && !bytes.TryGet("B", out result), "A cache hit must move its entry ahead of the least-recent one.");
        Check(bytes.TryGet("A", out result) && result.Positions[0] == 1 && bytes.TryGet("C", out result) && result.Positions[0] == 3 && bytes.EntryCount == 2 && bytes.RetainedBytes == one * 2, "Byte-budget eviction must preserve remaining keys and accounting.");
        long retained = bytes.RetainedBytes, evictions = bytes.Evictions;
        Check(!bytes.TryAdd(new string('k', 4096), mesh) && bytes.RejectedEntries == 1 && bytes.RetainedBytes == retained && bytes.Evictions == evictions, "Oversized key must reject before eviction or clone.");
        var tooLarge = new OptimizedFaceMesh(new double[300], new double[300], new double[200], new[] { 0, 1, 2 });
        Check(!bytes.TryAdd("large", tooLarge) && bytes.RejectedEntries == 2 && bytes.RetainedBytes == retained, "Actual geometry byte budget must reject large arrays.");
        var entries = new NativeFaceResultCache(67108864, 2);
        Check(entries.TryAdd("A", mesh) && entries.TryAdd("B", mesh) && entries.TryGet("A", out result) && entries.TryAdd("C", mesh) && !entries.TryGet("B", out result) && entries.EntryCount == 2 && entries.Evictions == 1, "Entry-count budget must also evict least recent.");
        var exact = new NativeFaceResultCache(one, 1);
        Check(exact.TryAdd("A", mesh) && exact.RetainedBytes == one, "Exact single-entry capacity should fit.");
        var shortBudget = new NativeFaceResultCache(one - 1, 1);
        Check(!shortBudget.TryAdd("A", mesh) && shortBudget.EntryCount == 0 && shortBudget.RetainedBytes == 0, "One byte less than cost must reject.");
        Check(!entries.TryAdd(null, mesh) && !entries.TryAdd("", mesh) && !entries.TryAdd("null", null) && !entries.TryAdd("shape", new OptimizedFaceMesh(new double[9], new double[6], new double[6], new[] { 0, 1, 2 })), "Invalid key/array shapes must be rejected.");
        long hits = entries.Hits, misses = entries.Misses;
        entries.Clear(); Check(entries.EntryCount == 0 && entries.RetainedBytes == 0 && entries.Hits == hits && entries.Misses == misses && !entries.TryGet("A", out result), "Clear must release owned entries while retaining telemetry totals.");
        Check(Throws<ArgumentOutOfRangeException>(() => new NativeFaceResultCache(0, 1)) && Throws<ArgumentOutOfRangeException>(() => new NativeFaceResultCache(67108865, 1)) && Throws<ArgumentOutOfRangeException>(() => new NativeFaceResultCache(1, 0)) && Throws<ArgumentOutOfRangeException>(() => new NativeFaceResultCache(1, 4097)), "Constructor must enforce the hard ceiling.");
        var fields = typeof(NativeFaceResultCache).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Check(fields.All(f => !typeof(Delegate).IsAssignableFrom(f.FieldType) && !f.FieldType.FullName.StartsWith("Autodesk.")), "Cache must not retain a delegate or native object.");
    }
    private static int Main(string[] args)
    {
        try
        {
            ValuesAndIdentity(); BoundsAndRecency();
            File.WriteAllText(args[0], "{\"schema\":\"BV.NativeFaceResultCacheFixture/1\",\"result\":\"PASS\",\"assertions\":" + checks + ",\"nativeHostExecuted\":false,\"scope\":\"Values-only ownership, full-key isolation, byte/entry budgets, LRU, counters and negative-zero preservation; borrowed hits require caller immutability\"}", new UTF8Encoding(false));
            Console.WriteLine("PASS: " + checks + " native-face result cache assertions."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
