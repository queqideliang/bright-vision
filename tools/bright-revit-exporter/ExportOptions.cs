using System;
using System.IO;
using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace BrightVision.Revit
{
    // These switches describe work performed by the independent exporter. They
    // are never forwarded to another add-in or used to load a vendor assembly.
    internal sealed class ExportOptions
    {
        internal string ModelName;
        internal string OutputPath;
        internal View3D View;
        internal bool ExportScv;
        internal bool ScvOnly;
        internal bool StoreTemporaryPackage;
        internal long ScvOutputLimit = ScvMaximumOutputBytes;
        internal long ScvMemoryLimit = ScvMemoryBytes;
        // Never derive the scratch destination from the user's .zip file.
        internal string CreatePackagePath()
        {
            if (!ScvOnly) return OutputPath;
            if (!ExportScv || Include2DViews || !string.Equals(System.IO.Path.GetExtension(OutputPath), ".scv", System.StringComparison.OrdinalIgnoreCase))
                throw new System.InvalidOperationException("仅 SCV 模式不支持二维附件，且需要独立的 .scv 目标。");
            return Path.Combine(Path.GetDirectoryName(OutputPath), ".bv-" + Path.GetRandomFileName(), Path.ChangeExtension(Path.GetFileName(OutputPath), ".zip"));
        }
        internal const bool DefaultDialogFullEngineeringProperties = false;
        // Existing non-dialog callers request the original complete export.
        internal bool FullEngineeringProperties = true;
        internal BrightVision.Export.ExportForecastRequest ForecastRequest;
        internal BrightVision.Export.ExportForecastEstimate ForecastEstimate;
        // SCV conversion has a separate working-set/output contract from BV ZIP export.
        internal const long ScvMaximumOutputBytes = 0xfffffffeL;
        internal const long ScvMemoryBytes = 16L * 1024 * 1024 * 1024;
        // Keep the original basename inside SCV. Remove only our own committed
        // file and an empty staging directory, never other files in that folder.
        internal static string PrepareStage(string path)
        {
            string folder = Path.GetDirectoryName(path);
            if (Directory.Exists(folder) || File.Exists(folder)) throw new IOException("暂存路径发生冲突，请重试。");
            Directory.CreateDirectory(folder);
            return path;
        }
        internal static string ClearStage(ref string stage, bool committed)
        {
            string path = stage;
            if (path == null) return "";
            stage = null;
            string folder = Path.GetDirectoryName(path);
            try
            {
                if (!Path.GetFileName(folder).StartsWith(".bv-", StringComparison.Ordinal)
                    || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new IOException("临时目录已改变。");
                if (committed) File.Delete(path);
                Directory.Delete(folder, false);
                return "";
            }
            catch (Exception error) { return "\n暂存清理未完成，请检查 " + folder + "：" + error.Message; }
        }
        internal bool IncludeTextures = true;
        internal bool IncludeSystemTree = true;
        internal bool IncludeSpaceTree = true;
        internal bool IncludeDisciplineTree = true;
        internal bool IncludeCadLinks = true;
        internal bool IncludeGrids;
        internal bool Include2DViews;
        internal bool FastCompression = true;
        internal bool OptimizeMeshes = true;
        // The full analysis traversal is opt-in: count its preparation time
        // when deciding whether it helps a particular model. Normal export
        // uses the single-pass native-face result cache without that traversal.
        internal bool ReuseInstances;
        // Non-dialog callers retain JSON unless they select bv-geometry-v1.
        internal bool BinaryGeometry;
        // null selects the hardware-derived policy; explicit byte limits also
        // support non-UI automation up to 1 TiB ZIP / 8 TiB expanded data.
        internal long? MaximumZipBytes;
        internal long? MaximumUncompressedBytes = null;
        // null leaves Revit's export-node tessellation unchanged; positive 1..15
        // explicitly controls curved mesh subdivision, never native quantities.
        internal int? TessellationLevel;
        internal IList<ElementId> Views2D = new List<ElementId>();
    }
}
