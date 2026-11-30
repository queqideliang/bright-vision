// Values-only API doubles, derived from the reviewed planner trace. Never included in a production build.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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
        internal static bool TryCreate(Face face, int raw, double[] bounds, double? lod, out OptimizedFaceMesh result, out string reason, NativeFaceMeshTimings timings)
        { Calls++; Raw = raw; Bounds = (double[])bounds.Clone(); Lod = lod; result = Accept ? new OptimizedFaceMesh() : null; reason = Accept ? null : "controlled-rejection"; return Accept; }
        internal static void Reset(bool accept) { Accept = accept; Calls = 0; Raw = 0; Bounds = null; Lod = null; }
    }
}

namespace Autodesk.Revit.DB
{
    public enum RenderNodeAction { Proceed, Skip }
    public interface IExportContext
    {
        bool Start(); void Finish(); bool IsCanceled(); RenderNodeAction OnViewBegin(ViewNode node); void OnViewEnd(ElementId id);
        RenderNodeAction OnElementBegin(ElementId id); void OnElementEnd(ElementId id);
        RenderNodeAction OnInstanceBegin(InstanceNode node); void OnInstanceEnd(InstanceNode node);
        RenderNodeAction OnLinkBegin(LinkNode node); void OnLinkEnd(LinkNode node);
        RenderNodeAction OnFaceBegin(FaceNode node); void OnFaceEnd(FaceNode node); void OnMaterial(MaterialNode node);
        void OnPolymesh(PolymeshTopology mesh); void OnRPC(RPCNode node); void OnLight(LightNode node);
    }
    public sealed class ElementId { public int IntegerValue; public ElementId(int value) { IntegerValue = value; } }
    public class Element { public string UniqueId; public ElementId Id; public Element(int id, string uid) { Id = new ElementId(id); UniqueId = uid; } }
    public sealed class ImportInstance : Element { public ImportInstance(int id, string uid) : base(id, uid) { } }
    public sealed class Document
    {
        public object Native = new object(); public readonly Dictionary<int, Element> Elements = new Dictionary<int, Element>();
        public Element GetElement(ElementId id) { Element value; return Elements.TryGetValue(id.IntegerValue, out value) ? value : null; }
        public override bool Equals(object other) { var value = other as Document; return value != null && Object.ReferenceEquals(Native, value.Native); }
        public override int GetHashCode() { return 7; }
    }
    public sealed class View3D { }
    public sealed class ViewNode { public int LevelOfDetail { get; set; } }
    public sealed class MaterialNode { public string Name; public MaterialNode(string name) { Name = name; } }
    public sealed class RPCNode { } public sealed class LightNode { }
    public sealed class Transform
    {
        private readonly double[] m;
        public Transform(double[] values) { m = (double[])values.Clone(); }
        public static Transform Identity { get { return new Transform(new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }); } }
        public static Transform Translate(double x, double y, double z) { return new Transform(new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, x, y, z, 1 }); }
        public static Transform Rotate() { return new Transform(new double[] { 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }); }
        public XYZ BasisX { get { return new XYZ(m[0], m[1], m[2]); } } public XYZ BasisY { get { return new XYZ(m[4], m[5], m[6]); } }
        public XYZ BasisZ { get { return new XYZ(m[8], m[9], m[10]); } } public XYZ Origin { get { return new XYZ(m[12], m[13], m[14]); } }
        public Transform Multiply(Transform right)
        {
            var output = new double[16]; for (int c = 0; c < 4; c++) for (int r = 0; r < 4; r++) for (int k = 0; k < 4; k++) output[c * 4 + r] += m[k * 4 + r] * right.m[c * 4 + k];
            return new Transform(output);
        }
    }
    public sealed class InstanceNode
    {
        public int TransformReads; private readonly ElementId symbol; private readonly Transform transform;
        public InstanceNode(int id, Transform transform) { symbol = new ElementId(id); this.transform = transform; }
        public ElementId GetSymbolId() { return symbol; } public Transform GetTransform() { TransformReads++; return transform; }
    }
    public sealed class LinkNode
    {
        public string NodeName = "link"; private readonly Document document; private readonly Transform transform;
        public LinkNode(Document document, Transform transform) { this.document = document; this.transform = transform; }
        public Document GetDocument() { return document; } public Transform GetTransform() { return transform; }
    }
}
namespace BrightVision.Revit
{
    // Metadata field only; quantity extraction is outside this geometry slice.
    internal static class RevitQuantityReader { internal sealed class CapturedValues { } }
    internal sealed class ExportOptions
    { internal bool OptimizeMeshes; internal int? TessellationLevel; internal bool IncludeCadLinks = true; }
}
