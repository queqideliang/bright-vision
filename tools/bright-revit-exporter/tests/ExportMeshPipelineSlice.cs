// Test harness only. The runner injects exact production member bodies.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Autodesk.Revit.DB;
using BrightVision.Export;

namespace BrightVision.Revit
{
    internal sealed class ExportMeshPipelineSlice
    {
        private const double Metres = .3048;
        private readonly PackageWriter writer;
        private readonly GeometryBatchBuffer geometryBatch;
        private readonly RevitMeshStream meshStream;
        private readonly InstanceGeometryCache instanceGeometry = new InstanceGeometryCache();
        private readonly Stack<ElementFrame> elements = new Stack<ElementFrame>();
        private readonly Stack<InstanceFrame> instanceFrames = new Stack<InstanceFrame>();
        private readonly Stack<Transform> transforms = new Stack<Transform>();
        private Transform transform = Transform.Identity, instanceRelative = Transform.Identity;
        private Transform matrixSource;
        private double[] matrixValues;
        private long matrixRequests, matrixConversions;
        // Observational fields used by the current extracted production members.
        private long cbInstanceBeginCalls, cbInstanceBeginTicks, cbInstanceEndCalls, cbInstanceEndTicks;
        private long cbFaceBeginCalls, cbFaceBeginTicks, cbFaceEndCalls, cbFaceEndTicks, cbPolymeshCalls, cbPolymeshTicks;
        private long appendNativeCalls, appendNativeTicks, appendNativeArraysNormalsTicks, appendNativeCornerBatchTicks;
        private long appendNativeArrayReadTicks, appendNativeSetupTicks, appendNativeNormalTicks;
        private long appendMeshCalls, appendMeshTicks, writeBatchCalls, writeBatchTicks;
        private ElementFrame geometryOwner;
        private InstanceReusePlan instancePlan;
        private string material = "default";
        private long replayedNodes, replayedTriangles, instanceVerificationFailures, inputPolymeshes;
        internal bool Cancel;
        internal long ReplayedTriangles { get { return replayedTriangles; } }
        internal long ReplayedNodes { get { return replayedNodes; } }
        internal long VerificationFailures { get { return instanceVerificationFailures; } }
        internal int CacheEntries { get { return instanceGeometry.EntryCount; } }
        internal string CurrentMaterial { get { return material; } }
        internal bool Balanced { get { return elements.Count == 0 && instanceFrames.Count == 0 && transforms.Count == 0; } }
        internal ExportMeshPipelineSlice(PackageWriter writer, InstanceReusePlan plan)
        {
            this.writer = writer; instancePlan = plan;
            geometryBatch = new GeometryBatchBuffer(20000, Metres, WriteGeometryBatch);
            meshStream = new RevitMeshStream(false, null, delegate { return material; }, delegate { return false; },
                AppendMesh, delegate(PolymeshTopology mesh) { InvalidateInstanceCapture(); AppendNativeMesh(mesh); });
        }
        // Only host/metadata boundaries are substituted. Geometry, cache capture,
        // replay, batching, fingerprinting and package writes use production code.
        internal void Begin(Document doc, Element element, Transform world)
        {
            meshStream.Flush(); InvalidateInstanceCapture(); FlushGeometry(); transform = world;
            elements.Push(new ElementFrame { Document = doc, Element = element, Id = element.UniqueId,
                LinkScope = "root", SourceOccurrence = 0, Nodes = new List<object>() });
        }
        internal void End()
        {
            meshStream.Flush(); FlushGeometry(); ElementFrame frame = elements.Pop();
            writer.AddComponent(PackageWriter.Fields("Id", frame.Id, "name", frame.Id, "Nodes", frame.Nodes), "test", 0, "test");
        }
        internal void SetMaterial(string value) { EnsureNotReplayed(); material = value; }
        internal void LegacyMesh(PolymeshTopology value) { AppendNativeMesh(value); }
        internal void RejectChildren() { InvalidateInstanceCapture(); }
        public bool IsCanceled() { return Cancel; }
        private void ReportProgress(string stage, bool force) { }

        /*PRODUCTION_MEMBERS*/
    }
}
