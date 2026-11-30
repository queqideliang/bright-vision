using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using BrightVision.Export;

internal static class NativeFaceMeshOptimizerFixture
{
    private static readonly List<object> checks = new List<object>();
    private static void Check(bool result, string name)
    {
        if (!result) throw new InvalidOperationException(name);
        checks.Add(new Dictionary<string, object> { { "name", name }, { "result", "PASS" } });
    }
    private static double[] Bounds() { return new double[] { 0, 0, 0, 1, 1, 0 }; }
    private static double[] Positions() { return new double[] { 0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0 }; }
    private static double[] Normals() { return new double[] { 0, 0, 2, 0, 0, 2, 0, 0, 2, 0, 0, 2 }; }
    private static int[] Indices() { return new int[] { 0, 1, 2, 0, 2, 3 }; }
    private static Face Square()
    {
        return new Face { NativeMesh = new Mesh { Points = new List<XYZ> { new XYZ(0, 0, 0), new XYZ(1, 0, 0), new XYZ(1, 1, 0), new XYZ(0, 1, 0) },
            Triangles = new[] { new MeshTriangle(0, 1, 2), new MeshTriangle(0, 2, 3) } } };
    }
    private static bool Create(Face face, out OptimizedFaceMesh mesh, out string reason)
    { return NativeFaceMeshOptimizer.TryCreate(face, 100, Bounds(), null, out mesh, out reason); }
    private static void Guards()
    {
        string reason;
        Check(NativeFaceMeshOptimizer.TryValidateCounts(80, 50, 64, out reason), "exact 20 percent and 16 triangle saving is accepted");
        Check(!NativeFaceMeshOptimizer.TryValidateCounts(80, 50, 65, out reason), "less than 20 percent saving rejected");
        Check(!NativeFaceMeshOptimizer.TryValidateCounts(20, 4, 5, out reason), "fewer than 16 saved triangles rejected despite ratio");
        Check(NativeFaceMeshOptimizer.TryValidateCounts(300000, 200000, 200000, out reason), "maximum bounded counts fit value array budget without allocation");
        Check(!NativeFaceMeshOptimizer.TryValidateCounts(Int32.MaxValue, 200001, 1, out reason), "over-limit vertex count rejected without allocation");
        Check(!NativeFaceMeshOptimizer.TryValidateCounts(Int32.MaxValue, 3, 200001, out reason), "over-limit triangle count rejected without allocation");
        Check(!NativeFaceMeshOptimizer.TryValidateCounts(Int32.MaxValue, Int32.MaxValue, Int32.MaxValue, out reason), "integer extremes cannot wrap capacity arithmetic");
        Check(!NativeFaceMeshOptimizer.TryValidateCounts(100, 2, 1, out reason), "insufficient vertex count rejected");
        double[] normals = Normals(); int[] indices = Indices();
        Check(NativeFaceMeshOptimizer.TryValidateAndOrient(Positions(), normals, indices, 100, Bounds(), out reason) && normals[2] == 1 && normals[11] == 1, "pure validation normalizes normals and retains forward winding");
        indices = new[] { 0, 2, 1, 0, 3, 2 };
        Check(NativeFaceMeshOptimizer.TryValidateAndOrient(Positions(), Normals(), indices, 100, Bounds(), out reason) && indices.SequenceEqual(Indices()), "reverse winding corrected against every corner normal");
        normals = Normals(); normals[2] = -1;
        Check(!NativeFaceMeshOptimizer.TryValidateAndOrient(Positions(), normals, Indices(), 100, Bounds(), out reason), "conflicting corner normals conservatively rejected");
        normals = Normals(); normals[0] = Double.NaN;
        Check(!NativeFaceMeshOptimizer.TryValidateAndOrient(Positions(), normals, Indices(), 100, Bounds(), out reason), "nonfinite normals rejected");
        Check(!NativeFaceMeshOptimizer.TryValidateAndOrient(Positions(), new double[12], Indices(), 100, Bounds(), out reason), "zero normals rejected");
        normals = Normals(); for (int i = 2; i < normals.Length; i += 3) normals[i] = Double.MaxValue;
        Check(NativeFaceMeshOptimizer.TryValidateAndOrient(Positions(), normals, Indices(), 100, Bounds(), out reason) && normals[2] == 1, "large finite normal magnitude normalizes without overflow");
        Check(!NativeFaceMeshOptimizer.TryValidateAndOrient(Positions(), Normals(), new[] { 0, 1, 4 }, 100, Bounds(), out reason), "out-of-range index rejected");
        Check(!NativeFaceMeshOptimizer.TryValidateAndOrient(Positions(), Normals(), new[] { 0, 1, 1 }, 100, Bounds(), out reason), "duplicate corner triangle rejected");
        Check(!NativeFaceMeshOptimizer.TryValidateAndOrient(new double[] { 0, 0, 0, .5, .5, 0, 1, 1, 0 }, new double[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 }, new[] { 0, 1, 2 }, 100, Bounds(), out reason), "collinear triangle rejected");
        double[] positions = Positions(); positions[0] = Double.PositiveInfinity;
        Check(!NativeFaceMeshOptimizer.TryValidateAndOrient(positions, Normals(), Indices(), 100, Bounds(), out reason), "nonfinite coordinate rejected");
        positions = Positions(); for (int i = 0; i < positions.Length; i += 3) positions[i] += 10;
        Check(!NativeFaceMeshOptimizer.TryValidateAndOrient(positions, Normals(), Indices(), 100, Bounds(), out reason), "world versus local translation mismatch rejected");
        positions = Positions(); for (int i = 0; i < positions.Length; i += 3) positions[i] += 5e-6;
        Check(NativeFaceMeshOptimizer.TryValidateAndOrient(positions, Normals(), Indices(), 100, Bounds(), out reason), "sub-tolerance coordinate drift accepted");
        positions = Positions(); positions[3] = positions[6] = .9;
        Check(!NativeFaceMeshOptimizer.TryValidateAndOrient(positions, Normals(), Indices(), 100, Bounds(), out reason), "shrunken extent rejected even when contained inside old bounds");
        Check(!NativeFaceMeshOptimizer.TryValidateAndOrient(Positions(), Normals(), Indices(), 100, new[] { 1.0, 0, 0, 0, 1, 0 }, out reason), "inverted original bounds rejected");
        Check(!NativeFaceMeshOptimizer.TryValidateAndOrient(Positions(), Normals(), Indices(), 100, new double[6], out reason), "degenerate original bounds rejected");
    }
    private static void ApiFlow()
    {
        OptimizedFaceMesh result; string reason;
        Face face = Square();
        Check(Create(face, out result, out reason) && result.Triangles == 2 && result.Uv.All(x => x == 0) && result.Normals[2] == 1 && face.DefaultCalls == 1 && face.LodCalls == 0 && face.NativeMesh.Disposed,
            "default native path returns values with zero untextured UVs and disposes owned mesh");
        face = Square();
        Check(NativeFaceMeshOptimizer.TryCreate(face, 100, Bounds(), .25, out result, out reason) && face.LodCalls == 1 && face.LastLod == .25 && face.DefaultCalls == 0, "explicit finite LOD uses only native double overload");
        foreach (double lod in new[] { -0.1, 1.1, Double.NaN, Double.PositiveInfinity })
        {
            face = Square(); Check(!NativeFaceMeshOptimizer.TryCreate(face, 100, Bounds(), lod, out result, out reason) && result == null && face.DefaultCalls + face.LodCalls == 0, "invalid LOD rejected before API: " + lod);
        }
        face = Square(); face.HasRegions = true;
        Check(!Create(face, out result, out reason) && result == null && face.DefaultCalls == 0, "split-region face rejected before native triangulation");
        face = Square(); face.Area = 0;
        Check(!Create(face, out result, out reason) && face.DefaultCalls == 0, "zero-area face rejected before native triangulation");
        face = Square(); face.NativeMesh.OverrideCount = 200001;
        Check(!Create(face, out result, out reason) && face.NativeMesh.VerticesRead == 0 && face.NativeMesh.Disposed, "triangle limit rejects before requesting vertex collection");
        face = Square(); face.NativeMesh.OverrideCount = 99;
        Check(!Create(face, out result, out reason) && face.NativeMesh.VerticesRead == 0, "low savings rejects before vertices and normals");
        face = Square(); foreach (XYZ point in face.NativeMesh.Points) point.X += 100;
        Check(!Create(face, out result, out reason) && face.ProjectCalls == 0 && face.NativeMesh.Disposed, "coordinate mismatch falls back before expensive normal projection");
        face = Square(); face.Projector = delegate(XYZ x) { return null; };
        Check(!Create(face, out result, out reason) && result == null && face.NativeMesh.Disposed, "null projection falls back without partial result");
        face = Square(); face.Projector = delegate(XYZ x) { return new IntersectionResult { UVPoint = new UV(Double.NaN, 0) }; };
        Check(!Create(face, out result, out reason) && result == null, "nonfinite projected UV rejected");
        face = Square(); face.NormalFactory = delegate(UV x) { return new XYZ(0, 0, 0); };
        Check(!Create(face, out result, out reason) && result == null, "API zero normal falls back");
        face = Square(); face.NormalFactory = delegate(UV x) { throw new InvalidOperationException(); };
        Check(!Create(face, out result, out reason) && result == null && face.NativeMesh.Disposed && reason == "native-face-error:InvalidOperationException", "normal API exception isolated and original fallback remains available");
        face = Square(); face.ThrowTriangulate = true;
        Check(!Create(face, out result, out reason) && result == null, "triangulate exception falls back");
        face = Square(); face.NativeMesh.ThrowDispose = true;
        Check(!Create(face, out result, out reason) && result == null, "mesh disposal failure cannot publish accepted result");
        face = Square(); face.NativeMesh.Triangles[0].Values[0] = UInt32.MaxValue;
        Check(!Create(face, out result, out reason) && result == null, "unsigned native index cannot wrap into valid signed index");
        double[] bounds = Bounds(), snapshot = (double[])bounds.Clone(); face = Square();
        Check(NativeFaceMeshOptimizer.TryCreate(face, 100, bounds, null, out result, out reason) && bounds.SequenceEqual(snapshot), "original bounds remain unmodified");
        face = Square(); face.NativeMesh = null;
        Check(!Create(face, out result, out reason) && result == null, "null native mesh safely falls back");
        Check(!Create(null, out result, out reason) && result == null, "null face safely falls back");
    }
    private static void PlanarNormals()
    {
        OptimizedFaceMesh result; string reason;
        var plane = new PlanarFace { NativeMesh = Square().NativeMesh, FaceNormal = new XYZ(0, 0, 3),
            Projector = delegate(XYZ p) { throw new InvalidOperationException("Planar path must not project"); } };
        var timings = new NativeFaceMeshTimings();
        Check(NativeFaceMeshOptimizer.TryCreate(plane, 100, Bounds(), null, out result, out reason, timings)
            && plane.ProjectCalls == 0 && result.Normals.SequenceEqual(Normals().Select(x => x / 2).ToArray())
            && timings.PlanarNormalFaces == 1 && timings.ProjectedNormalVertices == 0,
            "planar mesh uses exact outward constant normal without native projection calls");
        plane = new PlanarFace { NativeMesh = Square().NativeMesh, FaceNormal = new XYZ(0, 0, -2) };
        Check(Create(plane, out result, out reason) && result.Indices.SequenceEqual(new[] { 0, 2, 1, 0, 3, 2 })
            && result.Normals[2] == -1 && plane.ProjectCalls == 0,
            "reversed planar face keeps outward normals and corrects winding");
        plane = new PlanarFace { NativeMesh = Square().NativeMesh, FaceNormal = new XYZ(0, 0, 0) };
        Check(!Create(plane, out result, out reason) && result == null && reason == "invalid-planar-normal"
            && plane.NativeMesh.Disposed, "invalid planar normal retains original face fallback");
        plane = new PlanarFace { NativeMesh = Square().NativeMesh, FaceNormal = null };
        Check(!Create(plane, out result, out reason) && result == null && reason == "missing-planar-normal",
            "missing planar normal cannot publish incomplete geometry");
    }
    public static int Main(string[] args)
    {
        try
        {
            Guards(); ApiFlow(); PlanarNormals();
            var report = new Dictionary<string, object> { { "schema", "BV.NativeFaceMeshOptimizerTests/1" }, { "result", "PASS" }, { "checks", checks },
                { "nativeRevitHostRun", false }, { "visualOrSurfaceEquivalenceProven", false } };
            File.WriteAllText(args[0], Json.Encode(report), new UTF8Encoding(false));
            Console.WriteLine("PASS " + checks.Count + " value/API-flow checks; no Revit host run."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
