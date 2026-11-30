using System;
using System.Diagnostics;
using System.IO;

namespace BrightVision.Export
{
    // Values only: no Revit API objects escape a callback or enter this buffer.
    internal struct GeometryVertex
    {
        internal double X, Y, Z, Nx, Ny, Nz, U, V;
        internal GeometryVertex(double x, double y, double z, double nx, double ny, double nz, double u, double v)
        { X = x; Y = y; Z = z; Nx = nx; Ny = ny; Nz = nz; U = u; V = v; }
    }

    internal sealed class GeometryBatch
    {
        internal readonly string Material;
        internal readonly double[] Matrix, Positions, Normals, Uv;
        internal readonly int[] Indices;
        internal int TriangleCount { get { return Indices.Length / 3; } }
        internal GeometryBatch(string material, double[] matrix, double[] positions, int[] indices, double[] normals, double[] uv)
        { Material = material; Matrix = matrix; Positions = positions; Indices = indices; Normals = normals; Uv = uv; }
    }

    /// <summary>
    /// One bounded active material/transform segment. Consecutive face meshes
    /// coalesce with exact eight-double tuple reuse, without changing normals/UVs or crossing an
    /// element/instance/link boundary (the caller explicitly flushes those).
    /// Source coordinates remain in their original units until local anchoring;
    /// matrix translations and emitted positions are in metres.
    /// </summary>
    internal sealed class GeometryBatchBuffer
    {
        private readonly int maximumTriangles;
        private readonly double coordinateScale;
        private readonly Action<GeometryBatch> emit;
        private readonly double[] positions, normals, uv;
        private readonly int[] indices;
        private double[] transform;
        private string material;
        private double anchorX, anchorY, anchorZ;
        private int triangles;
        private long vertexWeldTicks;
        internal int PendingTriangles { get { return triangles; } }
        internal int PeakPendingTriangles { get; private set; }
        internal long AcceptedTriangles { get; private set; }
        internal long EmittedBatches { get; private set; }
        internal long InputVertices { get; private set; }
        internal long OutputVertices { get; private set; }
        internal double VertexWeldMilliseconds { get { return vertexWeldTicks * 1000.0 / Stopwatch.Frequency; } }
        internal long RetainedArrayBytes { get { return maximumTriangles * 204L; } }

        internal GeometryBatchBuffer(int maximumTriangles, double coordinateScale, Action<GeometryBatch> emit)
        {
            if (maximumTriangles < 1 || maximumTriangles > 20000) throw new ArgumentOutOfRangeException("maximumTriangles");
            if (Double.IsNaN(coordinateScale) || Double.IsInfinity(coordinateScale) || coordinateScale <= 0) throw new ArgumentOutOfRangeException("coordinateScale");
            if (emit == null) throw new ArgumentNullException("emit");
            this.maximumTriangles = maximumTriangles; this.coordinateScale = coordinateScale; this.emit = emit;
            positions = new double[maximumTriangles * 9]; normals = new double[maximumTriangles * 9];
            uv = new double[maximumTriangles * 6]; indices = new int[maximumTriangles * 3];
        }

        internal void Begin(string nextMaterial, double[] nextTransform)
        {
            if (String.IsNullOrEmpty(nextMaterial)) throw new ArgumentException("Missing material identity.", "nextMaterial");
            if (nextTransform == null || nextTransform.Length != 16) throw new InvalidDataException("Invalid batch transform.");
            foreach (double value in nextTransform) Finite(value);
            if (nextTransform[3] != 0 || nextTransform[7] != 0 || nextTransform[11] != 0 || nextTransform[15] != 1)
                throw new InvalidDataException("Batch transform must be affine.");
            bool same = transform != null && String.Equals(material, nextMaterial, StringComparison.Ordinal);
            if (same) for (int i = 0; i < 16; i++) if (transform[i] != nextTransform[i]) { same = false; break; }
            if (same) return;
            Flush(); material = nextMaterial; transform = (double[])nextTransform.Clone();
        }

        internal void AddTriangle(GeometryVertex a, GeometryVertex b, GeometryVertex c)
        {
            if (transform == null) throw new InvalidOperationException("Begin a geometry segment before adding triangles.");
            // Validate a whole triangle before changing the pending count.
            Validate(a); Validate(b); Validate(c);
            if (triangles == maximumTriangles) Flush();
            if (triangles == 0) { anchorX = a.X; anchorY = a.Y; anchorZ = a.Z; }
            WriteVertex(triangles * 3, a); WriteVertex(triangles * 3 + 1, b); WriteVertex(triangles * 3 + 2, c);
            triangles++; AcceptedTriangles++;
            if (triangles > PeakPendingTriangles) PeakPendingTriangles = triangles;
        }

        private void WriteVertex(int target, GeometryVertex vertex)
        {
            positions[target * 3] = (vertex.X - anchorX) * coordinateScale;
            positions[target * 3 + 1] = (vertex.Y - anchorY) * coordinateScale;
            positions[target * 3 + 2] = (vertex.Z - anchorZ) * coordinateScale;
            normals[target * 3] = vertex.Nx; normals[target * 3 + 1] = vertex.Ny; normals[target * 3 + 2] = vertex.Nz;
            uv[target * 2] = vertex.U; uv[target * 2 + 1] = vertex.V; indices[target] = target;
        }

        internal void Flush()
        {
            if (triangles == 0) return;
            double[] matrix = (double[])transform.Clone();
            double x = anchorX * coordinateScale, y = anchorY * coordinateScale, z = anchorZ * coordinateScale;
            matrix[12] += matrix[0] * x + matrix[4] * y + matrix[8] * z;
            matrix[13] += matrix[1] * x + matrix[5] * y + matrix[9] * z;
            matrix[14] += matrix[2] * x + matrix[6] * y + matrix[10] * z;
            // One trimmed output allocation per emitted batch, never per input
            // face. Arrays do not alias the buffer, so consumers cannot observe
            // later reuse. Only one pending segment is retained at any time.
            double[] outputPositions = new double[triangles * 9], outputNormals = new double[triangles * 9], outputUv = new double[triangles * 6];
            int[] outputIndices = new int[triangles * 3];
            Array.Copy(positions, outputPositions, outputPositions.Length); Array.Copy(normals, outputNormals, outputNormals.Length);
            Array.Copy(uv, outputUv, outputUv.Length); Array.Copy(indices, outputIndices, outputIndices.Length);
            long weldStarted = Stopwatch.GetTimestamp();
            ExactVertexWeld.Mesh welded = ExactVertexWeld.Apply(outputPositions, outputIndices, outputNormals, outputUv);
            vertexWeldTicks += Stopwatch.GetTimestamp() - weldStarted;
            emit(new GeometryBatch(material, matrix, welded.Positions, welded.Indices, welded.Normals, welded.Uv));
            InputVertices += outputPositions.Length / 3;
            OutputVertices += welded.UniqueVertices;
            triangles = 0; EmittedBatches++;
        }

        private static void Validate(GeometryVertex vertex)
        { Finite(vertex.X); Finite(vertex.Y); Finite(vertex.Z); Finite(vertex.Nx); Finite(vertex.Ny); Finite(vertex.Nz); Finite(vertex.U); Finite(vertex.V); }
        private static void Finite(double value)
        { if (Double.IsNaN(value) || Double.IsInfinity(value)) throw new InvalidDataException("Non-finite geometry coordinate."); }
    }
}
