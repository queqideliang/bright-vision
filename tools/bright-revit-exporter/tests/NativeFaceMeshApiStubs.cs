// Values-only test doubles. Never included in the production plugin build.
using System;
using System.Collections.Generic;
namespace Autodesk.Revit.DB
{
    public class XYZ
    {
        public double X, Y, Z;
        public XYZ(double x, double y, double z) { X = x; Y = y; Z = z; }
    }
    public class UV
    {
        public double U, V;
        public UV(double u, double v) { U = u; V = v; }
    }
    public class IntersectionResult : IDisposable
    {
        public UV UVPoint;
        public bool Disposed;
        public void Dispose() { Disposed = true; }
    }
    public class MeshTriangle
    {
        public uint[] Values;
        public MeshTriangle(params uint[] values) { Values = values; }
        public uint get_Index(int corner) { return Values[corner]; }
    }
    public class Mesh : IDisposable
    {
        public IList<XYZ> Points;
        public MeshTriangle[] Triangles;
        public int? OverrideCount;
        public int VerticesRead;
        public bool Disposed;
        public bool ThrowDispose;
        public int NumTriangles { get { return OverrideCount ?? Triangles.Length; } }
        public IList<XYZ> Vertices { get { VerticesRead++; return Points; } }
        public MeshTriangle get_Triangle(int index) { return Triangles[index]; }
        public void Dispose() { Disposed = true; if (ThrowDispose) throw new InvalidOperationException(); }
    }
    public class Face
    {
        public bool HasRegions;
        public double Area = 1;
        public Mesh NativeMesh;
        public bool ThrowTriangulate;
        public int DefaultCalls, LodCalls, ProjectCalls;
        public double LastLod;
        public Func<XYZ, IntersectionResult> Projector;
        public Func<UV, XYZ> NormalFactory;
        public Mesh Triangulate() { DefaultCalls++; if (ThrowTriangulate) throw new InvalidOperationException(); return NativeMesh; }
        public Mesh Triangulate(double lod) { LodCalls++; LastLod = lod; if (ThrowTriangulate) throw new InvalidOperationException(); return NativeMesh; }
        public IntersectionResult Project(XYZ point)
        { ProjectCalls++; return Projector == null ? new IntersectionResult { UVPoint = new UV(point.X, point.Y) } : Projector(point); }
        public XYZ ComputeNormal(UV point) { return NormalFactory == null ? new XYZ(0, 0, 2) : NormalFactory(point); }
    }
    public class PlanarFace : Face
    {
        public XYZ FaceNormal;
    }
}
