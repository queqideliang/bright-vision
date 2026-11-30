using System;
using System.Collections.Generic;
using System.Diagnostics;
using Autodesk.Revit.DB;

namespace BrightVision.Export
{
    // One values-only accumulator per mesh stream, never one allocation per face.
    internal sealed class NativeFaceMeshTimings
    {
        internal long TriangulateCalls, TriangulateTicks, NormalProjectionLoops, NormalProjectionTicks;
        internal long PlanarNormalFaces, ProjectedNormalVertices;
    }

    internal sealed class OptimizedFaceMesh
    {
        // Revit internal coordinates (feet), before the caller's placement transform.
        internal readonly double[] Positions, Normals, Uv;
        internal readonly int[] Indices;
        internal int Triangles { get { return Indices.Length / 3; } }
        internal OptimizedFaceMesh(double[] positions, double[] normals, double[] uv, int[] indices)
        { Positions = positions; Normals = normals; Uv = uv; Indices = indices; }
    }

    // Independent BV implementation using Revit's public native triangulator.
    // Caller must retain the complete original face and prove no texture or
    // multiple-material ambiguity. This helper never modifies the original data.
    internal static class NativeFaceMeshOptimizer
    {
        internal const int MaximumVertices = 200000;
        internal const int MaximumTriangles = 200000;
        internal const long MaximumArrayBytes = 32L * 1024 * 1024;
        internal const int MinimumSavedTriangles = 16;
        private const double NormalAlignmentEpsilon = 1e-8;

        internal static bool TryCreate(Face face, int originalTriangleCount, double[] originalBounds,
            double? lod, out OptimizedFaceMesh result, out string rejection)
        { return TryCreate(face, originalTriangleCount, originalBounds, lod, out result, out rejection, null); }

        internal static bool TryCreate(Face face, int originalTriangleCount, double[] originalBounds,
            double? lod, out OptimizedFaceMesh result, out string rejection, NativeFaceMeshTimings timings)
        {
            result = null; rejection = null;
            double tolerance;
            if (!TryGetTolerance(originalBounds, out tolerance)) return Reject("invalid-original-bounds", out rejection);
            if (originalTriangleCount <= MinimumSavedTriangles) return Reject("insufficient-original-triangles", out rejection);
            if (lod.HasValue && (!Finite(lod.Value) || lod.Value < 0 || lod.Value > 1)) return Reject("invalid-lod", out rejection);
            if (face == null) return Reject("missing-face", out rejection);
            try
            {
                if (face.HasRegions) return Reject("face-has-regions", out rejection);
                double area = face.Area;
                if (!Finite(area) || area <= 0) return Reject("degenerate-face", out rejection);
                // Native allocation happens inside Revit. Limits below bound our
                // copied value arrays; they cannot bound Revit's internal work.
                using (Mesh mesh = Triangulate(face, lod, timings))
                {
                    if (mesh == null) return Reject("missing-native-mesh", out rejection);
                    int triangles = mesh.NumTriangles;
                    // Reject low savings / too many triangles before requesting
                    // the potentially large native vertex wrapper collection.
                    if (!TryValidateCounts(originalTriangleCount, 3, triangles, out rejection)) return false;
                    IList<XYZ> vertices = mesh.Vertices;
                    if (vertices == null) return Reject("missing-native-vertices", out rejection);
                    int count = vertices.Count;
                    if (!TryValidateCounts(originalTriangleCount, count, triangles, out rejection)) return false;
                    double[] positions = new double[count * 3];
                    for (int i = 0; i < count; i++)
                    {
                        XYZ vertex = vertices[i];
                        if (vertex == null) return Reject("missing-native-vertex", out rejection);
                        positions[i * 3] = vertex.X; positions[i * 3 + 1] = vertex.Y; positions[i * 3 + 2] = vertex.Z;
                    }
                    if (!BoundsAgree(positions, originalBounds, tolerance)) return Reject("coordinate-bounds-mismatch", out rejection);
                    double[] normals = new double[count * 3];
                    int[] indices = new int[triangles * 3];
                    long normalStarted = timings == null ? 0 : Stopwatch.GetTimestamp();
                    if (timings != null) timings.NormalProjectionLoops++;
                    try
                    {
#if REVIT_2015
                        // Revit 2015 has no FaceNormal property. Keep the existing
                        // projection/ComputeNormal path instead of assuming the
                        // older PlanarFace.Normal has identical orientation.
                        PlanarFace plane = null;
                        XYZ planeNormal = null;
#else
                        // Revit's planar FaceNormal is already oriented out of
                        // its solid. It is constant over the face, including
                        // holes: projecting each vertex cannot add information.
                        PlanarFace plane = face as PlanarFace;
                        XYZ planeNormal = plane == null ? null : plane.FaceNormal;
#endif
                        if (plane != null && planeNormal == null) return Reject("missing-planar-normal", out rejection);
                        if (plane != null)
                        {
                            double nx = planeNormal.X, ny = planeNormal.Y, nz = planeNormal.Z;
                            if (!Normalize(ref nx, ref ny, ref nz)) return Reject("invalid-planar-normal", out rejection);
                            for (int i = 0; i < count; i++)
                            { normals[i * 3] = nx; normals[i * 3 + 1] = ny; normals[i * 3 + 2] = nz; }
                            if (timings != null) timings.PlanarNormalFaces++;
                        }
                        else for (int i = 0; i < count; i++)
                        {
                            if (timings != null) timings.ProjectedNormalVertices++;
                            using (IntersectionResult projected = face.Project(vertices[i]))
                            {
                                if (projected == null) return Reject("normal-projection-failed", out rejection);
                                UV point = projected.UVPoint;
                                if (point == null || !Finite(point.U) || !Finite(point.V)) return Reject("invalid-normal-uv", out rejection);
                                XYZ normal = face.ComputeNormal(point);
                                if (normal == null) return Reject("missing-normal", out rejection);
                                normals[i * 3] = normal.X; normals[i * 3 + 1] = normal.Y; normals[i * 3 + 2] = normal.Z;
                            }
                        }
                    }
                    finally { if (timings != null) timings.NormalProjectionTicks += Stopwatch.GetTimestamp() - normalStarted; }
                    for (int i = 0; i < triangles; i++)
                    {
                        MeshTriangle triangle = mesh.get_Triangle(i);
                        if (triangle == null) return Reject("missing-native-triangle", out rejection);
                        for (int c = 0; c < 3; c++) indices[i * 3 + c] = checked((int)triangle.get_Index(c));
                    }
                    if (!TryValidateAndOrient(positions, normals, indices, originalTriangleCount, originalBounds, out rejection)) return false;
                    result = new OptimizedFaceMesh(positions, normals, new double[count * 2], indices);
                    return true;
                }
            }
            catch (Exception error)
            {
                result = null;
                return Reject("native-face-error:" + error.GetType().Name, out rejection);
            }
        }

        private static Mesh Triangulate(Face face, double? lod, NativeFaceMeshTimings timings)
        {
            if (timings == null) return lod.HasValue ? face.Triangulate(lod.Value) : face.Triangulate();
            long started = Stopwatch.GetTimestamp(); timings.TriangulateCalls++;
            try { return lod.HasValue ? face.Triangulate(lod.Value) : face.Triangulate(); }
            finally { timings.TriangulateTicks += Stopwatch.GetTimestamp() - started; }
        }

        // Values-only guards also exercised without loading a Revit host.
        internal static bool TryValidateCounts(int original, int vertices, int triangles, out string rejection)
        {
            rejection = null;
            if (original <= 0 || vertices < 3 || triangles < 1) return Reject("invalid-native-counts", out rejection);
            if (vertices > MaximumVertices || triangles > MaximumTriangles) return Reject("native-face-count-limit", out rejection);
            long bytes = vertices * 8L * 8L + triangles * 3L * 4L;
            if (bytes > MaximumArrayBytes) return Reject("native-face-array-limit", out rejection);
            // At least 20 percent and 16 triangles saved, both required.
            if (original - (long)triangles < MinimumSavedTriangles || triangles * 5L > original * 4L)
                return Reject("insufficient-triangle-reduction", out rejection);
            return true;
        }

        internal static bool TryValidateAndOrient(double[] positions, double[] normals, int[] indices,
            int originalTriangleCount, double[] originalBounds, out string rejection)
        {
            rejection = null;
            if (positions == null || normals == null || indices == null || positions.Length % 3 != 0 ||
                indices.Length % 3 != 0 || normals.Length != positions.Length) return Reject("invalid-native-array-layout", out rejection);
            if (!TryValidateCounts(originalTriangleCount, positions.Length / 3, indices.Length / 3, out rejection)) return false;
            double tolerance;
            if (!TryGetTolerance(originalBounds, out tolerance)) return Reject("invalid-original-bounds", out rejection);
            if (!BoundsAgree(positions, originalBounds, tolerance)) return Reject("coordinate-bounds-mismatch", out rejection);
            for (int i = 0; i < normals.Length; i += 3)
            {
                double x = normals[i], y = normals[i + 1], z = normals[i + 2];
                if (!Normalize(ref x, ref y, ref z)) return Reject("invalid-normal", out rejection);
                normals[i] = x; normals[i + 1] = y; normals[i + 2] = z;
            }
            int vertices = positions.Length / 3;
            for (int i = 0; i < indices.Length; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                if (a < 0 || b < 0 || c < 0 || a >= vertices || b >= vertices || c >= vertices)
                    return Reject("native-index-out-of-range", out rejection);
                if (a == b || b == c || c == a) return Reject("degenerate-native-triangle", out rejection);
                double ax = positions[b * 3] - positions[a * 3], ay = positions[b * 3 + 1] - positions[a * 3 + 1], az = positions[b * 3 + 2] - positions[a * 3 + 2];
                double bx = positions[c * 3] - positions[a * 3], by = positions[c * 3 + 1] - positions[a * 3 + 1], bz = positions[c * 3 + 2] - positions[a * 3 + 2];
                double scale = Math.Max(MaxAbs(ax, ay, az), MaxAbs(bx, by, bz));
                if (!Finite(scale) || scale <= 0) return Reject("degenerate-native-triangle", out rejection);
                ax /= scale; ay /= scale; az /= scale; bx /= scale; by /= scale; bz /= scale;
                double nx = ay * bz - az * by, ny = az * bx - ax * bz, nz = ax * by - ay * bx;
                if (MaxAbs(nx, ny, nz) <= 1e-12 || !Normalize(ref nx, ref ny, ref nz)) return Reject("degenerate-native-triangle", out rejection);
                double da = DotNormal(normals, a, nx, ny, nz), db = DotNormal(normals, b, nx, ny, nz), dc = DotNormal(normals, c, nx, ny, nz);
                if (da > NormalAlignmentEpsilon && db > NormalAlignmentEpsilon && dc > NormalAlignmentEpsilon) continue;
                if (da < -NormalAlignmentEpsilon && db < -NormalAlignmentEpsilon && dc < -NormalAlignmentEpsilon)
                { indices[i + 1] = c; indices[i + 2] = b; continue; }
                return Reject("ambiguous-native-normal-orientation", out rejection);
            }
            return true;
        }

        private static bool TryGetTolerance(double[] bounds, out double tolerance)
        {
            tolerance = 0;
            if (bounds == null || bounds.Length != 6) return false;
            for (int i = 0; i < 6; i++) if (!Finite(bounds[i])) return false;
            double x = bounds[3] - bounds[0], y = bounds[4] - bounds[1], z = bounds[5] - bounds[2];
            if (x < 0 || y < 0 || z < 0 || !Finite(x) || !Finite(y) || !Finite(z)) return false;
            double scale = MaxAbs(x, y, z);
            if (scale <= 0) return false;
            double diagonal = scale * Math.Sqrt((x / scale) * (x / scale) + (y / scale) * (y / scale) + (z / scale) * (z / scale));
            if (!Finite(diagonal)) return false;
            // Coordinate-frame / extent guard only. This is NOT a Hausdorff or
            // surface approximation guarantee, especially for curved surfaces.
            tolerance = Math.Max(1e-5, diagonal * 1e-6);
            return true;
        }

        private static bool BoundsAgree(double[] positions, double[] original, double tolerance)
        {
            if (positions.Length < 9) return false;
            double[] actual = { Double.PositiveInfinity, Double.PositiveInfinity, Double.PositiveInfinity,
                Double.NegativeInfinity, Double.NegativeInfinity, Double.NegativeInfinity };
            for (int i = 0; i < positions.Length; i++)
            {
                double value = positions[i]; if (!Finite(value)) return false;
                int axis = i % 3; actual[axis] = Math.Min(actual[axis], value); actual[axis + 3] = Math.Max(actual[axis + 3], value);
            }
            for (int i = 0; i < 6; i++) if (Math.Abs(actual[i] - original[i]) > tolerance) return false;
            return true;
        }
        private static bool Normalize(ref double x, ref double y, ref double z)
        {
            if (!Finite(x) || !Finite(y) || !Finite(z)) return false;
            double scale = MaxAbs(x, y, z); if (scale <= 0) return false;
            x /= scale; y /= scale; z /= scale;
            double length = Math.Sqrt(x * x + y * y + z * z);
            if (!Finite(length) || length <= 0) return false;
            x /= length; y /= length; z /= length; return true;
        }
        private static double DotNormal(double[] n, int i, double x, double y, double z)
        { return n[i * 3] * x + n[i * 3 + 1] * y + n[i * 3 + 2] * z; }
        private static double MaxAbs(double x, double y, double z) { return Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))); }
        private static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
        private static bool Reject(string reason, out string rejection) { rejection = reason; return false; }
    }
}
