using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BrightVision.Export;

internal static class InstanceGeometryCacheFixture
{
    private static readonly List<object> checks = new List<object>();
    private sealed class FakeDocument
    {
        internal object Native = new object();
        public override bool Equals(object other) { var value = other as FakeDocument; return value != null && Object.ReferenceEquals(Native, value.Native); }
        public override int GetHashCode() { return 17; }
    }
    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException(name);
        checks.Add(new Dictionary<string, object> { { "name", name }, { "result", "PASS" } });
    }
    private static bool Near(double a, double b) { return Math.Abs(a - b) <= 1e-10 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b))); }
    private static double[] Identity() { return new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }; }
    private static double[] Point(double[] matrix, double x, double y, double z)
    { return new[] { matrix[0] * x + matrix[4] * y + matrix[8] * z + matrix[12], matrix[1] * x + matrix[5] * y + matrix[9] * z + matrix[13], matrix[2] * x + matrix[6] * y + matrix[10] * z + matrix[14] }; }
    private static void EqualPoint(double[] actual, double x, double y, double z, string name)
    { Check(Near(actual[0], x) && Near(actual[1], y) && Near(actual[2], z), name); }
    private static void EqualIdentity(double[] matrix, string name)
    { Check(matrix.Zip(Identity(), Near).All(x => x), name); }
    private static bool Throws<T>(Action action) where T : Exception
    { try { action(); return false; } catch (T) { return true; } }
    private static List<InstanceNodeTemplate> Nodes(int triangles)
    { return new List<InstanceNodeTemplate> { new InstanceNodeTemplate("geometry-written", "material-written", Identity(), triangles) }; }
    private static void Matrices()
    {
        double[] inverse, product, rs, trs;
        Check(AffineMatrix16.TryInvert(Identity(), out inverse), "identity inverse succeeds");
        EqualIdentity(inverse, "identity inverse is identity");
        double[] translation = Identity(); translation[12] = 10; translation[13] = 20; translation[14] = 30;
        double[] rotation = new double[] { 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
        double[] scale = Identity(); scale[0] = 2; scale[5] = 3; scale[10] = 4;
        Check(AffineMatrix16.TryMultiply(rotation, scale, out rs) && AffineMatrix16.TryMultiply(translation, rs, out trs), "translation rotation and nonuniform scale compose");
        AffineMatrix16.TryMultiply(translation, rs, out trs);
        EqualPoint(Point(trs, 2, 3, 4), 1, 24, 46, "column-major multiplication has independently calculated world coordinates");
        Check(AffineMatrix16.TryInvert(trs, out inverse), "general scaled rotation inverse succeeds");
        EqualPoint(Point(inverse, 1, 24, 46), 2, 3, 4, "inverse recovers known point from translated scaled rotation");
        Check(AffineMatrix16.TryMultiply(inverse, trs, out product), "inverse left product succeeds"); EqualIdentity(product, "inverse left product is identity");
        Check(AffineMatrix16.TryMultiply(trs, inverse, out product), "inverse right product succeeds"); EqualIdentity(product, "inverse right product is identity");
        double[] mirror = Identity(); mirror[0] = -1; mirror[12] = 7;
        Check(AffineMatrix16.IsUsable(mirror) && AffineMatrix16.TryInvert(mirror, out inverse), "mirrored affine transform is supported");
        EqualPoint(Point(mirror, 3, 4, 5), 4, 4, 5, "mirror preserves the specified world transform");
        AffineMatrix16.TryInvert(mirror, out inverse); EqualPoint(Point(inverse, 4, 4, 5), 3, 4, 5, "inverse mirror restores point");
        double[] shear = new double[] { 1, 0, 0, 0, 2, 1, 0, 0, 3, 4, 1, 0, 5, 6, 7, 1 };
        EqualPoint(Point(shear, 2, 3, 4), 25, 25, 11, "independent general affine shear example");
        Check(AffineMatrix16.TryInvert(shear, out inverse), "nonorthogonal shear inverse succeeds");
        EqualPoint(Point(inverse, 25, 25, 11), 2, 3, 4, "general affine inverse does not assume orthogonality");
        double[] singular = Identity(); singular[5] = 0;
        Check(!AffineMatrix16.TryInvert(singular, out inverse) && inverse == null, "singular inverse fails without partial output");
        Check(!AffineMatrix16.TryMultiply(Identity(), singular, out product) && product == null, "multiply rejects singular input");
        double[] nearlySingular = Identity(); nearlySingular[5] = 1e-14;
        Check(!AffineMatrix16.IsUsable(nearlySingular), "ill-conditioned transforms conservatively fall back");
        double[] poorInverse = Identity(); poorInverse[10] = 1e-11;
        Check(!AffineMatrix16.TryInvert(poorInverse, out inverse) && inverse == null, "inverse that fails the common usable-transform contract falls back consistently");
        double[] perspective = Identity(); perspective[3] = 0.1;
        Check(!AffineMatrix16.TryInvert(perspective, out inverse), "perspective matrices are not silently treated as affine");
        double[] invalidW = Identity(); invalidW[15] = 0;
        Check(!AffineMatrix16.IsUsable(invalidW), "invalid homogeneous w rejected");
        double[] nan = Identity(); nan[12] = Double.NaN;
        double[] infinity = Identity(); infinity[0] = Double.PositiveInfinity;
        Check(!AffineMatrix16.IsUsable(nan) && !AffineMatrix16.IsUsable(infinity), "nonfinite linear and translation values rejected");
        Check(!AffineMatrix16.TryInvert(null, out inverse) && !AffineMatrix16.IsUsable(new double[15]), "null and wrong-sized matrices rejected");
        double[] enormous = Identity(); enormous[0] = enormous[5] = enormous[10] = 1e200;
        Check(AffineMatrix16.TryInvert(enormous, out inverse) && inverse[0] == 1e-200, "normalized inversion avoids determinant overflow for uniform large scale");
        Check(!AffineMatrix16.TryMultiply(enormous, enormous, out product) && product == null, "overflowing product fails without partial output");
        double[] tiny = Identity(); tiny[0] = tiny[5] = tiny[10] = 1e-320;
        Check(!AffineMatrix16.TryInvert(tiny, out inverse), "overflowing inverse fails");
        Check(Throws<ArgumentException>(() => new InstanceNodeTemplate("g", "m", nan, 1)), "node refuses unusable relative transform");
    }
    private static void Cache()
    {
        var docA = new FakeDocument(); var alias = new FakeDocument { Native = docA.Native }; var docB = new FakeDocument();
        var keyA = new DocumentCacheKey(docA, "complete-proven-signature");
        var keyAlias = new DocumentCacheKey(alias, "complete-proven-signature");
        var keyB = new DocumentCacheKey(docB, "complete-proven-signature");
        var cache = new InstanceGeometryCache(); InstanceGeometryTemplate template, other;
        Check(cache.MaximumBytes == 64L * 1024 * 1024 && cache.MaximumNodesPerEntry == 4096, "default cache budget is 64 MiB and 4096 nodes per entry");
        Check(!cache.TryGet(keyA, out template) && template == null && cache.Misses == 1, "cache miss returns no stale template");
        var inputMatrix = Identity(); var node = new InstanceNodeTemplate("g", "m", inputMatrix, 7);
        inputMatrix[12] = 900;
        Check(node.RelativeMatrix[12] == 0, "node clones input matrix");
        var exposedMatrix = node.RelativeMatrix; exposedMatrix[12] = 901;
        Check(node.RelativeMatrix[12] == 0, "node matrix getter cannot contaminate retained template");
        var sourceList = new List<InstanceNodeTemplate> { node };
        Check(cache.TryAdd(keyA, sourceList, "final-material-after-traversal"), "complete template is accepted");
        sourceList.Clear();
        Check(cache.TryGet(keyAlias, out template) && template.NodeCount == 1 && cache.EntryCount == 1, "same native document through another wrapper reuses template and owns node list");
        Check(template.FinalMaterialId == "final-material-after-traversal" && template.Nodes[0].MaterialId == "m", "final traversal material is retained separately from last node material");
        Check(template.TriangleCount == 7 && template.Nodes[0].Triangles == 7, "template retains exact triangle count");
        Check(!cache.TryGet(keyB, out other), "different native documents with identical signatures and hash codes stay isolated");
        Check(cache.TryAdd(keyB, Nodes(11), "m2") && cache.TryGet(keyB, out other) && other.TriangleCount == 11, "distinct document gets its own geometry template");
        Check(cache.TryGet(keyA, out template) && template.TriangleCount == 7, "second document cannot overwrite first donor template");
        Check(!cache.TryGet(new DocumentCacheKey(docA, "different-complete-signature"), out other), "one document requires exact caller-proven signature equality");
        long retained = cache.RetainedBytes;
        Check(!cache.TryAdd(keyA, Nodes(99), "wrong-final") && cache.DuplicateAdds == 1, "duplicate insertion does not replace first complete template");
        Check(cache.TryGet(keyA, out template) && template.TriangleCount == 7 && cache.RetainedBytes == retained, "duplicate add does not alter counts or retained budget");
        Check(Throws<NotSupportedException>(() => ((IList<InstanceNodeTemplate>)template.Nodes).Add(node)), "read-only node collection rejects append");
        Check(Throws<NotSupportedException>(() => ((IList<InstanceNodeTemplate>)template.Nodes)[0] = Nodes(5)[0]), "read-only node collection rejects replacement");
        var fields = typeof(InstanceNodeTemplate).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Check(fields.All(field => field.FieldType == typeof(string) || field.FieldType == typeof(int) || field.FieldType == typeof(double[])), "node template stores only IDs triangle count and matrix");
        Check(fields.Where(field => field.FieldType.IsArray).All(field => ((Array)field.GetValue(node)).Length == 16), "template never retains vertex normal or UV arrays");
        Check(!typeof(InstanceGeometryTemplate).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Any(field => field.Name.IndexOf("Component", StringComparison.OrdinalIgnoreCase) >= 0 || field.Name.IndexOf("Source", StringComparison.OrdinalIgnoreCase) >= 0 || field.Name.IndexOf("Property", StringComparison.OrdinalIgnoreCase) >= 0), "geometry template contains no source attributes or component identity");
        Check(Throws<ArgumentOutOfRangeException>(() => new InstanceNodeTemplate("g", "m", Identity(), -1)), "negative or wrapped int triangle count rejected");
        Check(Throws<ArgumentException>(() => new InstanceNodeTemplate("", "m", Identity(), 1)), "missing geometry ID rejected");
        Check(!cache.TryAdd(default(DocumentCacheKey), Nodes(1), "m"), "default document key cannot enter cache");
        Check(!cache.TryAdd(new DocumentCacheKey(docA, ""), Nodes(1), "m"), "empty opaque signature rejected");
        Check(!cache.TryAdd(new DocumentCacheKey(docA, "null"), null, "m"), "missing node list rejected");
        Check(!cache.TryAdd(new DocumentCacheKey(docA, "empty"), new List<InstanceNodeTemplate>(), "m"), "empty traversal is not cached");
        Check(!cache.TryAdd(new DocumentCacheKey(docA, "null-node"), new List<InstanceNodeTemplate> { null }, "m"), "incomplete node record rejected");
        Check(!cache.TryAdd(new DocumentCacheKey(docA, "final"), Nodes(1), null), "missing final material rejected");
        Check(cache.EntryCount == 2 && cache.RetainedBytes == retained, "invalid additions cannot evict valid templates");
        typeof(InstanceGeometryCache).GetField("hits", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(cache, Int64.MaxValue);
        Check(cache.TryGet(keyA, out template) && cache.Hits == Int64.MaxValue, "hit statistics saturate without signed overflow");
        typeof(InstanceGeometryCache).GetField("misses", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(cache, Int64.MaxValue);
        Check(!cache.TryGet(new DocumentCacheKey(docA, "absent"), out template) && cache.Misses == Int64.MaxValue, "miss statistics saturate without signed overflow");
        cache.Clear(); Check(cache.EntryCount == 0 && cache.RetainedBytes == 0, "clear releases all cache-owned entries and estimates");
    }
    private static void Budgets()
    {
        var doc = new FakeDocument(); var a = new DocumentCacheKey(doc, "A"); var b = new DocumentCacheKey(doc, "B"); var c = new DocumentCacheKey(doc, "C");
        InstanceGeometryTemplate template, output;
        var probe = new InstanceGeometryCache(); probe.TryAdd(a, Nodes(1), "m"); probe.TryGet(a, out template);
        long cost = template.EstimatedBytes;
        var exact = new InstanceGeometryCache(cost, 4096);
        Check(exact.TryAdd(a, Nodes(1), "m") && exact.RetainedBytes == cost, "entry exactly at configured budget accepted");
        var shortBudget = new InstanceGeometryCache(cost - 1, 4096);
        Check(!shortBudget.TryAdd(a, Nodes(1), "m") && shortBudget.RetainedBytes == 0, "one byte over budget rejected before cache mutation");
        var cache = new InstanceGeometryCache(cost * 2, 4096);
        Check(cache.TryAdd(a, Nodes(1), "m") && cache.TryAdd(b, Nodes(2), "m"), "two entries fit exact combined budget");
        Check(cache.TryGet(a, out output), "reading old entry updates LRU position");
        Check(cache.TryAdd(c, Nodes(3), "m") && cache.Evictions == 1 && cache.EntryCount == 2, "third entry evicts exactly one oldest entry");
        Check(!cache.TryGet(b, out output) && cache.TryGet(a, out output) && cache.TryGet(c, out output), "LRU preserves recently read and newly added templates");
        Check(cache.RetainedBytes == cost * 2, "LRU subtracts old retained estimate accurately");
        Check(!cache.TryAdd(new DocumentCacheKey(doc, new string('x', 4096)), Nodes(1), "m"), "opaque signature character storage is budgeted");
        Check(!cache.TryAdd(new DocumentCacheKey(doc, "D"), new List<InstanceNodeTemplate> { new InstanceNodeTemplate(new string('g', 4096), "m", Identity(), 1) }, "m"), "geometry ID character storage is budgeted");
        Check(!cache.TryAdd(new DocumentCacheKey(doc, "E"), Nodes(1), new string('m', 4096)), "final material character storage is budgeted");
        Check(cache.Evictions == 1 && cache.EntryCount == 2 && cache.RetainedBytes == cost * 2, "oversized entry never evicts usable cached entries");
        var maximum = new InstanceGeometryCache(); var many = Enumerable.Repeat(Nodes(Int32.MaxValue)[0], 4096).ToList();
        Check(maximum.TryAdd(a, many, "m") && maximum.TryGet(a, out template), "4096-node boundary accepted without vertex payloads");
        maximum.TryGet(a, out template);
        Check(template.TriangleCount == 4096L * Int32.MaxValue && template.TriangleCount > Int32.MaxValue, "triangle aggregation uses checked 64-bit arithmetic");
        many.Add(many[0]); Check(!maximum.TryAdd(b, many, "m") && maximum.EntryCount == 1, "4097-node entry rejected before allocation or eviction");
        Check(maximum.RetainedBytes <= maximum.MaximumBytes, "retained estimate stays within hard cache budget");
        Check(Throws<ArgumentOutOfRangeException>(() => new InstanceGeometryCache(Int64.MaxValue, 4096)), "overflow-sized capacity configuration rejected");
        Check(Throws<ArgumentOutOfRangeException>(() => new InstanceGeometryCache(0, 4096)), "zero cache byte budget rejected");
        Check(Throws<ArgumentOutOfRangeException>(() => new InstanceGeometryCache(1024, 4097)), "node configuration cannot bypass hard entry bound");
    }
    private static int Main(string[] args)
    {
        try
        {
            Matrices(); Cache(); Budgets();
            File.WriteAllText(args[0], Json.Encode(new Dictionary<string, object> { { "schema", "BV.InstanceGeometryCacheFixture/1" }, { "result", "PASS" }, { "checks", checks.Count }, { "cases", checks }, { "nativeRevitApiUsed", false }, { "geometryEquivalenceProvenByThisHelper", false }, { "replayRequiresFreshNodesAndSourceProperties", true } }), new UTF8Encoding(false));
            Console.WriteLine("PASS: " + checks.Count + " instance geometry cache/matrix assertions."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
