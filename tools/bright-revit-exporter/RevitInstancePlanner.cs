using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Revit.DB;
using BrightVision.Export;

namespace BrightVision.Revit
{
    // Hash the actual value stream used by the writer, including normals, UVs,
    // materials and nested transforms. No inference from TypeId or face-reference
    // hashes is needed to decide whether two placements can share geometry.
    internal sealed class InstanceMeshFingerprint : IDisposable
    {
        private readonly SHA256 sha = SHA256.Create();
        private readonly byte[] buffer = new byte[32768];
        private bool ended;
        internal long Triangles { get; private set; }
        internal InstanceMeshFingerprint(string symbol, string startingMaterial)
        { Text("BV.InstanceMeshStream/1"); Text(symbol); Text(startingMaterial); }
        private void Bytes(byte[] data, int count) { sha.TransformBlock(data, 0, count, data, 0); }
        private void Integer(int value)
        { buffer[0] = (byte)value; buffer[1] = (byte)(value >> 8); buffer[2] = (byte)(value >> 16); buffer[3] = (byte)(value >> 24); Bytes(buffer, 4); }
        private void Text(string value)
        { byte[] data = Encoding.UTF8.GetBytes(value ?? ""); Integer(data.Length); if (data.Length != 0) Bytes(data, data.Length); }
        private void Array(Array value, int bytesPerValue)
        {
            Integer(value.Length); int length = checked(value.Length * bytesPerValue);
            for (int at = 0; at < length; at += buffer.Length)
            { int n = Math.Min(buffer.Length, length - at); Buffer.BlockCopy(value, at, buffer, 0, n); Bytes(buffer, n); }
        }
        internal void Add(ExportMeshData mesh, string material, double[] relativeTransform)
        {
            if (ended) throw new InvalidOperationException("Fingerprint has ended.");
            Text(material); Array(relativeTransform, 8); Integer((int)mesh.NormalDistribution);
            Array(mesh.Positions, 8); Array(mesh.Normals, 8); Array(mesh.Uv, 8); Array(mesh.Indices, 4);
            Triangles = checked(Triangles + mesh.TriangleCount);
        }
        internal string Finish(string finalMaterial)
        {
            if (ended) throw new InvalidOperationException("Fingerprint has ended.");
            Text(finalMaterial); sha.TransformFinalBlock(new byte[0], 0, 0); ended = true;
            return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
        }
        public void Dispose() { ended = true; sha.Dispose(); }
    }

    internal sealed class InstancePlanEntry
    {
        internal readonly string Signature, StartingMaterial, Symbol;
        internal readonly long Triangles;
        internal InstancePlanEntry(string signature, string startingMaterial, string symbol, long triangles)
        { Signature = signature; StartingMaterial = startingMaterial; Symbol = symbol; Triangles = triangles; }
    }

    internal sealed class InstanceReusePlan
    {
        private readonly Dictionary<DocumentCacheKey, InstancePlanEntry> entries = new Dictionary<DocumentCacheKey, InstancePlanEntry>();
        private readonly HashSet<DocumentCacheKey> ambiguous = new HashSet<DocumentCacheKey>();
        private const long MaximumBytes = 256L * 1024 * 1024;
        internal long RetainedBytes { get; private set; }
        internal long RejectedBudget { get; private set; }
        internal long RejectedAmbiguous { get; private set; }
        internal int Count { get { return entries.Count; } }
        internal static string PlacementKey(string uniqueId, string linkScope, int occurrence, int rootOrdinal)
        { return uniqueId + "|" + linkScope + "|" + occurrence.ToString(CultureInfo.InvariantCulture) + "|" + rootOrdinal.ToString(CultureInfo.InvariantCulture); }
        internal bool TryGet(Document doc, string uid, string link, int occurrence, int ordinal, out InstancePlanEntry entry)
        { return entries.TryGetValue(new DocumentCacheKey(doc, PlacementKey(uid, link, occurrence, ordinal)), out entry); }
        internal void Add(Document doc, string uid, string link, int occurrence, int ordinal, InstancePlanEntry entry)
        {
            string key = PlacementKey(uid, link, occurrence, ordinal);
            long cost = 384L + key.Length * 2L + entry.Signature.Length * 2L + entry.StartingMaterial.Length * 2L + entry.Symbol.Length * 2L;
            DocumentCacheKey cacheKey = new DocumentCacheKey(doc, key);
            if (ambiguous.Contains(cacheKey)) { RejectedAmbiguous++; return; }
            if (entries.ContainsKey(cacheKey))
            { entries.Remove(cacheKey); ambiguous.Add(cacheKey); RejectedAmbiguous++; return; }
            if (cost > MaximumBytes - RetainedBytes) { RejectedBudget++; return; }
            entries.Add(cacheKey, entry); RetainedBytes += cost;
        }
    }

    // A read-only preparation pass uses exactly the same mesh adapter as the
    // writing pass. The main pass can then return Skip before repeated mesh
    // callbacks while preserving the independently recorded element metadata.
    // Placements containing child element/link/RPC records are never skipped.
    internal sealed class RevitInstancePlanner : IExportContext, IDisposable
    {
        private readonly View3D view;
        private readonly ExportOptions options;
        private readonly Func<Document, MaterialNode, string> resolveMaterial;
        private readonly Action<Document, string, Transform> captureDocument;
        private readonly Func<bool> cancelled;
        private readonly Action<RevitInstancePlanner> report;
        private readonly RevitMeshStream meshStream;
        private readonly Stack<ElementState> elements = new Stack<ElementState>();
        private readonly Stack<InstanceState> instances = new Stack<InstanceState>();
        private readonly Stack<LinkState> links = new Stack<LinkState>();
        private readonly Dictionary<DocumentCacheKey, int> occurrences = new Dictionary<DocumentCacheKey, int>();
        private Document document;
        private Transform world = Transform.Identity, relative = Transform.Identity, documentTransform = Transform.Identity;
        private string linkScope = "root", material = "default";
        private long nextReport;
        internal readonly InstanceReusePlan Plan = new InstanceReusePlan();
        internal long ElementsSeen { get; private set; }
        internal long InstancesSeen { get; private set; }
        internal long PolymeshesSeen { get; private set; }
        internal long OutputTriangles { get; private set; }
        internal long RawTriangles { get { return meshStream.RawTriangles; } }
        internal Dictionary<string, object> MeshPerformanceFields() { return meshStream.PerformanceFields(); }
        internal long RejectedNested { get; private set; }
        internal long RejectedOversized { get; private set; }
        internal RevitInstancePlanner(Document root, View3D view, ExportOptions options,
            Func<Document, MaterialNode, string> resolveMaterial, Func<string, bool> isTextured,
            Action<Document, string, Transform> captureDocument, Func<bool> cancelled, Action<RevitInstancePlanner> report,
            Func<Document, Face, string> faceIdentity = null)
        {
            document = root; this.view = view; this.options = options; this.resolveMaterial = resolveMaterial;
            this.captureDocument = captureDocument; this.cancelled = cancelled; this.report = report;
            meshStream = new RevitMeshStream(options.OptimizeMeshes, options.TessellationLevel,
                delegate { return material; }, isTextured, Emit, delegate(PolymeshTopology mesh) { OutputTriangles = checked(OutputTriangles + mesh.NumberOfFacets); RejectOversized(); },
                faceIdentity == null ? (Func<Face, string>)null : delegate(Face face) { return faceIdentity(document, face); });
        }
        internal static double[] Matrix(Transform t)
        {
            XYZ x = t.BasisX, y = t.BasisY, z = t.BasisZ, origin = t.Origin;
            return new double[] { x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,origin.X*.3048,origin.Y*.3048,origin.Z*.3048,1 };
        }
        internal static string Id(ElementId id)
        {
#if REVIT_2024_OR_GREATER
            return id.Value.ToString(CultureInfo.InvariantCulture);
#else
            return id.IntegerValue.ToString(CultureInfo.InvariantCulture);
#endif
        }
        internal static string Symbol(InstanceNode node)
        {
#if REVIT_2024_OR_GREATER || REVIT_2023
            using (SymbolGeometryId geometry = node.GetSymbolGeometryId()) return Id(geometry.SymbolId);
#else
            return Id(node.GetSymbolId());
#endif
        }
        private InstanceState Capture()
        { foreach (InstanceState state in instances) if (state.IsRoot && !state.Rejected && state.Hash != null) return state; return null; }
        private void Invalidate()
        {
            foreach (InstanceState state in instances) if (!state.Rejected && state.Hash != null)
            { state.Hash.Dispose(); state.Hash = null; state.Rejected = true; RejectedNested++; }
        }
        private void RejectOversized()
        { RejectedOversized++; Invalidate(); }
        private void Emit(ExportMeshData mesh, string mat)
        {
            OutputTriangles = checked(OutputTriangles + mesh.TriangleCount);
            InstanceState state = Capture();
            if (state != null) state.Hash.Add(mesh, mat, Matrix(relative));
            Progress();
        }
        private void Progress()
        {
            long now = Stopwatch.GetTimestamp();
            if (now < nextReport) return;
            nextReport = now + Stopwatch.Frequency;
            if (report != null) report(this);
            if (cancelled()) throw new OperationCanceledException();
        }
        public bool Start() { return true; }
        public void Finish()
        {
            meshStream.Flush();
            if (elements.Count != 0 || instances.Count != 0 || links.Count != 0) throw new InvalidDataException("Unbalanced preparation callbacks at completion.");
            if (report != null) report(this);
        }
        public bool IsCanceled() { return cancelled(); }
        public RenderNodeAction OnViewBegin(ViewNode node)
        { if (options.TessellationLevel.HasValue) node.LevelOfDetail = options.TessellationLevel.Value; return RenderNodeAction.Proceed; }
        public void OnViewEnd(ElementId id) { }
        public RenderNodeAction OnElementBegin(ElementId id)
        {
            meshStream.Flush(); Invalidate();
            bool skip = elements.Count != 0 && elements.Peek().Skipped;
            Element element = document == null ? null : document.GetElement(id);
            skip |= element is ImportInstance && !options.IncludeCadLinks;
            int occurrence = 0;
            if (element != null && !skip)
            {
                DocumentCacheKey key = new DocumentCacheKey(document, element.UniqueId + "|" + linkScope);
                occurrences.TryGetValue(key, out occurrence); occurrences[key] = checked(occurrence + 1);
            }
            elements.Push(new ElementState { Element = element, Document = document, Link = linkScope, Occurrence = occurrence, Skipped = skip });
            ElementsSeen++; Progress(); return RenderNodeAction.Proceed;
        }
        public void OnElementEnd(ElementId id)
        { meshStream.Flush(); if (elements.Count == 0) throw new InvalidDataException("Unbalanced preparation element callbacks."); elements.Pop(); }
        public RenderNodeAction OnInstanceBegin(InstanceNode node)
        {
            meshStream.Flush();
            ElementState owner = elements.Count == 0 ? null : elements.Peek();
            bool root = true;
            foreach (InstanceState existing in instances) if (Object.ReferenceEquals(existing.Owner, owner)) { root = false; break; }
            var state = new InstanceState { Owner = owner, IsRoot = root, PreviousWorld = world, PreviousRelative = relative, StartingMaterial = material, Symbol = Symbol(node) };
            world = world.Multiply(node.GetTransform());
            relative = root ? Transform.Identity : relative.Multiply(node.GetTransform());
            if (root && owner != null && owner.Element != null && !owner.Skipped)
            {
                state.Ordinal = ++owner.RootOrdinal;
                state.Hash = new InstanceMeshFingerprint(state.Symbol, material);
            }
            instances.Push(state); InstancesSeen++; Progress(); return RenderNodeAction.Proceed;
        }
        public void OnInstanceEnd(InstanceNode node)
        {
            meshStream.Flush();
            if (instances.Count == 0) throw new InvalidDataException("Unbalanced preparation instance callbacks.");
            InstanceState state = instances.Pop();
            if (state.Hash != null)
            {
                string signature = state.Hash.Finish(material);
                if (state.Hash.Triangles > 0)
                    Plan.Add(state.Owner.Document, state.Owner.Element.UniqueId, state.Owner.Link, state.Owner.Occurrence, state.Ordinal,
                        new InstancePlanEntry(signature, state.StartingMaterial, state.Symbol, state.Hash.Triangles));
                state.Hash.Dispose();
            }
            world = state.PreviousWorld; relative = state.PreviousRelative;
        }
        public RenderNodeAction OnLinkBegin(LinkNode node)
        {
            meshStream.Flush(); Invalidate();
            links.Push(new LinkState { Document = document, World = world, Relative = relative, DocumentTransform = documentTransform, Link = linkScope, Material = material });
            string uid = elements.Count != 0 && elements.Peek().Element != null ? elements.Peek().Element.UniqueId : node.NodeName + "|" + Json.Encode(Matrix(node.GetTransform()));
            linkScope = PackageWriter.Hash(linkScope + "|" + uid).Substring(0,32);
            document = node.GetDocument(); world = world.Multiply(node.GetTransform()); documentTransform = documentTransform.Multiply(node.GetTransform()); relative = Transform.Identity; material = "default";
            if (document != null) captureDocument(document, linkScope, documentTransform);
            return RenderNodeAction.Proceed;
        }
        public void OnLinkEnd(LinkNode node)
        {
            meshStream.Flush();
            if (links.Count == 0) throw new InvalidDataException("Unbalanced preparation link callbacks.");
            LinkState state = links.Pop(); document = state.Document; world = state.World; relative = state.Relative; documentTransform = state.DocumentTransform; linkScope = state.Link; material = state.Material;
        }
        public RenderNodeAction OnFaceBegin(FaceNode node) { meshStream.OnFaceBegin(node); return RenderNodeAction.Proceed; }
        public void OnFaceEnd(FaceNode node) { meshStream.OnFaceEnd(node); }
        public void OnMaterial(MaterialNode node)
        { if (elements.Count == 0 || !elements.Peek().Skipped) material = resolveMaterial(document, node); }
        public void OnPolymesh(PolymeshTopology mesh)
        {
            if (elements.Count == 0 || elements.Peek().Element == null || elements.Peek().Skipped) return;
            PolymeshesSeen++; meshStream.OnPolymesh(mesh); Progress();
        }
        public void OnRPC(RPCNode node) { Invalidate(); }
        public void OnLight(LightNode node) { Invalidate(); }
#if REVIT_2015 || REVIT_2016
        public void OnDaylightPortal(DaylightPortalNode node) { Invalidate(); }
#endif
        public void Dispose()
        { foreach (InstanceState state in instances) if (state.Hash != null) state.Hash.Dispose(); instances.Clear(); }
        private sealed class ElementState { internal Element Element; internal Document Document; internal string Link; internal bool Skipped; internal int RootOrdinal, Occurrence; }
        private sealed class InstanceState
        { internal ElementState Owner; internal bool IsRoot, Rejected; internal int Ordinal; internal string StartingMaterial, Symbol; internal InstanceMeshFingerprint Hash; internal Transform PreviousWorld, PreviousRelative; }
        private sealed class LinkState { internal Document Document; internal Transform World, Relative, DocumentTransform; internal string Link, Material; }
    }
}
