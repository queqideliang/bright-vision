using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Autodesk.Revit.DB;
using BrightVision.Export;
using BrightVision.Revit;

internal static class ExportMeshPipelineFixture
{
    private static int checks;
    private static double maxWorldError;
    private static void Check(bool value, string reason) { checks++; if (!value) throw new Exception(reason); }
    private static void Reject(Action action, string reason)
    { bool rejected = false; try { action(); } catch (InvalidDataException) { rejected = true; } Check(rejected, reason); }
    private static PolymeshTopology Mesh(int mode, int facets)
    {
        var value = new PolymeshTopology { DistributionOfNormals = (DistributionOfNormals)(mode % 3) };
        value.Points = new[] { new XYZ(100000, -0.0, 2), new XYZ(100002, 0, 2), new XYZ(100000, 3, 2), new XYZ(100000, 0, 4) };
        value.Normals = mode < 3 ? new[] { new XYZ(0, 0, 2), new XYZ(0, 3, 0), new XYZ(4, 0, 0), new XYZ(1, 2, 3) } :
            mode < 6 ? new[] { new XYZ(0, 0, 0) } : new XYZ[0];
        value.Uvs = mode % 2 == 0 ? new[] { new UV(-0.0, 0), new UV(1, 0), new UV(0, 1), new UV(.5, .5) } : new UV[0];
        value.Facets = Enumerable.Range(0, facets).Select(i => i % 3 == 0 ? new PolymeshFacet(0, 1, 2) :
            i % 3 == 1 ? new PolymeshFacet(0, 2, 3) : new PolymeshFacet(0, 0, 0)).ToArray();
        return value;
    }
    private static Transform Placement(int index)
    {
        double[] matrix = PackageWriter.Identity();
        matrix[12] = index * 10; matrix[13] = index * -4;
        if (index % 3 == 1) { matrix[0] = 0; matrix[1] = 1; matrix[4] = -1; matrix[5] = 0; }
        if (index % 3 == 2) { matrix[0] = -1; matrix[5] = 2; matrix[10] = .5; }
        return new Transform(matrix);
    }
    private static string Canonical(string zipPath)
    {
        var records = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var parser = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
        using (var file = File.OpenRead(zipPath)) using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (!(entry.FullName.StartsWith("geometries/") || entry.FullName.StartsWith("nodes/") || entry.FullName.StartsWith("components/"))) continue;
            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
            {
                string json = reader.ReadToEnd();
                // Re-encode parsed numbers/records so comparisons exclude ZIP
                // headers, timestamps, compression and unrelated manifests.
                records.Add(entry.FullName, Json.Encode(parser.DeserializeObject(json)));
            }
        }
        Check(records.Count >= 3, "Independent ZIP read must include geometry, nodes and components.");
        return String.Join("\n", records.Select(x => x.Key + "=" + x.Value).ToArray());
    }
    private static Dictionary<string, Dictionary<string, object>> Group(string zipPath, string prefix)
    {
        var records = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
        var parser = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
        using (var file = File.OpenRead(zipPath)) using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
        foreach (ZipArchiveEntry entry in zip.Entries.Where(x => x.FullName.StartsWith(prefix)))
        using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
        foreach (var pair in parser.Deserialize<Dictionary<string, Dictionary<string, object>>>(reader.ReadToEnd())) records.Add(pair.Key, pair.Value);
        return records;
    }
    private static void CompareReplay(string baseline, string reused)
    {
        var a = Group(baseline, "nodes/"); var b = Group(reused, "nodes/");
        var ag = Group(baseline, "geometries/"); var bg = Group(reused, "geometries/");
        Check(ag.Count == bg.Count, "Replay changed unique geometry count.");
        foreach (var geometry in ag) Check(Json.Encode(geometry.Value) == Json.Encode(bg[geometry.Key]), "Replay changed geometry positions, normals, UVs or indices.");
        Check(a.Count == b.Count, "Replay changed node count.");
        foreach (var pair in a)
        {
            var left = pair.Value; var right = b[pair.Key];
            Check((string)left["geometry"] == (string)right["geometry"] && (string)left["material"] == (string)right["material"], "Replay changed geometry or material ownership.");
            var lm = ((IList)left["matrix"]).Cast<object>().Select(Convert.ToDouble).ToArray();
            var rm = ((IList)right["matrix"]).Cast<object>().Select(Convert.ToDouble).ToArray();
            var positions = ((IList)ag[(string)left["geometry"]]["positions"]).Cast<object>().Select(Convert.ToDouble).ToArray();
            for (int at = 0; at < positions.Length; at += 3)
            for (int axis = 0; axis < 3; axis++)
            {
                double x = lm[axis]*positions[at]+lm[axis+4]*positions[at+1]+lm[axis+8]*positions[at+2]+lm[axis+12];
                double y = rm[axis]*positions[at]+rm[axis+4]*positions[at+1]+rm[axis+8]*positions[at+2]+rm[axis+12];
                double error = Math.Abs(x-y); maxWorldError = Math.Max(maxWorldError, error);
                Check(error <= 1e-9, "Replay changed a world vertex by more than 1e-9 metres.");
            }
            for (int i = 0; i < 12; i++) Check(Math.Abs(lm[i]-rm[i]) <= 1e-12, "Replay changed normal basis or affine layout.");
        }
        // Compare component identity and node ownership independently of node
        // transform roundoff; geometry/material arrays remain exact above.
        using (var az = ZipFile.OpenRead(baseline)) using (var bz = ZipFile.OpenRead(reused))
        foreach (var entry in az.Entries.Where(e => e.FullName.StartsWith("components/")))
        using (var ar = new StreamReader(entry.Open())) using (var br = new StreamReader(bz.GetEntry(entry.FullName).Open()))
            Check(ar.ReadToEnd() == br.ReadToEnd(), "Replay changed source component or node ownership.");
    }
    private static void RawComparison(string output)
    {
        for (int mode = 0; mode < 9; mode++)
        {
            string legacy = Path.Combine(output, "native-" + mode + ".zip"), flat = Path.Combine(output, "flat-" + mode + ".zip");
            foreach (bool copy in new[] { false, true })
            using (var writer = new PackageWriter(copy ? flat : legacy))
            {
                var context = new ExportMeshPipelineSlice(writer, null);
                context.Begin(new Document(), new Element(1, "source"), Placement(mode));
                PolymeshTopology mesh = Mesh(mode, mode == 8 ? 20003 : 9);
                if (copy) context.OnPolymesh(mesh); else context.LegacyMesh(mesh);
                context.End(); Check(context.Balanced, "Raw traversal stacks must balance.");
                Check(writer.TriangleCount == (mode == 8 ? 20003 : 9), "Raw triangle count changed.");
                writer.Complete(PackageWriter.Fields("scope", "offline-native-vs-flat"));
            }
            Check(Canonical(legacy) == Canonical(flat), "Exact raw/flat ZIP record mismatch in case " + mode);
        }
    }
    private static InstanceReusePlan Plan(Document doc, Element[] elements, PolymeshTopology mesh, bool nested)
    {
        using (var planner = new RevitInstancePlanner(doc, new View3D(), new ExportOptions(),
            delegate(Document d, MaterialNode m) { return m.Name; }, delegate { return false; }, delegate { }, delegate { return false; }, null))
        {
            planner.Start();
            foreach (Element element in elements)
            {
                planner.OnElementBegin(element.Id); planner.OnMaterial(new MaterialNode("default"));
                var instance = new InstanceNode(12, Transform.Identity); planner.OnInstanceBegin(instance);
                if (nested) planner.OnInstanceBegin(new InstanceNode(13, Placement(1)));
                planner.OnMaterial(new MaterialNode("red")); planner.OnPolymesh(mesh);
                if (nested) planner.OnInstanceEnd(new InstanceNode(13, Placement(1)));
                planner.OnInstanceEnd(instance); planner.OnElementEnd(element.Id);
            }
            planner.Finish(); Check(planner.OutputTriangles == (long)mesh.NumberOfFacets * elements.Length, "Preparation triangle accounting changed.");
            Check(planner.Plan.Count == elements.Length, "Each source placement must have a plan.");
            return planner.Plan;
        }
    }
    private static string WriteInstances(string path, Document doc, Element[] elements, PolymeshTopology mesh, InstanceReusePlan plan, bool nested, int offset)
    {
        using (var writer = new PackageWriter(path))
        {
            writer.AddMaterial("red", PackageWriter.Fields("color", "#ff0000"));
            var context = new ExportMeshPipelineSlice(writer, plan);
            for (int i = 0; i < elements.Length; i++)
            {
                context.Begin(doc, elements[i], Placement(i + offset)); context.SetMaterial("default");
                var instance = new InstanceNode(12, Transform.Identity);
                RenderNodeAction action = context.OnInstanceBegin(instance);
                Check(action == (plan != null && i > 0 ? RenderNodeAction.Skip : RenderNodeAction.Proceed), "Unexpected main-pass reuse decision.");
                if (action == RenderNodeAction.Proceed)
                {
                    if (nested) context.OnInstanceBegin(new InstanceNode(13, Placement(1)));
                    context.SetMaterial("red"); context.OnPolymesh(mesh);
                    if (nested) context.OnInstanceEnd(new InstanceNode(13, Placement(1)));
                }
                else
                {
                    Reject(delegate { context.OnPolymesh(mesh); }, "Geometry after Skip must be rejected.");
                    Reject(delegate { context.RejectChildren(); }, "Metadata callbacks after Skip must be rejected.");
                }
                context.OnInstanceEnd(instance);
                Check(context.CurrentMaterial == "red", "Replay must restore final native material state.");
                context.End(); Check(context.Balanced, "Replayed callback stacks must balance.");
            }
            Check(context.VerificationFailures == 0, "First-writer fingerprint did not match actual preparation.");
            Check(context.ReplayedTriangles == (plan == null ? 0 : (long)(elements.Length - 1) * mesh.NumberOfFacets), "Replayed triangle accounting changed.");
            Check(writer.TriangleCount == (long)elements.Length * mesh.NumberOfFacets, "Final writer triangle count changed.");
            Check(writer.ComponentCount == elements.Length, "Source component identity was merged.");
            writer.Complete(PackageWriter.Fields("scope", "offline-instance-main-slice"));
        }
        return path;
    }
    private static void ReuseComparison(string output, bool nested, int offset)
    {
        var doc = new Document(); var elements = Enumerable.Range(1, 4).Select(i => new Element(i, "element-" + i)).ToArray();
        foreach (Element element in elements) doc.Elements.Add(element.Id.IntegerValue, element);
        var mesh = Mesh(0, 24); InstanceReusePlan plan = Plan(doc, elements, mesh, nested);
        string prefix = (nested ? "nested" : "root") + "-" + offset;
        string baseline = WriteInstances(Path.Combine(output, prefix + "-baseline.zip"), doc, elements, mesh, null, nested, offset);
        string reused = WriteInstances(Path.Combine(output, prefix + "-reused.zip"), doc, elements, mesh, plan, nested, offset);
        CompareReplay(baseline, reused);
    }
    private static void VerificationFallback(string output)
    {
        var doc = new Document(); var elements = Enumerable.Range(1, 4).Select(i => new Element(i, "guard-" + i)).ToArray();
        foreach (Element element in elements) doc.Elements.Add(element.Id.IntegerValue, element);
        var original = Mesh(0, 24); var plan = Plan(doc, elements, original, false);
        using (var writer = new PackageWriter(Path.Combine(output, "verification-fallback.zip")))
        {
            writer.AddMaterial("red", PackageWriter.Fields("color", "#ff0000"));
            var context = new ExportMeshPipelineSlice(writer, plan);
            for (int i = 0; i < elements.Length; i++)
            {
                context.Begin(doc, elements[i], Placement(i)); context.SetMaterial(i == 1 ? "blue" : "default");
                var node = new InstanceNode(12, Transform.Identity);
                var action = context.OnInstanceBegin(node);
                Check(action == (i == 3 ? RenderNodeAction.Skip : RenderNodeAction.Proceed), "Unverified geometry or starting material entered the replay cache.");
                if (action == RenderNodeAction.Proceed) { context.SetMaterial("red"); context.OnPolymesh(i == 0 ? Mesh(1, 24) : original); }
                context.OnInstanceEnd(node); context.End();
                if (i < 2) Check(context.CacheEntries == 0, "Fingerprint/material mismatch must not retain a template.");
            }
            Check(context.VerificationFailures == 2, "Both geometry and starting-material mismatches must be reported.");
            Check(context.ReplayedTriangles == 24, "Only the verified final placement should replay.");
            Check(writer.ComponentCount == 4 && writer.TriangleCount == 96, "Fallback dropped source metadata or geometry.");
            writer.Complete(PackageWriter.Fields("scope", "offline-verification-fallback"));
        }
        var other = new Document();
        using (var writer = new PackageWriter(Path.Combine(output, "other-document.zip")))
        {
            var context = new ExportMeshPipelineSlice(writer, plan);
            foreach (var element in elements)
            {
                context.Begin(other, element, Transform.Identity); context.SetMaterial("default");
                var node = new InstanceNode(12, Transform.Identity);
                Check(context.OnInstanceBegin(node) == RenderNodeAction.Proceed, "Different document reused a plan despite identical element/symbol IDs.");
                context.OnPolymesh(original); context.OnInstanceEnd(node); context.End();
            }
            Check(context.CacheEntries == 0 && context.ReplayedTriangles == 0, "Foreign-document traversal populated a verified cache.");
            writer.Complete(PackageWriter.Fields("scope", "offline-document-isolation"));
        }
    }
    private static void Cancellation(string output)
    {
        string path = Path.Combine(output, "cancelled.zip"); bool rejected = false;
        using (var writer = new PackageWriter(path))
        {
            var context = new ExportMeshPipelineSlice(writer, null);
            context.Begin(new Document(), new Element(1, "cancel"), Transform.Identity); context.Cancel = true;
            try { context.OnPolymesh(Mesh(0, 3)); } catch (OperationCanceledException) { rejected = true; }
        }
        Check(rejected && !File.Exists(path), "Cancelled mesh must not publish a partial model ZIP.");
        Check(Directory.GetFiles(output, ".cancelled.zip.bright-*.tmp").Length == 0, "Cancelled fixture left staging files.");
    }
    private static int Main(string[] args)
    {
        try
        {
        RawComparison(args[0]);
        foreach (int offset in new[] { 0, 2 }) { ReuseComparison(args[0], false, offset); ReuseComparison(args[0], true, offset); }
        VerificationFallback(args[0]); Cancellation(args[0]);
        File.WriteAllText(Path.Combine(args[0], "fixture-report.json"), Json.Encode(PackageWriter.Fields(
            "result", "PASS", "checks", checks, "rawCases", 9, "instanceCases", 4, "negativeCases", 4, "maximumWorldErrorMetres", maxWorldError,
            "nativeHostExecuted", false, "scope", "Exact extracted production geometry/replay members with value API substitutes, production planner, cache, batching and ZIP writer; excludes full metadata and Revit renderer.")), new UTF8Encoding(false));
        Console.WriteLine("PASS: " + checks + " checks; exact raw/flat records and replay world-vertex equivalence."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
