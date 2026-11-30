// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;

namespace BrightVision.Export
{
    // Export-callback-thread only; values only, with no Revit object/delegate.
    // Caller proves equivalence using its complete stable identity + exact
    // raw/material/LOD signature. Keys are compared in full, ordinally.
    //
    // TryAdd clones all four arrays once. Mutating the original result afterward
    // cannot alter the cache. TryGet lends the owned result WITHOUT another copy:
    // callers MUST treat every returned array as immutable, including after
    // eviction. In particular, do not pass it to an in-place normal validator.
    // The export emission path may borrow these arrays only for read access.
    internal sealed class NativeFaceResultCache
    {
        internal const long DefaultMaximumBytes = 64L * 1024 * 1024;
        internal const int DefaultMaximumEntries = 4096;
        // Conservative allowance for the result/four array headers, entry,
        // linked-list node, dictionary slot/buckets and key string header.
        internal const long EntryOverheadBytes = 512;

        private sealed class Entry
        {
            internal OptimizedFaceMesh Result;
            internal LinkedListNode<string> Recency;
            internal long Bytes;
        }
        private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly LinkedList<string> recency = new LinkedList<string>();
        private long hits, misses, evictions, rejected, added, duplicateAdds, retained;
        internal long MaximumBytes { get; private set; }
        internal int MaximumEntries { get; private set; }
        internal int EntryCount { get { return entries.Count; } }
        internal long Hits { get { return hits; } }
        internal long Misses { get { return misses; } }
        internal long Evictions { get { return evictions; } }
        internal long RejectedEntries { get { return rejected; } }
        internal long AddedEntries { get { return added; } }
        internal long DuplicateAdds { get { return duplicateAdds; } }
        // Owned entries only: not total process memory, caller-held original
        // meshes, or borrowed results still held by callers after eviction.
        internal long RetainedBytes { get { return retained; } }

        internal NativeFaceResultCache() : this(DefaultMaximumBytes, DefaultMaximumEntries) { }
        internal NativeFaceResultCache(long maximumBytes, int maximumEntries)
        {
            if (maximumBytes <= 0 || maximumBytes > DefaultMaximumBytes) throw new ArgumentOutOfRangeException("maximumBytes");
            if (maximumEntries <= 0 || maximumEntries > DefaultMaximumEntries) throw new ArgumentOutOfRangeException("maximumEntries");
            MaximumBytes = maximumBytes; MaximumEntries = maximumEntries;
        }
        private static void Increment(ref long value) { if (value < Int64.MaxValue) value++; }

        internal bool TryGet(string key, out OptimizedFaceMesh result)
        {
            Entry entry;
            if (String.IsNullOrEmpty(key) || !entries.TryGetValue(key, out entry))
            { Increment(ref misses); result = null; return false; }
            Increment(ref hits); recency.Remove(entry.Recency); recency.AddLast(entry.Recency);
            result = entry.Result; return true;
        }

        internal bool TryAdd(string key, OptimizedFaceMesh result)
        {
            if (String.IsNullOrEmpty(key) || !HasValueArrays(result)) { Increment(ref rejected); return false; }
            if (entries.ContainsKey(key)) { Increment(ref duplicateAdds); return false; }
            long bytes = EntryOverheadBytes + 2L * key.Length
                + 8L * (result.Positions.LongLength + result.Normals.LongLength + result.Uv.LongLength)
                + 4L * result.Indices.LongLength;
            // Reject before evicting or cloning, so an oversized face cannot
            // discard useful entries or allocate a second oversized mesh.
            if (bytes > MaximumBytes) { Increment(ref rejected); return false; }
            while (entries.Count >= MaximumEntries || bytes > MaximumBytes - retained) EvictOldest();
            try
            {
                // Evict first so cache-owned array allocation stays within the
                // retained entry budget while cloning the new accepted result.
                var owned = new OptimizedFaceMesh((double[])result.Positions.Clone(), (double[])result.Normals.Clone(),
                    (double[])result.Uv.Clone(), (int[])result.Indices.Clone());
                var node = new LinkedListNode<string>(key);
                var entry = new Entry { Result = owned, Recency = node, Bytes = bytes };
                entries.Add(key, entry); recency.AddLast(node); retained += bytes; Increment(ref added); return true;
            }
            catch (OutOfMemoryException)
            {
                // Cache admission is optional. The caller still owns its
                // already-computed valid result and may emit it without caching.
                Increment(ref rejected); return false;
            }
        }
        private static bool HasValueArrays(OptimizedFaceMesh result)
        {
            // Successful optimizer results were already geometrically validated;
            // only shape/null guards belong here, not another per-vertex pass.
            return result != null && result.Positions != null && result.Normals != null && result.Uv != null && result.Indices != null
                && result.Positions.Length >= 9 && result.Positions.Length % 3 == 0
                && result.Normals.Length == result.Positions.Length && result.Uv.LongLength == result.Positions.LongLength / 3 * 2
                && result.Indices.Length >= 3 && result.Indices.Length % 3 == 0;
        }
        private void EvictOldest()
        {
            LinkedListNode<string> oldest = recency.First;
            Entry entry = entries[oldest.Value];
            retained -= entry.Bytes; entries.Remove(oldest.Value); recency.RemoveFirst(); Increment(ref evictions);
        }
        internal void Clear() { entries.Clear(); recency.Clear(); retained = 0; }
    }
}
