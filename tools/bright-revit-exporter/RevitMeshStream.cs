// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Revit.DB;

namespace BrightVision.Export
{
    internal sealed class ExportMeshData
    {
        internal readonly double[] Positions, Normals, Uv;
        internal readonly int[] Indices;
        internal readonly DistributionOfNormals NormalDistribution;
        internal readonly bool Optimized;
        internal readonly int RawTriangleCount;
        internal int TriangleCount { get { return Indices.Length / 3; } }
        internal long EstimatedBytes { get { return 256L + 8L * (Positions.Length + (long)Normals.Length + Uv.Length) + 4L * Indices.Length; } }
        internal ExportMeshData(double[] positions, double[] normals, double[] uv, int[] indices,
            DistributionOfNormals distribution, int rawTriangles, bool optimized)
        {
            Positions = positions; Normals = normals; Uv = uv; Indices = indices;
            NormalDistribution = distribution; RawTriangleCount = rawTriangles; Optimized = optimized;
        }
        private static double Finite(double value)
        { if (Double.IsNaN(value) || Double.IsInfinity(value)) throw new InvalidDataException("Native mesh contains a nonfinite coordinate."); return value; }
        // False means copying would exceed the caller's bounded flat-array
        // budget. Native data is accessed only in this callback and never kept.
        internal static bool TryCopy(PolymeshTopology mesh, long maximumBytes, out ExportMeshData copy)
        {
            if (mesh == null) throw new ArgumentNullException("mesh");
            copy = null;
            int points = mesh.NumberOfPoints, normals = mesh.NumberOfNormals, uv = mesh.NumberOfUVs, facets = mesh.NumberOfFacets;
            if (points < 0 || normals < 0 || uv < 0 || facets < 0) throw new InvalidDataException("Native mesh has negative counts.");
            long estimate = 256L + 24L * points + 24L * normals + 16L * uv + 12L * facets;
            if (estimate > maximumBytes || points > Int32.MaxValue / 3 || normals > Int32.MaxValue / 3 || uv > Int32.MaxValue / 2 || facets > Int32.MaxValue / 3) return false;
            IList<XYZ> nativePoints = mesh.GetPoints(); IList<XYZ> nativeNormals = mesh.GetNormals();
            IList<UV> nativeUv = mesh.GetUVs(); IList<PolymeshFacet> nativeFacets = mesh.GetFacets();
            if (nativePoints.Count != points || nativeNormals.Count != normals || nativeUv.Count != uv || nativeFacets.Count != facets)
                throw new InvalidDataException("Native mesh counts changed while copying a callback.");
            var p = new double[points * 3]; var n = new double[normals * 3]; var t = new double[uv * 2]; var f = new int[facets * 3];
            for (int i = 0; i < points; i++) { XYZ v = nativePoints[i]; p[i * 3] = Finite(v.X); p[i * 3 + 1] = Finite(v.Y); p[i * 3 + 2] = Finite(v.Z); }
            for (int i = 0; i < normals; i++) { XYZ v = nativeNormals[i]; n[i * 3] = Finite(v.X); n[i * 3 + 1] = Finite(v.Y); n[i * 3 + 2] = Finite(v.Z); }
            for (int i = 0; i < uv; i++) { UV v = nativeUv[i]; t[i * 2] = Finite(v.U); t[i * 2 + 1] = Finite(v.V); }
            for (int i = 0; i < facets; i++)
            {
                PolymeshFacet v = nativeFacets[i]; int a = v.V1, b = v.V2, c = v.V3;
                if (a < 0 || b < 0 || c < 0 || a >= points || b >= points || c >= points) throw new InvalidDataException("Native mesh facet references a missing point.");
                f[i * 3] = a; f[i * 3 + 1] = b; f[i * 3 + 2] = c;
            }
            copy = new ExportMeshData(p, n, t, f, mesh.DistributionOfNormals, facets, false); return true;
        }
    }

    // Call Flush BEFORE changing element/document/instance/link transforms.
    // Face material changes are retained per mesh and force raw fallback.
    // No Face, FaceNode, PolymeshTopology, XYZ, UV or facet native wrapper is
    // retained in this object. Only bounded flat arrays survive a callback.
    internal sealed class RevitMeshStream
    {
        internal const long MaximumFaceBytes = 32L * 1024 * 1024;
        private sealed class BufferedMesh { internal ExportMeshData Data; internal string Material; }
        private readonly bool optimize;
        private readonly double? tessellationLevel;
        private readonly Func<string> currentMaterial;
        private readonly Func<string, bool> isTextured;
        private readonly Action<ExportMeshData, string> emit;
        private readonly Action<PolymeshTopology> emitOversizedNative;
        private readonly bool directRaw;
        private long directRawMeshes;
        private readonly Func<Face, string> faceIdentity;
        private readonly NativeFaceResultCache faceResults = new NativeFaceResultCache();
        private readonly byte[] fingerprintBuffer = new byte[32768];
        private long cacheIdentityUnavailable, cacheFingerprintTicks, cacheFingerprintCalls;
        private bool cacheUnproductive;
        private readonly List<BufferedMesh> buffered = new List<BufferedMesh>();
        private bool faceActive, candidate, faceHadMesh, failed;
        private long bufferedBytes;
        private long copyAttempts, copyTicks, copyCapacityRejections, faceOptimizationAttempts, faceOptimizationTicks;
        private readonly NativeFaceMeshTimings nativeTimings = new NativeFaceMeshTimings();
        private readonly Dictionary<string, long> nativeRejections = new Dictionary<string, long>(StringComparer.Ordinal);
        // 旧统计只覆盖 NativeFaceMeshOptimizer 内部拒绝，尚未进入重建的 Face 会悄悄回退。
        // 这里只补充观测：每个有三角形的回退 Face 记录第一个真正阻断它的原因，
        // 到 OnFaceEnd / Flush 成功输出后才计数；后续网格、重复 Flush 不重复计数。
        private string faceFallbackReason;
        private readonly Dictionary<string, long> faceFallbackReasons = new Dictionary<string, long>(StringComparer.Ordinal);
        private long outsideFacePolymeshes, outsideFaceTriangles;
        internal long RawTriangles { get; private set; }
        internal long OutputTriangles { get; private set; }
        internal long OptimizedFaces { get; private set; }
        internal long FallbackFaces { get; private set; }
        internal long MaxBufferedBytes { get; private set; }
        internal long BufferedBytes { get { return bufferedBytes; } }
        internal int BufferedMeshes { get { return buffered.Count; } }
        internal RevitMeshStream(bool optimize, int? lod, Func<string> currentMaterial, Func<string, bool> isTextured,
            Action<ExportMeshData, string> emit, Action<PolymeshTopology> emitOversizedNative,
            Func<Face, string> faceIdentity = null, bool directRaw = false)
        {
            if (lod.HasValue && (lod.Value < 1 || lod.Value > 15)) throw new ArgumentOutOfRangeException("lod");
            if (currentMaterial == null || isTextured == null || emit == null || emitOversizedNative == null) throw new ArgumentNullException("Mesh stream callbacks are required.");
            this.optimize = optimize; tessellationLevel = lod.HasValue ? (double?)((lod.Value - 1) / 14.0) : null;
            this.currentMaterial = currentMaterial; this.isTextured = isTextured; this.emit = emit; this.emitOversizedNative = emitOversizedNative;
            this.faceIdentity = faceIdentity;
            this.directRaw = directRaw;
        }
        private void Healthy() { if (failed) throw new InvalidOperationException("Mesh stream cannot resume after an output callback failed."); }
        private static Face FaceOrNull(FaceNode node)
        {
            if (node == null) return null;
            try { return node.GetFace(); }
            catch (Autodesk.Revit.Exceptions.InvalidObjectException) { return null; }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { return null; }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { return null; }
            catch (System.InvalidOperationException) { return null; }
            catch (System.ArgumentException) { return null; }
        }
        internal void OnFaceBegin(FaceNode node)
        {
            Healthy(); Flush(); faceActive = true;
            candidate = optimize && FaceOrNull(node) != null;
            if (!candidate) RememberFallback(!optimize ? "optimization-disabled" : "face-unavailable-at-begin");
        }
        internal void OnPolymesh(PolymeshTopology mesh)
        {
            Healthy();
            if (mesh == null) throw new ArgumentNullException("mesh");
            int raw = mesh.NumberOfFacets;
            if (raw < 0) throw new InvalidDataException("Native mesh has negative facets.");
            if (raw == 0) return;
            RawTriangles = checked(RawTriangles + raw); if (faceActive) faceHadMesh = true;
            // 没有 Face 回调的正三角形网格不是一个可计数的 Face；单列统计，避免混入分母。
            if (!faceActive) { outsideFacePolymeshes++; outsideFaceTriangles = checked(outsideFaceTriangles + raw); }
            string material = currentMaterial();
            if (String.IsNullOrEmpty(material)) throw new InvalidDataException("Mesh stream has no current material ID.");
            bool sameMaterial = buffered.Count == 0 || String.Equals(buffered[0].Material, material, StringComparison.Ordinal);
            // 只接住原有短路表达式已求出的贴图结果，绝不额外调用材质/Face API。
            bool meshTextured = false;
            bool canOptimize = faceActive && candidate && (buffered.Count != 0 || raw >= 64) && !(meshTextured = isTextured(material)) && sameMaterial;
            if (!canOptimize && directRaw)
            {
                RememberMeshGate(raw, meshTextured, sameMaterial);
                // No face replacement and no instance fingerprint needs these
                // copied arrays. Preserve the old direct native writer instead
                // of copying a topology and immediately expanding it again.
                candidate = false; FlushBufferedOriginal();
                try { emitOversizedNative(mesh); } catch { failed = true; throw; }
                directRawMeshes++; OutputTriangles = checked(OutputTriangles + raw); return;
            }
            ExportMeshData data;
            if (!TryCopyMeasured(mesh, MaximumFaceBytes - bufferedBytes, out data))
            {
                // Release the existing raw face before allocating another mesh.
                candidate = false; FlushBufferedOriginal();
                // 首次失败可能只是本 Face 已占满缓冲；等完整预算重试后再区分
                // 累计 Face 容量与单网格复制容量，不能把同一个 Face 记成两次。
                if (!TryCopyMeasured(mesh, MaximumFaceBytes, out data))
                {
                    RememberFallback("mesh-copy-capacity");
                    try { emitOversizedNative(mesh); } catch { failed = true; throw; }
                    OutputTriangles = checked(OutputTriangles + raw); return;
                }
                RememberFallback("face-buffer-capacity");
            }
            meshTextured = false;
            if (!faceActive || !candidate || (buffered.Count == 0 && raw < 64) || (meshTextured = isTextured(material)) || !sameMaterial)
            {
                RememberMeshGate(raw, meshTextured, sameMaterial);
                candidate = false; FlushBufferedOriginal(); Emit(data, material); return;
            }
            // All copied arrays plus conservative per-record overhead count
            // against the 32 MiB retained raw-face budget.
            buffered.Add(new BufferedMesh { Data = data, Material = material });
            bufferedBytes += data.EstimatedBytes; MaxBufferedBytes = Math.Max(MaxBufferedBytes, bufferedBytes);
        }
        internal void OnFaceEnd(FaceNode node)
        {
            Healthy();
            if (!faceActive) return;
            bool optimized = false;
            if (candidate && buffered.Count != 0)
            {
                string material = buffered[0].Material;
                Face face = FaceOrNull(node);
                bool sameMaterialAtEnd = false;
                if (face != null && (sameMaterialAtEnd = String.Equals(currentMaterial(), material, StringComparison.Ordinal)) && !isTextured(material))
                {
                    int triangles; OptimizedFaceMesh replacement;
                    if (TryOptimizeMeasured(face, out triangles, out replacement))
                    {
                        var data = new ExportMeshData(replacement.Positions, replacement.Normals, replacement.Uv, replacement.Indices,
                            DistributionOfNormals.AtEachPoint, triangles, true);
                        Emit(data, material); OptimizedFaces = checked(OptimizedFaces + 1); optimized = true;
                        buffered.Clear(); bufferedBytes = 0;
                    }
                    // 细分原因仍由 nativeRejections 唯一维护；这里仅记它所属的回退 Face。
                    else RememberFallback("native-reconstruction-rejected");
                }
                else RememberFallback(face == null ? "face-unavailable-at-end" : !sameMaterialAtEnd ? "material-changed-at-end" : "texture-protection-at-end");
            }
            if (!optimized) { FlushBufferedOriginal(); if (faceHadMesh) CountFallback(); }
            ResetFace();
        }
        private void RememberFallback(string reason)
        {
            if (faceActive && faceFallbackReason == null) faceFallbackReason = reason;
        }
        private void RememberMeshGate(int raw, bool textured, bool sameMaterial)
        {
            // 顺序与旧分支一致；candidate 失效后保留最早原因，不被后续网格覆盖。
            if (!faceActive || !candidate) return;
            if (buffered.Count == 0 && raw < 64) RememberFallback("minimum-triangle-count");
            else if (textured) RememberFallback("texture-protection");
            else if (!sameMaterial) RememberFallback("mixed-materials");
        }
        private void CountFallback()
        {
            string reason = faceFallbackReason ?? "unclassified-fallback";
            long count; faceFallbackReasons.TryGetValue(reason, out count);
            faceFallbackReasons[reason] = checked(count + 1);
            FallbackFaces = checked(FallbackFaces + 1);
        }
        private bool TryCopyMeasured(PolymeshTopology mesh, long maximumBytes, out ExportMeshData data)
        {
            long started = Stopwatch.GetTimestamp(); copyAttempts++;
            try
            {
                bool accepted = ExportMeshData.TryCopy(mesh, maximumBytes, out data);
                if (!accepted) copyCapacityRejections++;
                return accepted;
            }
            finally { copyTicks += Stopwatch.GetTimestamp() - started; }
        }
        private bool TryOptimizeMeasured(Face face, out int triangles, out OptimizedFaceMesh replacement)
        {
            long started = Stopwatch.GetTimestamp(); faceOptimizationAttempts++;
            try
            {
                triangles = 0;
                var bounds = new[] { Double.PositiveInfinity, Double.PositiveInfinity, Double.PositiveInfinity, Double.NegativeInfinity, Double.NegativeInfinity, Double.NegativeInfinity };
                foreach (BufferedMesh mesh in buffered)
                {
                    triangles = checked(triangles + mesh.Data.TriangleCount);
                    double[] p = mesh.Data.Positions;
                    for (int i = 0; i < p.Length; i += 3) for (int axis = 0; axis < 3; axis++) { bounds[axis] = Math.Min(bounds[axis], p[i + axis]); bounds[axis + 3] = Math.Max(bounds[axis + 3], p[i + axis]); }
                }
                string cacheKey = CacheKey(face);
                if (cacheKey != null && faceResults.TryGet(cacheKey, out replacement)) return true;
                string reason;
                bool accepted = NativeFaceMeshOptimizer.TryCreate(face, triangles, bounds, tessellationLevel, out replacement, out reason, nativeTimings);
                if (accepted && cacheKey != null) faceResults.TryAdd(cacheKey, replacement);
                if (!accepted)
                {
                    reason = reason ?? "unspecified-native-rejection";
                    long count;
                    // Exception type names may vary; retain a bounded set of buckets.
                    if (!nativeRejections.TryGetValue(reason, out count) && nativeRejections.Count >= 64) reason = "other-native-rejection";
                    nativeRejections.TryGetValue(reason, out count); nativeRejections[reason] = count + 1;
                }
                return accepted;
            }
            finally { faceOptimizationTicks += Stopwatch.GetTimestamp() - started; }
        }
        private string CacheKey(Face face)
        {
            if (faceIdentity == null || cacheUnproductive) return null;
            // A source whose complete native identities never repeat should
            // not pay fingerprint costs for the whole remaining export.
            if ((faceResults.Misses >= 4096 || cacheIdentityUnavailable >= 4096) && faceResults.Hits == 0)
            { cacheUnproductive = true; return null; }
            string identity;
            try { identity = faceIdentity(face); }
            catch (Exception) { identity = null; }
            if (String.IsNullOrEmpty(identity) || identity.Length > 8192)
            { cacheIdentityUnavailable++; return null; }
            long started = Stopwatch.GetTimestamp(); cacheFingerprintCalls++;
            try
            {
                using (SHA256 hash = SHA256.Create())
                {
                    HashText(hash, "BV.NativeFaceResult/1");
                    HashText(hash, identity); HashText(hash, buffered[0].Material);
                    HashInteger(hash, tessellationLevel.HasValue ? 1 : 0);
                    if (tessellationLevel.HasValue) HashArray(hash, new[] { tessellationLevel.Value }, 8);
                    HashInteger(hash, buffered.Count);
                    // Retain every original attribute and callback boundary in
                    // the fingerprint. Cuts, UV seams and normal distribution
                    // cannot be inferred from just bounds or triangle counts.
                    foreach (BufferedMesh mesh in buffered)
                    {
                        HashInteger(hash, (int)mesh.Data.NormalDistribution);
                        HashArray(hash, mesh.Data.Positions, 8); HashArray(hash, mesh.Data.Normals, 8);
                        HashArray(hash, mesh.Data.Uv, 8); HashArray(hash, mesh.Data.Indices, 4);
                    }
                    hash.TransformFinalBlock(new byte[0], 0, 0);
                    return identity + "|" + BitConverter.ToString(hash.Hash).Replace("-", "");
                }
            }
            finally { cacheFingerprintTicks += Stopwatch.GetTimestamp() - started; }
        }
        private void HashInteger(SHA256 hash, int value)
        {
            fingerprintBuffer[0] = (byte)value; fingerprintBuffer[1] = (byte)(value >> 8);
            fingerprintBuffer[2] = (byte)(value >> 16); fingerprintBuffer[3] = (byte)(value >> 24);
            hash.TransformBlock(fingerprintBuffer, 0, 4, fingerprintBuffer, 0);
        }
        private void HashText(SHA256 hash, string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value); HashInteger(hash, bytes.Length);
            if (bytes.Length != 0) hash.TransformBlock(bytes, 0, bytes.Length, bytes, 0);
        }
        private void HashArray(SHA256 hash, Array values, int width)
        {
            HashInteger(hash, values.Length); int length = checked(values.Length * width);
            for (int at = 0; at < length; at += fingerprintBuffer.Length)
            {
                int count = Math.Min(fingerprintBuffer.Length, length - at);
                Buffer.BlockCopy(values, at, fingerprintBuffer, 0, count);
                hash.TransformBlock(fingerprintBuffer, 0, count, fingerprintBuffer, 0);
            }
        }
        internal Dictionary<string, object> PerformanceFields()
        {
            var rejections = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, long> reason in nativeRejections) rejections.Add(reason.Key, reason.Value);
            var fallbacks = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, long> reason in faceFallbackReasons) fallbacks.Add(reason.Key, reason.Value);
            return new Dictionary<string, object>(StringComparer.Ordinal) {
                { "copyAttempts", copyAttempts }, { "copyCapacityRejections", copyCapacityRejections },
                { "directRawMeshes", directRawMeshes },
                { "copyMilliseconds", Milliseconds(copyTicks) },
                { "faceOptimizationAttempts", faceOptimizationAttempts }, { "faceOptimizationMilliseconds", Milliseconds(faceOptimizationTicks) },
                { "nativeTriangulateCalls", nativeTimings.TriangulateCalls }, { "nativeTriangulateMilliseconds", Milliseconds(nativeTimings.TriangulateTicks) },
                { "normalProjectionLoops", nativeTimings.NormalProjectionLoops }, { "normalProjectionMilliseconds", Milliseconds(nativeTimings.NormalProjectionTicks) },
                { "normalTimingScope", "all normal preparation, including planar constant-normal path" },
                { "planarNormalFaces", nativeTimings.PlanarNormalFaces }, { "projectedNormalVertices", nativeTimings.ProjectedNormalVertices },
                { "nativeRejections", rejections },
                { "faceFallbackReasons", fallbacks }, { "fallbackFaces", FallbackFaces },
                { "outsideFacePolymeshes", outsideFacePolymeshes }, { "outsideFaceTriangles", outsideFaceTriangles },
                { "fallbackReasonScope", "One first blocking reason per completed raw fallback face with positive triangles; sum equals fallbackFaces. Outside-face meshes are counted separately. nativeRejections details native-reconstruction-rejected and is not additive. Empty/failed/in-progress faces are excluded. Capacity describes copy/buffer guards, not native reconstruction rejection." },
                { "faceResultCache", new Dictionary<string, object> {
                    { "method", "complete native face identity plus exact original mesh/material/LOD fingerprint; successful reconstructions only" },
                    { "hits", faceResults.Hits }, { "misses", faceResults.Misses }, { "entries", faceResults.EntryCount },
                    { "retainedBytes", faceResults.RetainedBytes }, { "evictions", faceResults.Evictions }, { "rejectedEntries", faceResults.RejectedEntries },
                    { "identityUnavailable", cacheIdentityUnavailable }, { "fingerprintCalls", cacheFingerprintCalls },
                    { "fingerprintMilliseconds", Milliseconds(cacheFingerprintTicks) }, { "disabledAfterNoHits", cacheUnproductive } } },
                { "scope", "Copy includes rejected capacity attempts; face optimization includes raw bounds and native validation, excludes output emission. Native triangulation and normal projection are nested subsets, not additive. Rejections count native attempts only, not every raw fallback." }
            };
        }
        private static double Milliseconds(long ticks) { return ticks * 1000.0 / Stopwatch.Frequency; }
        internal void Flush()
        {
            Healthy(); FlushBufferedOriginal();
            if (faceActive && faceHadMesh) { RememberFallback("context-flush"); CountFallback(); }
            ResetFace();
        }
        private void Emit(ExportMeshData data, string material)
        {
            try { emit(data, material); } catch { failed = true; throw; }
            OutputTriangles = checked(OutputTriangles + data.TriangleCount);
        }
        private void FlushBufferedOriginal()
        {
            foreach (BufferedMesh mesh in buffered) Emit(mesh.Data, mesh.Material);
            buffered.Clear(); bufferedBytes = 0;
        }
        private void ResetFace() { faceActive = false; candidate = false; faceHadMesh = false; faceFallbackReason = null; }
    }
}
