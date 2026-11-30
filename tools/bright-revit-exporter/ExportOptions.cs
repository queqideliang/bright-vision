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
        internal const bool DefaultDialogFullEngineeringProperties = false;
        // Existing non-dialog callers request the original complete export.
        internal bool FullEngineeringProperties = true;
        internal BrightVision.Export.ExportForecastRequest ForecastRequest;
        internal BrightVision.Export.ExportForecastEstimate ForecastEstimate;
        // SCV conversion has a separate working-set/output contract from BV ZIP export.
        internal const long ScvMaximumOutputBytes = 512L * 1024 * 1024;
        internal const long ScvMemoryBytes = 4L * 1024 * 1024 * 1024;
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
