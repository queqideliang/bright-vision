using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Web.Script.Serialization;
using BrightVision.Export;

internal static class LargePolymeshReplayFixture
{
    private const int Components = 1001;
    private const int FacesPerComponent = 2000;
    private const double Metres = 0.3048;
    private static long checkedCorners;
    private static double maxError;

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Near(double expected, double actual)
    {
        double error = Math.Abs(expected - actual);
        if (error > maxError) maxError = error;
        if (error > 0.000000001) throw new Exception("Independent analytic world-coordinate comparison failed.");
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 1) throw new ArgumentException("Expected a new output directory.");
            string directory = Path.GetFullPath(args[0]), zipPath = Path.Combine(directory, "two-million-callbacks.zip");
            if (File.Exists(zipPath)) throw new IOException("Replay preserves existing output; choose a new directory.");
            long inputCallbacks = 0, emittedTriangles = 0;
            int component = 0, expectedFace = 0;
            List<object> currentNodes = null;
            int nodes, geometries; long writerTriangles, jsonBytes;
            GeometryBatchBuffer buffer;
            Stopwatch timer = Stopwatch.StartNew();
            using (PackageWriter writer = new PackageWriter(zipPath))
            {
                buffer = new GeometryBatchBuffer(20000, Metres, delegate(GeometryBatch batch)
                {
                    Check(currentNodes != null, "Mesh emitted outside a source component.");
                    Check(batch.Material == "default", "Material identity changed.");
                    int direction = component % 2 == 0 ? 1 : -1;
                    for (int face = 0; face < batch.TriangleCount; face++, expectedFace++)
                    for (int corner = 0; corner < 3; corner++)
                    {
                        int at = batch.Indices[face * 3 + corner];
                        double x = batch.Positions[at * 3], y = batch.Positions[at * 3 + 1], z = batch.Positions[at * 3 + 2];
                        double expectedX = direction * (expectedFace * 3 + (corner == 1 ? 2 : 0)) * Metres + component * 10;
                        double expectedY = (corner == 2 ? 3 : 0) * Metres, expectedZ = Metres;
                        Near(expectedX, batch.Matrix[0] * x + batch.Matrix[4] * y + batch.Matrix[8] * z + batch.Matrix[12]);
                        Near(expectedY, batch.Matrix[1] * x + batch.Matrix[5] * y + batch.Matrix[9] * z + batch.Matrix[13]);
                        Near(expectedZ, batch.Matrix[2] * x + batch.Matrix[6] * y + batch.Matrix[10] * z + batch.Matrix[14]);
                        Check(at >= 0 && at < batch.Positions.Length / 3, "Triangle corner index out of range.");
                        Check(batch.Normals[at * 3] == 0 && batch.Normals[at * 3 + 1] == 0 && batch.Normals[at * 3 + 2] == 1, "Normals changed.");
                        Check(batch.Uv[at * 2] == (corner == 1 ? 1 : 0) && batch.Uv[at * 2 + 1] == (corner == 2 ? 1 : 0), "UV seam values changed.");
                        checkedCorners++;
                    }
                    string geometry = writer.AddGeometry(batch.Positions, batch.Indices, batch.Normals, batch.Uv);
                    currentNodes.Add(writer.AddNode(geometry, batch.Material, batch.Matrix, batch.TriangleCount));
                    emittedTriangles += batch.TriangleCount;
                });
                for (component = 0; component < Components; component++)
                {
                    currentNodes = new List<object>(); expectedFace = 0;
                    double[] matrix = PackageWriter.Identity(); matrix[0] = component % 2 == 0 ? 1 : -1; matrix[12] = component * 10;
                    for (int face = 0; face < FacesPerComponent; face++)
                    {
                        // One Begin and one triangle stand for each individual
                        // small OnPolymesh callback; no callback list is retained.
                        buffer.Begin("default", matrix);
                        buffer.AddTriangle(new GeometryVertex(face * 3, 0, 1, 0, 0, 1, 0, 0),
                            new GeometryVertex(face * 3 + 2, 0, 1, 0, 0, 1, 1, 0),
                            new GeometryVertex(face * 3, 3, 1, 0, 0, 1, 0, 1));
                        inputCallbacks++;
                    }
                    // Required semantic boundary: two source components never
                    // share one node even when their mesh data is deduplicated.
                    buffer.Flush();
                    Check(expectedFace == FacesPerComponent && currentNodes.Count == 1, "Component boundaries or triangle totals changed.");
                    writer.AddComponent(PackageWriter.Fields("Id", "source-" + component, "name", "Synthetic source " + component,
                        "matrix", PackageWriter.Identity(), "Nodes", currentNodes), "Replay", 0, "Synthetic");
                }
                Check(inputCallbacks > 2000000, "Replay did not cross the original node-limit input scale.");
                Check(inputCallbacks == emittedTriangles && writer.TriangleCount == inputCallbacks && buffer.AcceptedTriangles == inputCallbacks, "Triangles were dropped or duplicated.");
                Check(writer.NodeCount == Components && writer.ComponentCount == Components, "Semantic identities were merged or lost.");
                Check(writer.GeometryCount == 1, "Repeated geometry did not share a mesh.");
                writer.Complete(PackageWriter.Fields("schema", "Bright.Vision.Model/1", "scope", "synthetic-over-two-million-polymesh-callbacks"));
                nodes = writer.NodeCount; geometries = writer.GeometryCount; writerTriangles = writer.TriangleCount; jsonBytes = writer.ModelJsonBytes;
            }
            timer.Stop();
            long zipBytes = new FileInfo(zipPath).Length;
            Check(zipBytes < 4 * 1024 * 1024, "Replay accidentally created a large ZIP.");
            int readComponents = 0, readNodes = 0; long readTriangles = 0;
            HashSet<string> nodeIds = new HashSet<string>(StringComparer.Ordinal), componentIds = new HashSet<string>(StringComparer.Ordinal);
            List<string> componentReferences = new List<string>();
            JavaScriptSerializer parser = new JavaScriptSerializer(); parser.MaxJsonLength = 16 * 1024 * 1024;
            using (FileStream file = File.OpenRead(zipPath))
            using (ZipArchive zip = new ZipArchive(file, ZipArchiveMode.Read))
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                if (!entry.FullName.StartsWith("nodes/", StringComparison.Ordinal) && !entry.FullName.StartsWith("components/", StringComparison.Ordinal) && entry.FullName != "manifest.json") continue;
                string text; using (StreamReader reader = new StreamReader(entry.Open(), Encoding.UTF8)) text = reader.ReadToEnd();
                if (entry.FullName.StartsWith("nodes/", StringComparison.Ordinal))
                {
                    Dictionary<string, object> group = parser.Deserialize<Dictionary<string, object>>(text);
                    foreach (string id in group.Keys) { Check(nodeIds.Add(id), "Duplicate node in written ZIP."); readNodes++; }
                }
                else if (entry.FullName.StartsWith("components/", StringComparison.Ordinal))
                {
                    object[] rows = parser.Deserialize<object[]>(text);
                    foreach (Dictionary<string, object> row in rows)
                    {
                        string id = (string)row["Id"]; Check(componentIds.Add(id), "Duplicate source component in written ZIP.");
                        int ordinal = Int32.Parse(id.Substring("source-".Length));
                        System.Collections.IList refs = (System.Collections.IList)row["Nodes"];
                        Check(refs.Count == 1 && (string)refs[0] == "n-" + (ordinal + 1).ToString("D9"), "Written component-to-node association changed.");
                        componentReferences.Add((string)refs[0]); readComponents++;
                    }
                }
                else
                {
                    Dictionary<string, object> manifest = parser.Deserialize<Dictionary<string, object>>(text);
                    readTriangles = Convert.ToInt64(manifest["placedTriangles"]);
                    Check(Convert.ToInt32(manifest["components"]) == Components && Convert.ToInt32(manifest["nodes"]) == Components, "Written manifest identity counts differ.");
                }
            }
            foreach (string id in componentReferences) Check(nodeIds.Contains(id), "Written component references a missing node.");
            Check(readComponents == Components && readNodes == Components && readTriangles == inputCallbacks, "Independent ZIP read totals differ.");
            Check(Directory.GetFiles(directory, ".two-million-callbacks.zip.bright-*.tmp").Length == 0, "Successful replay retained temporary data.");
            File.WriteAllText(Path.Combine(directory, "report.json"), Json.Encode(PackageWriter.Fields(
                "schema", "BV.LargePolymeshReplay/1", "result", "PASS", "inputPolymeshes", inputCallbacks,
                "sourceComponents", Components, "trianglesPerSourceComponent", FacesPerComponent, "outputNodes", nodes,
                "uniqueGeometries", geometries, "placedTriangles", writerTriangles, "checkedWorldCorners", checkedCorners,
                "maximumWorldErrorMetres", maxError, "peakPendingTriangles", buffer.PeakPendingTriangles,
                "inputVertices", buffer.InputVertices, "outputVertices", buffer.OutputVertices, "vertexWeldMilliseconds", buffer.VertexWeldMilliseconds,
                "retainedBufferArrayBytes", buffer.RetainedArrayBytes, "modelJsonBytes", jsonBytes, "zipBytes", zipBytes,
                "independentlyReadComponents", readComponents, "independentlyReadNodes", readNodes,
                "independentlyReadPlacedTriangles", readTriangles, "elapsedMilliseconds", timer.Elapsed.TotalMilliseconds,
                "legacyNodeCountInferredFromOneNodePerCallback", inputCallbacks, "legacyFullZipActuallyProduced", false,
                "revitLoaded", false, "scope", "Actual 2,002,000 synthetic callback replay through production batching and writer; excludes Revit tessellation and parameter API cost; not a real-project speedup claim.")), new UTF8Encoding(false));
            Console.WriteLine("PASS: " + inputCallbacks + " callbacks -> " + nodes + " nodes; " + checkedCorners + " corners checked; ZIP " + zipBytes + " bytes.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
