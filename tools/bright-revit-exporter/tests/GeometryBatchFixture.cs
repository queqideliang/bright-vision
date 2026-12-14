using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using BrightVision.Export;

internal static class GeometryBatchFixture
{
    private static int assertions;
    private const double Metres = 0.3048;
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); assertions++; }
    private static void Near(double expected, double actual, string message) { Check(Math.Abs(expected - actual) <= 0.000000001, message); }
    private static GeometryVertex Vertex(double x, double y, double z, double nx, double ny, double nz, double u, double v)
    { return new GeometryVertex(x, y, z, nx, ny, nz, u, v); }
    private static GeometryVertex[] Triangle(double x)
    { return new[] { Vertex(x, 0, 1, 0, 0, 1, 0, 0), Vertex(x + 2, 0, 1, 0, 0, 1, 1, 0), Vertex(x, 3, 1, 0, 0, 1, 0, 1) }; }
    private static void Add(GeometryBatchBuffer buffer, GeometryVertex[] triangle) { buffer.AddTriangle(triangle[0], triangle[1], triangle[2]); }
    private static double[] World(double[] matrix, double x, double y, double z)
    { return new[] { matrix[0] * x + matrix[4] * y + matrix[8] * z + matrix[12], matrix[1] * x + matrix[5] * y + matrix[9] * z + matrix[13], matrix[2] * x + matrix[6] * y + matrix[10] * z + matrix[14] }; }

    private static void Verify(IEnumerable<GeometryBatch> batches, IList<GeometryVertex[]> triangles, double[] originalTransform)
    {
        int row = 0;
        foreach (GeometryBatch batch in batches)
        {
            Check(batch.TriangleCount <= 20000, "Batch triangle budget");
            for (int triangle = 0; triangle < batch.TriangleCount; triangle++, row++) for (int corner = 0; corner < 3; corner++)
            {
                GeometryVertex source = triangles[row][corner]; int at = batch.Indices[triangle * 3 + corner];
                double[] expected = World(originalTransform, source.X * Metres, source.Y * Metres, source.Z * Metres);
                double[] actual = World(batch.Matrix, batch.Positions[at * 3], batch.Positions[at * 3 + 1], batch.Positions[at * 3 + 2]);
                for (int axis = 0; axis < 3; axis++) Near(expected[axis], actual[axis], "World geometry changed");
                Near(source.Nx, batch.Normals[at * 3], "Normal X"); Near(source.Ny, batch.Normals[at * 3 + 1], "Normal Y"); Near(source.Nz, batch.Normals[at * 3 + 2], "Normal Z");
                Near(source.U, batch.Uv[at * 2], "UV U"); Near(source.V, batch.Uv[at * 2 + 1], "UV V");
                Check(at >= 0 && at < batch.Positions.Length / 3, "Triangle index out of range");
            }
        }
        Check(row == triangles.Count, "Triangles dropped or duplicated");
    }

    private static void Tests()
    {
        // Alternating active prefixes exercise clearing of pooled slots and
        // ensure that a later flush never mutates an earlier output.
        var workspace = new ExactVertexWeld.Workspace(60000);
        var p = new double[180000]; var n = new double[p.Length]; var uv = new double[120000];
        for (int i = 0; i < 60000; i++) p[3 * i] = i;
        var full = workspace.Weld(p, n, uv, 60000);
        Check(full.UniqueVertices == 60000 && full.Indices[59999] == 59999, "Maximum slot index lost");
        Array.Clear(p, 0, p.Length);
        p[3] = BitConverter.Int64BitsToDouble(Int64.MinValue);
        n[6] = 1; uv[6] = Double.Epsilon;
        var tiny = workspace.Weld(p, n, uv, 6);
        Check(tiny.UniqueVertices == 4 && tiny.Indices[4] == 0 && tiny.Indices[5] == 0, "Signed zero, UV seam or normal merged");
        Check(BitConverter.DoubleToInt64Bits(tiny.Positions[3]) == Int64.MinValue, "Signed zero changed");
        var next = workspace.Weld(p, n, uv, 60000);
        Check(next.UniqueVertices == 4 && next.Indices[59999] == 0, "Old hash slots survived a smaller prefix");
        Check(full.Positions[59999 * 3] == 59999, "Previous output mutated");
        var indexed = ExactVertexWeld.Apply(p, new[] { 59999, 3, 2, 1, 0, 1 }, n, uv);
        Check(String.Join(",", indexed.Indices) == "0,3,2,1,0,1", "Indexed winding changed");
        p[9] = Double.PositiveInfinity;
        Check(workspace.Weld(p, n, uv, 3).UniqueVertices == 3, "Unused suffix entered a batch");
        bool nonfinite = false;
        try { workspace.Weld(p, n, uv, 6); } catch (InvalidDataException) { nonfinite = true; }
        Check(nonfinite, "Non-finite active tuple was accepted");
        var emitted = new List<GeometryBatch>(); var input = new List<GeometryVertex[]>(); double[] matrix = PackageWriter.Identity();
        // Rotation + reflection + translation: determinant remains negative;
        // the batching stage must not bake, reverse, or normalize this transform.
        matrix[0] = 0; matrix[1] = -2; matrix[4] = -3; matrix[5] = 0; matrix[12] = 7; matrix[13] = -11; matrix[14] = 13;
        var buffer = new GeometryBatchBuffer(4, Metres, emitted.Add);
        for (int i = 0; i < 11; i++) { buffer.Begin("same", matrix); GeometryVertex[] triangle = Triangle(10000 + i * 3); input.Add(triangle); Add(buffer, triangle); }
        buffer.Flush(); Check(emitted.Count == 3, "Consecutive faces did not compact to bounded batches");
        Check(buffer.PeakPendingTriangles == 4 && buffer.PendingTriangles == 0 && buffer.AcceptedTriangles == 11, "Counters");
        Check(buffer.RetainedArrayBytes == 4 * 192 + 32 * sizeof(ushort), "Bounded retained arrays"); Verify(emitted, input, matrix);
        Check(!Object.ReferenceEquals(emitted[0].Positions, emitted[1].Positions), "Emitted arrays alias later reuse");

        emitted.Clear(); buffer = new GeometryBatchBuffer(20000, Metres, emitted.Add); buffer.Begin("repeat", matrix);
        var repeated = Triangle(100); Add(buffer, repeated); Add(buffer, repeated); buffer.Flush();
        Verify(emitted, new List<GeometryVertex[]> { repeated, repeated }, matrix);
        Check(emitted.Count == 1 && emitted[0].TriangleCount == 2 && emitted[0].Positions.Length == 9, "Exact repeated tuple was not reused or a triangle was removed");
        Check(buffer.InputVertices == 6 && buffer.OutputVertices == 3 && buffer.VertexWeldMilliseconds >= 0, "Vertex counters are not emitted-batch counts");
        for (int corner = 0; corner < 3; corner++) Check(emitted[0].Indices[corner] == emitted[0].Indices[corner + 3], "Repeated triangle order changed");

        emitted.Clear(); buffer = new GeometryBatchBuffer(20000, Metres, emitted.Add);
        foreach (string material in new[] { "a", "b", "a" }) { buffer.Begin(material, PackageWriter.Identity()); Add(buffer, Triangle(0)); }
        buffer.Flush(); Check(emitted.Count == 3 && emitted[0].Material == "a" && emitted[1].Material == "b" && emitted[2].Material == "a", "Material boundary crossed");
        emitted.Clear(); buffer = new GeometryBatchBuffer(20000, Metres, emitted.Add);
        buffer.Begin("a", PackageWriter.Identity()); Add(buffer, Triangle(0)); buffer.Flush();
        buffer.Begin("a", PackageWriter.Identity()); Add(buffer, Triangle(0)); buffer.Flush(); Check(emitted.Count == 2, "Explicit element boundary crossed");
        emitted.Clear(); buffer = new GeometryBatchBuffer(20000, Metres, emitted.Add);
        buffer.Begin("a", PackageWriter.Identity()); Add(buffer, Triangle(0));
        var moved = PackageWriter.Identity(); moved[12] = 100;
        buffer.Begin("a", moved); Add(buffer, Triangle(0)); buffer.Flush();
        Check(emitted.Count == 2, "Transform boundary crossed"); Near(100, emitted[1].Matrix[12] - emitted[0].Matrix[12], "Placement lost");

        emitted.Clear(); buffer = new GeometryBatchBuffer(20000, Metres, emitted.Add); buffer.Begin("a", matrix);
        var seam = new[] { Vertex(0, 0, 0, 1, 0, 0, 0.1, 0.2), Vertex(0, 0, 0, 0, 1, 0, 0.9, 0.8), Vertex(1, 1, 0, 0, 0, 1, -1, 2) };
        Add(buffer, seam); buffer.Flush(); Verify(emitted, new List<GeometryVertex[]> { seam }, matrix);
        Check(emitted[0].Positions.Length == 9 && emitted[0].Normals[0] != emitted[0].Normals[3], "Coincident corner normals were welded");

        bool rejected = false; try { new GeometryBatchBuffer(20001, Metres, emitted.Add); } catch (ArgumentOutOfRangeException) { rejected = true; } Check(rejected, "Oversized batch accepted");
        buffer = new GeometryBatchBuffer(2, Metres, emitted.Add); rejected = false;
        try { Add(buffer, Triangle(0)); } catch (InvalidOperationException) { rejected = true; } Check(rejected, "Geometry accepted before a segment");
        buffer.Begin("a", PackageWriter.Identity()); Add(buffer, Triangle(0));
        var invalid = Triangle(0); invalid[1].X = Double.NaN; rejected = false;
        try { Add(buffer, invalid); } catch (InvalidDataException) { rejected = true; } Check(rejected && buffer.PendingTriangles == 1, "Invalid triangle changed accepted count");
        emitted.Clear(); buffer = new GeometryBatchBuffer(20000, Metres, emitted.Add); buffer.Begin("a", PackageWriter.Identity());
        for (int i = 0; i < 20001; i++) Add(buffer, Triangle(i));
        buffer.Flush(); Check(emitted.Count == 2 && emitted[0].TriangleCount == 20000 && emitted[1].TriangleCount == 1, "20000 boundary split");
        Check(Json.Encode(PackageWriter.Fields("positions", emitted[0].Positions, "indices", emitted[0].Indices, "normals", emitted[0].Normals, "uv", emitted[0].Uv)).Length < 24 * 1024 * 1024, "Geometry record exceeds writer limit");
    }

    private static object Replay(string path, bool compact, int componentCount, int facesPerComponent)
    {
        long comparedCorners = 0; double maximumWorldError = 0; long triangles = 0;
        int nodes, geometries; long bytes; Stopwatch timer = Stopwatch.StartNew();
        using (var writer = new PackageWriter(path))
        {
            List<object> componentNodes = null; int component = 0; int expectedFace = 0;
            Action<GeometryBatch> receive = delegate(GeometryBatch batch)
            {
                // Every callback triangle is independently checked against the
                // analytic replay coordinates; not against the old serializer.
                for (int triangle = 0; triangle < batch.TriangleCount; triangle++, expectedFace++) for (int corner = 0; corner < 3; corner++)
                {
                    int at = batch.Indices[triangle * 3 + corner]; double x = expectedFace * 3 + (corner == 1 ? 2 : 0), y = corner == 2 ? 3 : 0;
                    double[] actual = World(batch.Matrix, batch.Positions[at * 3], batch.Positions[at * 3 + 1], batch.Positions[at * 3 + 2]);
                    double[] expected = { x * Metres + component * 10, y * Metres, Metres };
                    for (int axis = 0; axis < 3; axis++) maximumWorldError = Math.Max(maximumWorldError, Math.Abs(actual[axis] - expected[axis]));
                    if (batch.Normals[at * 3] != 0 || batch.Normals[at * 3 + 1] != 0 || batch.Normals[at * 3 + 2] != 1 || batch.Uv[at * 2] != (corner == 1 ? 1 : 0) || batch.Uv[at * 2 + 1] != (corner == 2 ? 1 : 0)) throw new Exception("Replay normal/UV changed.");
                    comparedCorners++;
                }
                string geometry = writer.AddGeometry(batch.Positions, batch.Indices, batch.Normals, batch.Uv);
                componentNodes.Add(writer.AddNode(geometry, batch.Material, batch.Matrix, batch.TriangleCount)); triangles += batch.TriangleCount;
            };
            var buffer = compact ? new GeometryBatchBuffer(20000, Metres, receive) : null;
            for (component = 0; component < componentCount; component++)
            {
                componentNodes = new List<object>(); expectedFace = 0;
                double[] matrix = PackageWriter.Identity(); matrix[12] = component * 10;
                for (int face = 0; face < facesPerComponent; face++)
                {
                    GeometryVertex[] input = Triangle(face * 3);
                    if (compact) { buffer.Begin("default", matrix); Add(buffer, input); }
                    else
                    {
                        double[] p = new double[9], n = new double[9], uv = new double[6]; int[] indices = { 0, 1, 2 };
                        for (int corner = 0; corner < 3; corner++)
                        {
                            p[corner * 3] = (input[corner].X - input[0].X) * Metres; p[corner * 3 + 1] = (input[corner].Y - input[0].Y) * Metres; p[corner * 3 + 2] = (input[corner].Z - input[0].Z) * Metres;
                            n[corner * 3] = input[corner].Nx; n[corner * 3 + 1] = input[corner].Ny; n[corner * 3 + 2] = input[corner].Nz;
                            uv[corner * 2] = input[corner].U; uv[corner * 2 + 1] = input[corner].V;
                        }
                        double[] placed = (double[])matrix.Clone(); placed[12] += input[0].X * Metres; placed[13] += input[0].Y * Metres; placed[14] += input[0].Z * Metres;
                        receive(new GeometryBatch("default", placed, p, indices, n, uv));
                    }
                }
                if (compact) buffer.Flush();
                Check(expectedFace == facesPerComponent, "Replay source triangle count");
                writer.AddComponent(PackageWriter.Fields("Id", "source-" + component, "name", "Synthetic", "matrix", PackageWriter.Identity(), "Nodes", componentNodes), "Replay", 0, "Fixture");
            }
            writer.Complete(PackageWriter.Fields("schema", "Bright.Vision.Model/1", "scope", "synthetic-geometry-batching-replay"));
            nodes = writer.NodeCount; geometries = writer.GeometryCount; bytes = writer.ModelJsonBytes;
        }
        timer.Stop(); Check(maximumWorldError < 0.000000001, "Replay world geometry differs");
        return PackageWriter.Fields("mode", compact ? "compacted" : "one-node-per-face", "elapsedMs", timer.Elapsed.TotalMilliseconds,
            "sourceComponents", componentCount, "inputPolymeshes", componentCount * facesPerComponent, "triangles", triangles,
            "nodes", nodes, "geometries", geometries, "comparedCorners", comparedCorners, "maximumWorldErrorMetres", maximumWorldError,
            "modelJsonBytes", bytes, "zipBytes", new FileInfo(path).Length, "pendingArrayBudgetBytes", compact ? 20000 * 204 : 0);
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 1) throw new ArgumentException("Provide an existing output directory.");
            string directory = Path.GetFullPath(args[0]); Tests();
            var results = new List<object>();
            // Alternating order reduces fixed order bias. Both paths include
            // the same analytic geometry checks and the same production writer.
            for (int trial = 0; trial < 3; trial++)
            {
                bool first = trial % 2 == 1;
                results.Add(Replay(Path.Combine(directory, "trial-" + trial + (first ? "-compact.zip" : "-original.zip")), first, 400, 60));
                results.Add(Replay(Path.Combine(directory, "trial-" + trial + (first ? "-original.zip" : "-compact.zip")), !first, 400, 60));
            }
            Console.WriteLine(Json.Encode(PackageWriter.Fields("schema", "BV.GeometryBatch.Validation/1", "result", "PASS", "assertions", assertions,
                "runtime", Environment.Version.ToString(), "is64BitProcess", Environment.Is64BitProcess, "runs", results,
                "scope", "Synthetic small-face replay and standalone buffer invariants; excludes Revit tessellation and API costs; no whole-project speedup claim.")));
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
