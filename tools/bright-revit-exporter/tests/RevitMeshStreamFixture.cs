using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Revit.DB;
using BrightVision.Export;

namespace Autodesk.Revit.Exceptions
{
    public class InvalidOperationException : Exception { }
    public class InvalidObjectException : Exception { }
    public class ArgumentException : Exception { }
}
namespace Autodesk.Revit.DB
{
    public enum DistributionOfNormals { AtEachPoint, OnEachFacet, OnePerFace }
    public sealed class XYZ
    {
        private readonly double x, y, z; public int Reads;
        public XYZ(double x, double y, double z) { this.x = x; this.y = y; this.z = z; }
        public double X { get { Reads++; return x; } } public double Y { get { Reads++; return y; } } public double Z { get { Reads++; return z; } }
    }
    public sealed class UV
    {
        private readonly double u, v; public int Reads;
        public UV(double u, double v) { this.u = u; this.v = v; }
        public double U { get { Reads++; return u; } } public double V { get { Reads++; return v; } }
    }
    public sealed class PolymeshFacet
    {
        private readonly int a, b, c; public int Reads;
        public PolymeshFacet(int a, int b, int c) { this.a = a; this.b = b; this.c = c; }
        public int V1 { get { Reads++; return a; } } public int V2 { get { Reads++; return b; } } public int V3 { get { Reads++; return c; } }
    }
    internal sealed class RepeatedList<T> : IList<T>
    {
        private readonly T item; private readonly int count;
        internal RepeatedList(T item, int count) { this.item = item; this.count = count; }
        public int Count { get { return count; } } public bool IsReadOnly { get { return true; } }
        public T this[int index] { get { if (index < 0 || index >= count) throw new IndexOutOfRangeException(); return item; } set { throw new NotSupportedException(); } }
        public IEnumerator<T> GetEnumerator() { for (int i = 0; i < count; i++) yield return item; }
        IEnumerator IEnumerable.GetEnumerator() { return GetEnumerator(); }
        public int IndexOf(T value) { throw new NotSupportedException(); } public bool Contains(T value) { throw new NotSupportedException(); }
        public void CopyTo(T[] values, int at) { for (int i = 0; i < count; i++) values[at + i] = item; }
        public void Add(T value) { throw new NotSupportedException(); } public void Clear() { throw new NotSupportedException(); }
        public void Insert(int at, T value) { throw new NotSupportedException(); } public bool Remove(T value) { throw new NotSupportedException(); } public void RemoveAt(int at) { throw new NotSupportedException(); }
    }
    public sealed class PolymeshTopology
    {
        public IList<XYZ> Points, Normals; public IList<UV> Uvs; public IList<PolymeshFacet> Facets;
        public int PointCollections, NormalCollections, UvCollections, FacetCollections;
        public int NumberOfPoints { get { return Points.Count; } } public int NumberOfNormals { get { return Normals.Count; } }
        public int NumberOfUVs { get { return Uvs.Count; } } public int NumberOfFacets { get { return Facets.Count; } }
        public DistributionOfNormals DistributionOfNormals { get; set; }
        public IList<XYZ> GetPoints() { PointCollections++; return Points; } public IList<XYZ> GetNormals() { NormalCollections++; return Normals; }
        public IList<UV> GetUVs() { UvCollections++; return Uvs; } public IList<PolymeshFacet> GetFacets() { FacetCollections++; return Facets; }
    }
    public sealed class Face { }
    public sealed class FaceNode
    {
        public Face Face = new Face(); public bool Throw, InvalidObject; public int Reads;
        public Face GetFace() { Reads++; if (InvalidObject) throw new Autodesk.Revit.Exceptions.InvalidObjectException(); if (Throw) throw new Autodesk.Revit.Exceptions.InvalidOperationException(); return Face; }
    }
}
namespace BrightVision.Export
{
    internal sealed class NativeFaceMeshTimings
    {
        internal long TriangulateCalls, TriangulateTicks, NormalProjectionLoops, NormalProjectionTicks;
        internal long PlanarNormalFaces, ProjectedNormalVertices;
    }
    internal sealed class OptimizedFaceMesh
    {
        internal readonly double[] Positions = { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
        internal readonly double[] Normals = { 0, 0, 1, 0, 0, 1, 0, 0, 1 };
        internal readonly double[] Uv = new double[6]; internal readonly int[] Indices = { 0, 1, 2 };
        internal OptimizedFaceMesh() { }
        internal OptimizedFaceMesh(double[] p, double[] n, double[] uv, int[] indices)
        { Positions = p; Normals = n; Uv = uv; Indices = indices; }
    }
    internal static class NativeFaceMeshOptimizer
    {
        internal static bool Accept; internal static int Calls, Raw; internal static double[] Bounds; internal static double? Lod;
        internal static string Rejection = "controlled-rejection";
        internal static bool TryCreate(Face face, int raw, double[] bounds, double? lod, out OptimizedFaceMesh result, out string reason, NativeFaceMeshTimings timings)
        { Calls++; Raw = raw; Bounds = (double[])bounds.Clone(); Lod = lod; if (timings != null) { timings.TriangulateCalls++; timings.TriangulateTicks += 10; if (Accept) { timings.NormalProjectionLoops++; timings.NormalProjectionTicks += 20; } } result = Accept ? new OptimizedFaceMesh() : null; reason = Accept ? null : Rejection; return Accept; }
        internal static void Reset(bool accept) { Accept = accept; Calls = 0; Raw = 0; Bounds = null; Lod = null; Rejection = "controlled-rejection"; }
    }
}
internal static class RevitMeshStreamFixture
{
    private static readonly List<object> checks = new List<object>();
    // 修改前后的同一替身驱动重放此轨迹：包含每次输出的完整数组位模式、顺序、
    // 材质、法线分布，以及材质/贴图回调顺序；不把运行耗时放入可比内容。
    private static readonly List<object> geometryTrace = new List<object>();
    private static string Hash(Array values, int width)
    {
        var bytes = new byte[checked(values.Length * width)]; Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }
    private static void Check(bool value, string name) { if (!value) throw new InvalidOperationException(name); checks.Add(new Dictionary<string, object> { { "name", name }, { "result", "PASS" } }); }
    private static bool Throws<T>(Action action) where T : Exception { try { action(); return false; } catch (T) { return true; } }
    private static PolymeshTopology Mesh(int triangles, double x)
    {
        return new PolymeshTopology { Points = new[] { new XYZ(x, 0, 0), new XYZ(x + 1, 0, 0), new XYZ(x, 1, 0) },
            Normals = new[] { new XYZ(0, 0, 1), new XYZ(0, 0, 1), new XYZ(0, 0, 1) }, Uvs = new[] { new UV(-0.0, 0), new UV(1, 0), new UV(0, 1) },
            Facets = new RepeatedList<PolymeshFacet>(new PolymeshFacet(0, 1, 2), triangles), DistributionOfNormals = DistributionOfNormals.AtEachPoint };
    }
    private sealed class Emission { internal int Triangles, Raw; internal double X; internal string Material; internal bool Optimized; }
    private sealed class Harness
    {
        internal string Material = "A"; internal bool Textured, ThrowEmit; internal int NativeCalls; internal readonly List<Emission> Emissions = new List<Emission>();
        internal RevitMeshStream Stream;
        internal Harness(bool optimize, int? lod, Func<Face, string> identity = null, bool directRaw = false)
        {
            geometryTrace.Add(new object[] { "stream", optimize, lod, directRaw });
            Stream = new RevitMeshStream(optimize, lod, () => { geometryTrace.Add(new object[] { "material", Material }); return Material; }, material => { geometryTrace.Add(new object[] { "texture", material, Textured }); return Textured; },
                (data, material) => { if (ThrowEmit) throw new IOException("test output failure"); geometryTrace.Add(new object[] { "emit", material, data.RawTriangleCount, data.Optimized, (int)data.NormalDistribution, Hash(data.Positions, 8), Hash(data.Normals, 8), Hash(data.Uv, 8), Hash(data.Indices, 4) }); Emissions.Add(new Emission { Triangles = data.TriangleCount, Raw = data.RawTriangleCount, X = data.Positions[0], Material = material, Optimized = data.Optimized }); },
                mesh => { NativeCalls++; if (ThrowEmit) throw new IOException("test native output failure"); geometryTrace.Add(new object[] { "native", mesh.NumberOfPoints, mesh.NumberOfNormals, mesh.NumberOfUVs, mesh.NumberOfFacets, (int)mesh.DistributionOfNormals }); }, identity, directRaw);
        }
    }
    private static void Copy()
    {
        var mesh = Mesh(64, 5); ExportMeshData data;
        Check(ExportMeshData.TryCopy(mesh, RevitMeshStream.MaximumFaceBytes, out data), "bounded native mesh copies to flat arrays");
        Check(mesh.PointCollections == 1 && mesh.NormalCollections == 1 && mesh.UvCollections == 1 && mesh.FacetCollections == 1, "each native collection is requested once");
        Check(mesh.Points.All(p => p.Reads == 3) && mesh.Normals.All(p => p.Reads == 3) && mesh.Uvs.All(p => p.Reads == 2), "coordinates normals and UV getters are read once rather than per triangle corner");
        Check(mesh.Facets[0].Reads == 64 * 3, "each triangle index is copied once");
        Check(data.Positions.SequenceEqual(new double[] { 5, 0, 0, 6, 0, 0, 5, 1, 0 }) && data.Indices.Length == 192, "copy preserves native feet and corner order");
        Check(data.TriangleCount == 64 && data.RawTriangleCount == 64 && !data.Optimized && data.NormalDistribution == DistributionOfNormals.AtEachPoint, "copy preserves counts and normal distribution");
        Check(BitConverter.DoubleToInt64Bits(data.Uv[0]) == BitConverter.DoubleToInt64Bits(-0.0), "raw UV signed zero is preserved");
        var facetNormals = Mesh(4, 0); facetNormals.Normals = new RepeatedList<XYZ>(new XYZ(0, 1, 0), 4); facetNormals.DistributionOfNormals = DistributionOfNormals.OnEachFacet;
        Check(ExportMeshData.TryCopy(facetNormals, 10000, out data) && data.Normals.Length == 12 && data.NormalDistribution == DistributionOfNormals.OnEachFacet, "facet-normal topology is preserved without expansion");
        var noUv = Mesh(2, 0); noUv.Uvs = new UV[0]; noUv.Normals = new[] { new XYZ(0, 0, 1) }; noUv.DistributionOfNormals = DistributionOfNormals.OnePerFace;
        Check(ExportMeshData.TryCopy(noUv, 10000, out data) && data.Uv.Length == 0 && data.Normals.Length == 3, "missing UV and one-normal topology are preserved");
        long exact = data.EstimatedBytes; var boundary = noUv;
        Check(ExportMeshData.TryCopy(boundary, exact, out data), "copy exact byte boundary accepted");
        int reads = boundary.PointCollections;
        Check(!ExportMeshData.TryCopy(boundary, exact - 1, out data) && data == null && boundary.PointCollections == reads, "one byte over budget returns before native collection allocation");
        var huge = Mesh(3000000, 0);
        Check(!ExportMeshData.TryCopy(huge, RevitMeshStream.MaximumFaceBytes, out data) && huge.FacetCollections == 0, "oversized topology is rejected from counts without reading facets");
        var invalid = Mesh(1, 0); invalid.Facets = new[] { new PolymeshFacet(0, 1, 3) };
        Check(Throws<InvalidDataException>(() => ExportMeshData.TryCopy(invalid, 10000, out data)), "invalid source index is not hidden by optimization");
        var nonfinite = Mesh(1, 0); nonfinite.Points = new[] { new XYZ(Double.NaN, 0, 0), new XYZ(1, 0, 0), new XYZ(0, 1, 0) };
        Check(Throws<InvalidDataException>(() => ExportMeshData.TryCopy(nonfinite, 10000, out data)), "nonfinite raw source cannot become a plausible optimized mesh");
    }
    private static void Flow()
    {
        NativeFaceMeshOptimizer.Reset(true); var face = new FaceNode(); var h = new Harness(true, null);
        h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0));
        Check(h.Emissions.Count == 0 && h.Stream.BufferedMeshes == 1, "eligible raw mesh is deferred only until face end");
        h.Stream.OnFaceEnd(face);
        Check(NativeFaceMeshOptimizer.Calls == 1 && NativeFaceMeshOptimizer.Raw == 64 && !NativeFaceMeshOptimizer.Lod.HasValue, "null LOD reaches optimizer as native default request");
        Check(h.Emissions.Count == 1 && h.Emissions[0].Optimized && h.Emissions[0].Raw == 64 && h.Emissions[0].Triangles == 1, "accepted replacement emitted once with original triangle count");
        Check(h.Stream.RawTriangles == 64 && h.Stream.OutputTriangles == 1 && h.Stream.OptimizedFaces == 1 && h.Stream.FallbackFaces == 0, "optimized stream reports real raw/output counts");
        Check(h.Stream.BufferedBytes == 0 && h.Stream.BufferedMeshes == 0, "face end releases pending raw arrays");
        foreach (int lod in new[] { 1, 8, 15 })
        {
            NativeFaceMeshOptimizer.Reset(true); var level = new Harness(true, lod); level.Stream.OnFaceBegin(face); level.Stream.OnPolymesh(Mesh(64, 0)); level.Stream.OnFaceEnd(face);
            Check(NativeFaceMeshOptimizer.Lod == (lod - 1) / 14.0, "LOD maps explicitly from 1..15 to 0..1: " + lod);
        }
        Check(Throws<ArgumentOutOfRangeException>(() => new Harness(true, 0)) && Throws<ArgumentOutOfRangeException>(() => new Harness(true, 16)), "out-of-range LOD rejected");
        NativeFaceMeshOptimizer.Reset(false); h = new Harness(true, null); h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnPolymesh(Mesh(3, 5)); h.Stream.OnFaceEnd(face);
        Check(h.Emissions.Count == 2 && h.Emissions[0].X == 0 && h.Emissions[1].X == 5 && h.Emissions.All(e => !e.Optimized), "optimizer rejection emits every raw mesh in original order");
        Check(NativeFaceMeshOptimizer.Raw == 67 && NativeFaceMeshOptimizer.Bounds.SequenceEqual(new double[] { 0, 0, 0, 6, 1, 0 }), "face bounds aggregate all raw points in feet");
        Check(h.Stream.RawTriangles == 67 && h.Stream.OutputTriangles == 67 && h.Stream.FallbackFaces == 1, "fallback preserves every original triangle");
        NativeFaceMeshOptimizer.Reset(true); h = new Harness(true, null); h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Material = "B"; h.Stream.OnPolymesh(Mesh(64, 5)); h.Stream.OnFaceEnd(face);
        Check(NativeFaceMeshOptimizer.Calls == 0 && h.Emissions.Select(e => e.Material).SequenceEqual(new[] { "A", "B" }), "material conflict immediately emits all raw meshes with captured material IDs");
        NativeFaceMeshOptimizer.Reset(true); h = new Harness(true, null); h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Material = "B"; h.Stream.OnFaceEnd(face);
        Check(NativeFaceMeshOptimizer.Calls == 0 && h.Emissions[0].Material == "A", "material changed after final mesh cannot retag or optimize buffered data");
        NativeFaceMeshOptimizer.Reset(true); h = new Harness(true, null) { Textured = true }; h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(face);
        Check(NativeFaceMeshOptimizer.Calls == 0 && h.Emissions.Count == 1 && !h.Emissions[0].Optimized && h.Stream.MaxBufferedBytes == 0, "textured faces keep original normals and UV path without buffering");
        NativeFaceMeshOptimizer.Reset(true); h = new Harness(true, null); h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Textured = true; h.Stream.OnFaceEnd(face);
        Check(NativeFaceMeshOptimizer.Calls == 0 && !h.Emissions[0].Optimized, "late texture discovery falls back to the complete raw mesh");
        NativeFaceMeshOptimizer.Reset(true); h = new Harness(true, null); h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(63, 0)); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(face);
        Check(NativeFaceMeshOptimizer.Calls == 0 && h.Emissions.Count == 2 && h.Stream.OutputTriangles == 127, "small first mesh prevents partial-face replacement later");
        NativeFaceMeshOptimizer.Reset(true); h = new Harness(true, null); h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.Flush(); h.Material = "after-transform"; h.Stream.OnFaceEnd(face); h.Stream.Flush();
        Check(NativeFaceMeshOptimizer.Calls == 0 && h.Emissions.Count == 1 && h.Emissions[0].Material == "A" && h.Stream.FallbackFaces == 1, "context Flush emits old raw data once and invalidates later face end");
        NativeFaceMeshOptimizer.Reset(true); h = new Harness(true, null); h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceBegin(new FaceNode());
        Check(h.Emissions.Count == 1 && h.Stream.FallbackFaces == 1, "new face begin cannot discard an unfinished prior face"); h.Stream.Flush();
        NativeFaceMeshOptimizer.Reset(true); h = new Harness(true, null); var unavailable = new FaceNode { Throw = true }; h.Stream.OnFaceBegin(unavailable); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(unavailable);
        Check(NativeFaceMeshOptimizer.Calls == 0 && h.Stream.OutputTriangles == 64, "unavailable native face keeps raw output");
        NativeFaceMeshOptimizer.Reset(true); h = new Harness(true, null); var expired = new FaceNode(); h.Stream.OnFaceBegin(expired); h.Stream.OnPolymesh(Mesh(64, 0)); expired.InvalidObject = true; h.Stream.OnFaceEnd(expired);
        Check(NativeFaceMeshOptimizer.Calls == 0 && h.Stream.OutputTriangles == 64 && !h.Emissions[0].Optimized, "face wrapper becoming unavailable by end still emits complete retained raw data");
        h = new Harness(false, null); var disabledFace = new FaceNode(); h.Stream.OnFaceBegin(disabledFace); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(disabledFace);
        Check(disabledFace.Reads == 0 && !h.Emissions[0].Optimized, "disabled optimization does not request native faces");
        h = new Harness(true, null); h.Stream.OnPolymesh(Mesh(5, 0)); h.Stream.Flush(); Check(h.Stream.OutputTriangles == 5 && h.Stream.FallbackFaces == 0, "polymesh outside face callbacks still emits complete raw stream");
    }
    private static void BudgetAndFailures()
    {
        NativeFaceMeshOptimizer.Reset(true); var face = new FaceNode(); var h = new Harness(true, null);
        var large = Mesh(1400000, 0); h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(large); long first = h.Stream.BufferedBytes; h.Stream.OnPolymesh(large); h.Stream.OnFaceEnd(face);
        Check(first > RevitMeshStream.MaximumFaceBytes / 2 && h.Stream.MaxBufferedBytes == first && h.Stream.MaxBufferedBytes <= RevitMeshStream.MaximumFaceBytes, "aggregate raw-face retention never exceeds 32 MiB");
        Check(h.Emissions.Count == 2 && h.Emissions.All(e => e.Triangles == 1400000 && !e.Optimized) && h.Stream.OutputTriangles == 2800000, "aggregate budget fallback preserves both large raw meshes");
        Check(large.PointCollections == 2 && large.FacetCollections == 2 && NativeFaceMeshOptimizer.Calls == 0, "failed remaining-budget probe reads no extra native collections");
        h = new Harness(true, null); var huge = Mesh(3000000, 0); h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnPolymesh(huge); h.Stream.OnFaceEnd(face);
        Check(huge.PointCollections == 0 && huge.FacetCollections == 0 && h.NativeCalls == 1, "oversized single mesh emits through immediate native fallback without copying");
        Check(h.Emissions.Count == 1 && h.Emissions[0].Triangles == 64 && h.Stream.OutputTriangles == 3000064 && h.Stream.RawTriangles == 3000064, "buffered raw data is emitted before oversized native callback with full counts");
        Check(h.Stream.BufferedBytes == 0 && h.Stream.FallbackFaces == 1, "oversized fallback leaves no pending face data");
        var fields = typeof(RevitMeshStream).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Check(fields.All(field => field.FieldType != typeof(Face) && field.FieldType != typeof(FaceNode) && field.FieldType != typeof(PolymeshTopology)), "adapter fields do not retain native face or polymesh wrappers");
        h = new Harness(true, null); h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.ThrowEmit = true;
        Check(Throws<IOException>(() => h.Stream.Flush()), "output exception propagates to the transaction guard");
        h.ThrowEmit = false; Check(Throws<InvalidOperationException>(() => h.Stream.Flush()) && h.Emissions.Count == 0, "failed output stream cannot resume or duplicate partial output");
        h = new Harness(true, null) { ThrowEmit = true };
        Check(Throws<IOException>(() => h.Stream.OnPolymesh(huge)), "native fallback output exception also propagates");
        h.ThrowEmit = false; Check(Throws<InvalidOperationException>(() => h.Stream.OnPolymesh(Mesh(1, 0))), "native output failure makes subsequent callbacks fail closed");
    }
    private static void Telemetry()
    {
        NativeFaceMeshOptimizer.Reset(false); NativeFaceMeshOptimizer.Rejection = "coordinate-bounds-mismatch";
        var face = new FaceNode(); var h = new Harness(true, null);
        h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(face);
        var first = h.Stream.PerformanceFields();
        var reasons = (Dictionary<string, object>)first["nativeRejections"];
        Check((long)first["copyAttempts"] == 1 && (long)first["faceOptimizationAttempts"] == 1 && (long)first["nativeTriangulateCalls"] == 1, "copy/native attempt counters match actual bounded callbacks");
        Check((long)reasons["coordinate-bounds-mismatch"] == 1 && (long)first["normalProjectionLoops"] == 0, "bounds mismatch remains an explicit rejection without fabricated normal work");
        Check(h.Stream.OutputTriangles == 64 && h.Emissions.Count == 1 && !h.Emissions[0].Optimized, "measuring a native rejection retains exact raw output");
        NativeFaceMeshOptimizer.Reset(true);
        h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(face);
        var second = h.Stream.PerformanceFields();
        Check((long)first["copyAttempts"] == 1 && (long)second["copyAttempts"] == 2 && (long)second["normalProjectionLoops"] == 1, "detached telemetry snapshot does not mutate with later callbacks");
        Check((double)second["copyMilliseconds"] >= 0 && (double)second["faceOptimizationMilliseconds"] >= 0 && Json.Encode(second).Contains("\"coordinate-bounds-mismatch\":1"), "timing fields and rejection map serialize with production JSON encoder");
        NativeFaceMeshOptimizer.Reset(false);
        for (int i = 0; i < 70; i++) { NativeFaceMeshOptimizer.Rejection = "synthetic-" + i; h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(face); }
        var bounded = (Dictionary<string, object>)h.Stream.PerformanceFields()["nativeRejections"];
        Check(bounded.Count <= 65 && bounded.ContainsKey("other-native-rejection") && bounded.Values.Sum(v => (long)v) == 71, "unexpected rejection names remain bounded without losing rejected attempt count");
        h = new Harness(false, null); var huge = Mesh(3000000, 0); h.Stream.OnPolymesh(huge);
        var capacity = h.Stream.PerformanceFields();
        Check((long)capacity["copyAttempts"] == 2 && (long)capacity["copyCapacityRejections"] == 2 && h.NativeCalls == 1 && huge.FacetCollections == 0, "capacity attempts are measured without allocating an oversized mesh");
    }
    private static void SinglePassCacheAndDirectRaw()
    {
        NativeFaceMeshOptimizer.Reset(true); string identity = "document-A|view-A|FULL-face-reference";
        var face = new FaceNode(); var h = new Harness(true, null, f => identity);
        for (int i = 0; i < 2; i++) { h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(face); }
        var cache = (Dictionary<string, object>)h.Stream.PerformanceFields()["faceResultCache"];
        Check(NativeFaceMeshOptimizer.Calls == 1 && h.Emissions.Count == 2 && h.Stream.OutputTriangles == 2
            && (long)cache["hits"] == 1, "exact native face and original stream reuse reconstruction while emitting both placements");
        identity = "document-B|view-A|FULL-face-reference";
        h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(face);
        Check(NativeFaceMeshOptimizer.Calls == 2, "same reference in another document does not share reconstruction");
        h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 10)); h.Stream.OnFaceEnd(face);
        Check(NativeFaceMeshOptimizer.Calls == 3, "different original positions cannot reuse a cached full face");
        h.Material = "B"; h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 10)); h.Stream.OnFaceEnd(face);
        Check(NativeFaceMeshOptimizer.Calls == 4, "material participates in the exact reconstruction fingerprint");
        var changed = Mesh(64, 10); changed.Uvs[0] = new UV(0, 0);
        h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(changed); h.Stream.OnFaceEnd(face);
        Check(NativeFaceMeshOptimizer.Calls == 5, "signed-zero UV difference is preserved by fingerprint");
        var small = Mesh(2, 0); h = new Harness(true, null, null, true);
        h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(small); h.Stream.OnFaceEnd(face);
        Check(h.NativeCalls == 1 && small.PointCollections == 0 && small.FacetCollections == 0
            && h.Stream.OutputTriangles == 2 && h.Stream.FallbackFaces == 1,
            "small raw face uses the direct writer without flat-array copying");
        h = new Harness(true, null, null, true); var large = Mesh(64, 0);
        h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(large); h.Stream.OnFaceEnd(face);
        Check(h.NativeCalls == 0 && large.PointCollections == 1 && h.Emissions.Count == 1 && h.Emissions[0].Optimized,
            "direct raw route still keeps complete buffering for eligible face optimization");
        h = new Harness(false, null, null, true) { ThrowEmit = true };
        Check(Throws<IOException>(() => h.Stream.OnPolymesh(Mesh(2, 0)))
            && Throws<InvalidOperationException>(() => h.Stream.Flush()), "direct writer failure cannot resume partial output");
    }
    private static Dictionary<string, object> Reasons(Harness h)
    { return (Dictionary<string, object>)h.Stream.PerformanceFields()["faceFallbackReasons"]; }
    private static void Reason(Harness h, string expected, string name)
    {
        var reasons = Reasons(h);
        Check(reasons.Count == 1 && reasons.ContainsKey(expected) && (long)reasons[expected] == 1
            && reasons.Values.Sum(v => (long)v) == h.Stream.FallbackFaces, name);
    }
    private static void OuterFallbackReasons()
    {
        var face = new FaceNode(); NativeFaceMeshOptimizer.Reset(true);
        foreach (bool direct in new[] { false, true })
        {
            var h = new Harness(false, null, null, direct); h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnPolymesh(Mesh(4, 1)); h.Stream.OnFaceEnd(face);
            Reason(h, "optimization-disabled", "disabled face counted once across meshes/direct=" + direct);
            h = new Harness(true, null, null, direct); h.Stream.OnFaceBegin(null); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(null);
            Reason(h, "face-unavailable-at-begin", "missing Face at begin/direct=" + direct);
            h = new Harness(true, null, null, direct) { Textured = true }; h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(63, 0)); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(face); h.Stream.Flush();
            Reason(h, "minimum-triangle-count", "first blocking triangle threshold survives later texture and repeated flush/direct=" + direct);
            h = new Harness(true, null, null, direct) { Textured = true }; h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(face);
            Reason(h, "texture-protection", "texture blocks at mesh/direct=" + direct);
            h = new Harness(true, null, null, direct); h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Material = "B"; h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(face);
            Reason(h, "mixed-materials", "mixed material gate/direct=" + direct);
            h = new Harness(true, null, null, direct); h.Stream.OnFaceBegin(face); h.Stream.OnPolymesh(Mesh(64, 0)); h.Textured = true; h.Material = "B"; h.Stream.OnPolymesh(Mesh(64, 0)); h.Stream.OnFaceEnd(face);
            Reason(h, "texture-protection", "texture gate precedes material conflict/direct=" + direct);
            h = new Harness(true, null, null, direct); h.Stream.OnPolymesh(Mesh(5, 0)); h.Stream.OnPolymesh(Mesh(0, 0)); h.Stream.Flush();
            var outside = h.Stream.PerformanceFields();
            Check(Reasons(h).Count == 0 && h.Stream.FallbackFaces == 0 && (long)outside["outsideFacePolymeshes"] == 1 && (long)outside["outsideFaceTriangles"] == 5, "outside-face mesh and zero triangles use separate accounting/direct=" + direct);
        }
        var end = new Harness(true, null); end.Stream.OnFaceBegin(face); end.Stream.OnPolymesh(Mesh(64, 0)); end.Stream.OnFaceEnd(null);
        Reason(end, "face-unavailable-at-end", "missing Face at end differs from missing begin");
        end = new Harness(true, null); end.Stream.OnFaceBegin(face); end.Stream.OnPolymesh(Mesh(64, 0)); end.Material = "B"; end.Textured = true; end.Stream.OnFaceEnd(face);
        Reason(end, "material-changed-at-end", "end material gate precedes texture gate");
        end = new Harness(true, null); end.Stream.OnFaceBegin(face); end.Stream.OnPolymesh(Mesh(64, 0)); end.Textured = true; end.Stream.OnFaceEnd(face);
        Reason(end, "texture-protection-at-end", "late texture classified separately");
        var flush = new Harness(true, null); flush.Stream.OnFaceBegin(face); flush.Stream.OnPolymesh(Mesh(64, 0)); flush.Stream.OnFaceBegin(face); flush.Stream.Flush(); flush.Stream.OnFaceEnd(face);
        Reason(flush, "context-flush", "unfinished prior face counted once while new empty face excluded");
        var budget = new Harness(true, null); budget.Stream.OnFaceBegin(face); budget.Stream.OnPolymesh(Mesh(1400000, 0)); budget.Stream.OnPolymesh(Mesh(1400000, 0)); budget.Stream.OnFaceEnd(face);
        Reason(budget, "face-buffer-capacity", "aggregate budget classified after successful full-budget copy");
        budget = new Harness(true, null); budget.Stream.OnFaceBegin(face); budget.Stream.OnPolymesh(Mesh(64, 0)); budget.Stream.OnPolymesh(Mesh(3000000, 0)); budget.Stream.OnFaceEnd(face);
        Reason(budget, "mesh-copy-capacity", "oversized mesh is not double counted as aggregate capacity");
        var empty = new Harness(true, null); empty.Stream.OnFaceBegin(null); empty.Stream.OnPolymesh(Mesh(0, 0)); empty.Stream.OnFaceEnd(null);
        Check(Reasons(empty).Count == 0 && empty.Stream.FallbackFaces == 0, "empty unavailable face excluded from completed fallback counts");
        var pending = new Harness(true, null) { Textured = true }; pending.Stream.OnFaceBegin(face); pending.Stream.OnPolymesh(Mesh(64, 0)); var before = Reasons(pending);
        Check(before.Count == 0, "pending face is not prematurely counted"); pending.Stream.OnFaceEnd(face);
        Check(before.Count == 0 && Reasons(pending).Count == 1, "fallback snapshot is detached");
        var failed = new Harness(true, null); failed.Stream.OnFaceBegin(face); failed.Stream.OnPolymesh(Mesh(64, 0)); failed.ThrowEmit = true;
        Check(Throws<IOException>(() => failed.Stream.Flush()) && Reasons(failed).Count == 0 && failed.Stream.FallbackFaces == 0, "failed emission creates no completed fallback face");
        NativeFaceMeshOptimizer.Reset(false); var native = new Harness(true, null); native.Stream.OnFaceBegin(face); native.Stream.OnPolymesh(Mesh(64, 0)); native.Stream.OnFaceEnd(face);
        Reason(native, "native-reconstruction-rejected", "native reason nested under one outer fallback face");
        Check(((Dictionary<string, object>)native.Stream.PerformanceFields()["nativeRejections"]).Values.Sum(v => (long)v) == 1, "native rejection details preserved without duplicate native attempts");
        native.Textured = true; native.Stream.OnFaceBegin(face); native.Stream.OnPolymesh(Mesh(64, 0)); native.Stream.OnFaceEnd(face); native.Textured = false;
        for (int i = 0; i < 2; i++) { native.Stream.OnFaceBegin(face); native.Stream.OnPolymesh(Mesh(63, 0)); native.Stream.OnFaceEnd(face); }
        NativeFaceMeshOptimizer.Reset(true); native.Stream.OnFaceBegin(face); native.Stream.OnPolymesh(Mesh(64, 0)); native.Stream.OnFaceEnd(face); native.Stream.Flush();
        var accumulated = Reasons(native);
        Check(accumulated.Count == 3 && (long)accumulated["minimum-triangle-count"] == 2 && accumulated.Values.Sum(v => (long)v) == 4
            && native.Stream.FallbackFaces == 4 && native.Stream.OptimizedFaces == 1, "mixed repeated reasons sum to all and only completed fallback faces");
        NativeFaceMeshOptimizer.Reset(true); var cache = new Harness(true, null, f => null); cache.Stream.OnFaceBegin(face); cache.Stream.OnPolymesh(Mesh(64, 0)); cache.Stream.OnFaceEnd(face);
        Check(Reasons(cache).Count == 0 && cache.Stream.OptimizedFaces == 1, "unavailable cache identity is not a geometry fallback");
    }
    private static int Main(string[] args)
    {
        try
        {
            bool telemetryOnly = args.Length > 1 && args[1] == "--telemetry-only";
            if (telemetryOnly) Telemetry();
            else { Copy(); Flow(); BudgetAndFailures(); Telemetry(); SinglePassCacheAndDirectRaw(); }
            string geometryFingerprint = Hash(Encoding.UTF8.GetBytes(Json.Encode(geometryTrace)), 1); int traceEvents = geometryTrace.Count;
            if (!telemetryOnly && !(args.Length > 1 && args[1] == "--geometry-only")) OuterFallbackReasons();
            File.WriteAllText(args[0], Json.Encode(new Dictionary<string, object> { { "schema", "BV.RevitMeshStreamFixture/1" }, { "result", "PASS" }, { "checks", checks.Count }, { "cases", checks }, { "geometryTraceSha256", geometryFingerprint }, { "geometryTraceEvents", traceEvents }, { "nativeHostExecuted", false }, { "apiAndOptimizerSubstitutesUsed", true }, { "maximumFaceBytes", RevitMeshStream.MaximumFaceBytes } }), new UTF8Encoding(false));
            Console.WriteLine("PASS: " + checks.Count + " mesh stream/copy assertions."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
