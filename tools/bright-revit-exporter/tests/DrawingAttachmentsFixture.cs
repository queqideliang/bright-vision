using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.Revit.DB;
using BrightVision.Export;
using BrightVision.Revit;

namespace Autodesk.Revit.DB
{
    public sealed class ElementId
    {
        internal readonly int Value;
        internal ElementId(int value) { Value = value; }
    }
    public class View
    {
        internal string UniqueId, Name, ViewType;
        internal bool IsTemplate, CanBePrinted = true;
    }
    public sealed class View3D : View { }
    public sealed class DWGExportOptions : IDisposable
    {
        internal bool MergedViews;
        public void Dispose() { }
    }
    public sealed class Document
    {
        internal readonly Dictionary<int, View> Views = new Dictionary<int, View>();
        internal int ReadCalls, ExportCalls;
        internal bool ExportSucceeds = true;
        internal List<ElementId> ExportedIds;
        internal object GetElement(ElementId id) { ReadCalls++; return Views[id.Value]; }
        internal bool Export(string directory, string name, List<ElementId> ids, DWGExportOptions options)
        {
            ExportCalls++;
            if (!options.MergedViews) throw new Exception("Selected DWG export must use MergedViews.");
            ExportedIds = new List<ElementId>(ids);
            if (ExportSucceeds) File.WriteAllText(Path.Combine(directory, name + ".dwg"), "fixture drawing");
            return ExportSucceeds;
        }
    }
}

namespace BrightVision.Export
{
    internal sealed class PackageWriter
    {
        internal readonly List<string> Files = new List<string>(), Warnings = new List<string>();
        internal readonly Dictionary<string, object> Metadata = new Dictionary<string, object>();
        internal static Dictionary<string, object> Fields(params object[] pairs)
        {
            var result = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2) result.Add((string)pairs[i], pairs[i + 1]);
            return result;
        }
        internal void AddJsonFile(string path, object data) { Metadata.Add(path, data); }
        internal void AddFile(string path, string source)
        {
            if (File.ReadAllText(source) != "fixture drawing") throw new Exception("Drawing bytes changed.");
            Files.Add(path);
        }
    }
}

internal static class DrawingAttachmentsFixture
{
    private static int checks;
    private static void Check(bool condition, string message)
    { checks++; if (!condition) throw new Exception(message); }
    private static ExportAttachments Create(string output, params ElementId[] ids)
    {
        return new ExportAttachments {
            writer = new PackageWriter(),
            options = new ExportOptions {
                OutputPath = Path.Combine(output, "model.zip"), Views2D = new List<ElementId>(ids),
                IncludeSystemTree = false, IncludeSpaceTree = false, IncludeDisciplineTree = false,
                IncludeTextures = false, IncludeCadLinks = false
            }
        };
    }
    private static void ExpectInvalid(Action action, string message)
    {
        try { action(); } catch (InvalidDataException) { Check(true, message); return; }
        throw new Exception(message);
    }
    public static void Main(string[] args)
    {
        string output = Path.GetFullPath(args[0]);
        var plan = new ElementId(1);
        var section = new ElementId(2);
        var document = new Document();
        document.Views.Add(1, new View { UniqueId = "plan", Name = "一层平面", ViewType = "FloorPlan" });
        document.Views.Add(2, new View { UniqueId = "section", Name = "剖面", ViewType = "Section" });
        document.Views.Add(3, new View3D { UniqueId = "3d", Name = "三维", ViewType = "ThreeD" });

        ExportAttachments disabled = Create(output, plan, new ElementId(3));
        disabled.Write(document);
        Check(document.ReadCalls == 0 && document.ExportCalls == 0, "Disabled drawings must not read selected views or call DWG export.");
        Check(disabled.writer.Files.Count == 0 && disabled.writer.Metadata.Count == 0, "Disabled drawings must not create attachments or drawing metadata.");
        Check(Directory.GetDirectories(output, ".bv-drawings-*").Length == 0, "Disabled drawings must not create a staging directory.");

        ExportAttachments enabled = Create(output, section, plan, section);
        enabled.options.Include2DViews = true;
        enabled.Write(document);
        Check(document.ExportCalls == 1 && document.ExportedIds.Count == 2, "Enabled drawings export exactly the selected unique views.");
        Check(document.ExportedIds[0] == section && document.ExportedIds[1] == plan, "Selected view order is preserved.");
        Check(enabled.writer.Files.Count == 1 && enabled.writer.Files[0] == "drawings/BV.dwg", "Produced DWG is packaged under drawings.");
        var metadata = (Dictionary<string, object>)enabled.writer.Metadata["metadata/drawings.json"];
        Check((int)metadata["files"] == 1 && ((List<object>)metadata["views"]).Count == 2, "Drawing metadata contains the selected views and actual file count.");
        Check(Directory.GetDirectories(output, ".bv-drawings-*").Length == 0, "Successful DWG export cleans its staging directory.");

        ExportAttachments missing = Create(output);
        missing.options.Include2DViews = true;
        ExpectInvalid(delegate { missing.Write(document); }, "Enabled drawings require a selection.");
        ExportAttachments invalid = Create(output, new ElementId(3));
        invalid.options.Include2DViews = true;
        ExpectInvalid(delegate { invalid.Write(document); }, "A 3D view cannot enter the drawing export path.");
        Check(document.ExportCalls == 1, "Invalid selections never call native export.");
        document.ExportSucceeds = false;
        ExportAttachments failure = Create(output, plan);
        failure.options.Include2DViews = true;
        ExpectInvalid(delegate { failure.Write(document); }, "A false DWG result aborts packaging.");
        Check(failure.writer.Files.Count == 0 && failure.writer.Metadata.Count == 0, "Failed DWG export writes no drawing records.");
        Check(Directory.GetDirectories(output, ".bv-drawings-*").Length == 0, "Failed DWG export cleans its staging directory.");
        Console.WriteLine("Passed " + checks + " drawing attachment assertions.");
    }
}
