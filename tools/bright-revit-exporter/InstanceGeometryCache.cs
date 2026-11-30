// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace BrightVision.Export
{
    // Column-major affine matrices, matching the package transform convention.
    // Very ill-conditioned transforms are rejected conservatively; callers must
    // fall back to the ordinary export traversal when an operation returns false.
    internal static class AffineMatrix16
    {
        private const double MinimumNormalizedDeterminant = 1e-12;
        internal static bool IsUsable(double[] matrix)
        {
            double scale, determinant;
            return TryLinearDeterminant(matrix, out scale, out determinant);
        }
        private static bool IsFinite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }
        private static bool IsFiniteAffine(double[] matrix)
        {
            if (matrix == null || matrix.Length != 16) return false;
            for (int i = 0; i < 16; i++) if (!IsFinite(matrix[i])) return false;
            return matrix[3] == 0 && matrix[7] == 0 && matrix[11] == 0 && matrix[15] == 1;
        }
        private static bool TryLinearDeterminant(double[] m, out double scale, out double determinant)
        {
            scale = 0; determinant = 0;
            if (!IsFiniteAffine(m)) return false;
            for (int col = 0; col < 3; col++) for (int row = 0; row < 3; row++) scale = Math.Max(scale, Math.Abs(m[col * 4 + row]));
            if (scale == 0) return false;
            double a = m[0] / scale, b = m[4] / scale, c = m[8] / scale;
            double d = m[1] / scale, e = m[5] / scale, f = m[9] / scale;
            double g = m[2] / scale, h = m[6] / scale, i = m[10] / scale;
            determinant = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
            return IsFinite(determinant) && Math.Abs(determinant) > MinimumNormalizedDeterminant;
        }
        internal static bool TryMultiply(double[] left, double[] right, out double[] product)
        {
            product = null;
            if (!IsUsable(left) || !IsUsable(right)) return false;
            var result = new double[16];
            for (int col = 0; col < 4; col++)
                for (int row = 0; row < 4; row++)
                    for (int k = 0; k < 4; k++) result[col * 4 + row] += left[k * 4 + row] * right[col * 4 + k];
            if (!IsUsable(result)) return false;
            product = result; return true;
        }
        internal static bool TryInvert(double[] matrix, out double[] inverse)
        {
            inverse = null;
            double scale, determinant;
            if (!TryLinearDeterminant(matrix, out scale, out determinant)) return false;
            double a = matrix[0] / scale, b = matrix[4] / scale, c = matrix[8] / scale;
            double d = matrix[1] / scale, e = matrix[5] / scale, f = matrix[9] / scale;
            double g = matrix[2] / scale, h = matrix[6] / scale, i = matrix[10] / scale;
            var result = new double[16];
            result[0] = (e * i - f * h) / determinant / scale;
            result[4] = (c * h - b * i) / determinant / scale;
            result[8] = (b * f - c * e) / determinant / scale;
            result[1] = (f * g - d * i) / determinant / scale;
            result[5] = (a * i - c * g) / determinant / scale;
            result[9] = (c * d - a * f) / determinant / scale;
            result[2] = (d * h - e * g) / determinant / scale;
            result[6] = (b * g - a * h) / determinant / scale;
            result[10] = (a * e - b * d) / determinant / scale;
            for (int row = 0; row < 3; row++)
                result[12 + row] = -(result[row] * matrix[12] + result[4 + row] * matrix[13] + result[8 + row] * matrix[14]);
            result[15] = 1;
            if (!IsUsable(result)) return false;
            inverse = result; return true;
        }
    }

    // Only references to already-written package records and 16 matrix values.
    // No vertex data, source/component identity, native element, or properties.
    internal sealed class InstanceNodeTemplate
    {
        private readonly double[] relativeMatrix;
        internal string GeometryId { get; private set; }
        internal string MaterialId { get; private set; }
        internal int Triangles { get; private set; }
        internal double[] RelativeMatrix { get { return (double[])relativeMatrix.Clone(); } }
        internal InstanceNodeTemplate(string geometryId, string materialId, double[] matrix, int triangles)
        {
            if (String.IsNullOrEmpty(geometryId)) throw new ArgumentException("Missing written geometry ID.", "geometryId");
            if (String.IsNullOrEmpty(materialId)) throw new ArgumentException("Missing written material ID.", "materialId");
            if (!AffineMatrix16.IsUsable(matrix)) throw new ArgumentException("A finite, nonsingular affine relative transform is required.", "matrix");
            if (triangles < 0) throw new ArgumentOutOfRangeException("triangles");
            GeometryId = geometryId; MaterialId = materialId; Triangles = triangles; relativeMatrix = (double[])matrix.Clone();
        }
        internal long EstimatedBytes
        {
            get { return 272L + 2L * GeometryId.Length + 2L * MaterialId.Length; }
        }
    }

    internal sealed class InstanceGeometryTemplate
    {
        internal ReadOnlyCollection<InstanceNodeTemplate> Nodes { get; private set; }
        internal string FinalMaterialId { get; private set; }
        internal long TriangleCount { get; private set; }
        internal long EstimatedBytes { get; private set; }
        internal int NodeCount { get { return Nodes.Count; } }
        internal InstanceGeometryTemplate(InstanceNodeTemplate[] nodes, string finalMaterialId, long triangles, long estimatedBytes)
        {
            Nodes = Array.AsReadOnly((InstanceNodeTemplate[])nodes.Clone());
            FinalMaterialId = finalMaterialId; TriangleCount = triangles; EstimatedBytes = estimatedBytes;
        }
    }

    // Export-callback-thread only. Equivalence must be proven by the caller;
    // this class never treats TypeId, family/type names, or bounding boxes as a
    // geometry signature. Replay must create fresh nodes for the new component.
    internal sealed class InstanceGeometryCache
    {
        internal const long DefaultMaximumBytes = 64L * 1024 * 1024;
        internal const int DefaultMaximumNodesPerEntry = 4096;
        private sealed class Entry
        {
            internal InstanceGeometryTemplate Template;
            internal LinkedListNode<DocumentCacheKey> Recency;
        }
        private readonly Dictionary<DocumentCacheKey, Entry> entries = new Dictionary<DocumentCacheKey, Entry>();
        private readonly LinkedList<DocumentCacheKey> recency = new LinkedList<DocumentCacheKey>();
        private long hits, misses, evictions, rejected, added, duplicateAdds, retained;
        internal long MaximumBytes { get; private set; }
        internal int MaximumNodesPerEntry { get; private set; }
        internal int EntryCount { get { return entries.Count; } }
        internal long Hits { get { return hits; } }
        internal long Misses { get { return misses; } }
        internal long Evictions { get { return evictions; } }
        internal long RejectedEntries { get { return rejected; } }
        internal long AddedEntries { get { return added; } }
        internal long DuplicateAdds { get { return duplicateAdds; } }
        // Conservative managed retained-size estimate, including signature and
        // ID strings even when shared. It excludes the externally-owned Revit
        // Document itself and templates held by callers after cache eviction.
        internal long RetainedBytes { get { return retained; } }
        internal InstanceGeometryCache() : this(DefaultMaximumBytes, DefaultMaximumNodesPerEntry) { }
        internal InstanceGeometryCache(long maximumBytes, int maximumNodesPerEntry)
        {
            if (maximumBytes <= 0 || maximumBytes > DefaultMaximumBytes) throw new ArgumentOutOfRangeException("maximumBytes");
            if (maximumNodesPerEntry <= 0 || maximumNodesPerEntry > DefaultMaximumNodesPerEntry) throw new ArgumentOutOfRangeException("maximumNodesPerEntry");
            MaximumBytes = maximumBytes; MaximumNodesPerEntry = maximumNodesPerEntry;
        }
        private static void Increment(ref long value) { if (value < Int64.MaxValue) value++; }
        internal bool TryGet(DocumentCacheKey key, out InstanceGeometryTemplate template)
        {
            Entry entry;
            if (!entries.TryGetValue(key, out entry)) { Increment(ref misses); template = null; return false; }
            Increment(ref hits); recency.Remove(entry.Recency); recency.AddLast(entry.Recency);
            template = entry.Template; return true;
        }
        internal bool TryAdd(DocumentCacheKey key, IList<InstanceNodeTemplate> nodes, string finalMaterialId)
        {
            if (entries.ContainsKey(key)) { Increment(ref duplicateAdds); return false; }
            if (key.LocalKeyLength == 0 || nodes == null || nodes.Count == 0 || nodes.Count > MaximumNodesPerEntry || String.IsNullOrEmpty(finalMaterialId))
            { Increment(ref rejected); return false; }
            long estimate = 320L + 2L * key.LocalKeyLength + 2L * finalMaterialId.Length, triangles = 0;
            if (estimate > MaximumBytes) { Increment(ref rejected); return false; }
            for (int i = 0; i < nodes.Count; i++)
            {
                InstanceNodeTemplate node = nodes[i];
                if (node == null || node.EstimatedBytes > MaximumBytes - estimate) { Increment(ref rejected); return false; }
                estimate += node.EstimatedBytes;
                triangles = checked(triangles + node.Triangles);
            }
            var copy = new InstanceNodeTemplate[nodes.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = nodes[i];
            var template = new InstanceGeometryTemplate(copy, finalMaterialId, triangles, estimate);
            while (estimate > MaximumBytes - retained)
            {
                LinkedListNode<DocumentCacheKey> oldest = recency.First;
                Entry remove = entries[oldest.Value];
                retained -= remove.Template.EstimatedBytes; entries.Remove(oldest.Value); recency.RemoveFirst(); Increment(ref evictions);
            }
            var entry = new Entry { Template = template, Recency = recency.AddLast(key) };
            entries.Add(key, entry); retained += estimate; Increment(ref added); return true;
        }
        internal void Clear() { entries.Clear(); recency.Clear(); retained = 0; }
    }
}
