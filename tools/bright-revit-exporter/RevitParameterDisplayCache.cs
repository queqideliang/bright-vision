// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Autodesk.Revit.DB;

namespace BrightVision.Revit
{
    // One synchronous, read-only export session only. Document Units and UI
    // language/culture must remain unchanged for the lifetime of this session.
    // Begin/Format/Dispose run on the owning Revit API thread. Parameter and
    // Element wrappers never enter the retained cache. Begin's context is only
    // for the current Capture call and must not cross callbacks or model edits.
    internal sealed class RevitParameterDisplayCache : IDisposable
    {
        internal const int DefaultMaximumEntries = 16384;
        internal const long DefaultMaximumBytes = 8L * 1024 * 1024;
        internal const long EntryOverheadBytes = 256;
        internal const long DocumentOverheadBytes = 128;

        internal sealed class ElementContext : IDisposable
        {
            internal RevitParameterDisplayCache Owner;
            internal Element Element;
            internal int DocumentOrdinal;
            internal long TypeId;
            internal bool Eligible;
            public void Dispose() { Element = null; Owner = null; Eligible = false; }
        }
        private sealed class DocumentComparer : IEqualityComparer<Document>
        {
            internal static readonly DocumentComparer Instance = new DocumentComparer();
            public bool Equals(Document a, Document b) { return Object.Equals(a, b); }
            public int GetHashCode(Document value) { return value == null ? 0 : value.GetHashCode(); }
        }
        private struct Key : IEquatable<Key>
        {
            internal int DocumentOrdinal;
            internal long TypeId, ParameterId, RawBits;
            internal string Name;
            public bool Equals(Key other)
            { return DocumentOrdinal == other.DocumentOrdinal && TypeId == other.TypeId && ParameterId == other.ParameterId && RawBits == other.RawBits && String.Equals(Name, other.Name, StringComparison.Ordinal); }
            public override bool Equals(object other) { return other is Key && Equals((Key)other); }
            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = DocumentOrdinal;
                    hash = hash * 397 ^ TypeId.GetHashCode(); hash = hash * 397 ^ ParameterId.GetHashCode();
                    hash = hash * 397 ^ RawBits.GetHashCode(); return hash * 397 ^ StringComparer.Ordinal.GetHashCode(Name);
                }
            }
        }
        private sealed class Entry
        {
            internal string Value;
            internal long Bytes;
            internal LinkedListNode<Key> Node;
        }
        private readonly Dictionary<Document, int> documents = new Dictionary<Document, int>(DocumentComparer.Instance);
        private readonly Dictionary<Key, Entry> values = new Dictionary<Key, Entry>();
        private readonly LinkedList<Key> recency = new LinkedList<Key>();
        private long hits, misses, bypasses, formatCalls, rejected, retained, evictions, overrideQueries, overrideQueryFailures, valueStateQueryFailures;
        private long hasValueTicks, overrideQueryTicks, formatCallTicks;
        private bool disposed;
        internal int MaximumEntries { get; private set; }
        internal long MaximumBytes { get; private set; }
        internal int EntryCount { get { return values.Count; } }
        internal int DocumentCount { get { return documents.Count; } }
        internal long Hits { get { return hits; } }
        internal long Misses { get { return misses; } }
        internal long Bypasses { get { return bypasses; } }
        internal long FormatCalls { get { return formatCalls; } }
        internal long RejectedEntries { get { return rejected; } }
        internal long Evictions { get { return evictions; } }
        internal long FormatOptionQueries { get { return overrideQueries; } }
        internal long FormatOptionQueryFailures { get { return overrideQueryFailures; } }
        internal long ValueStateQueryFailures { get { return valueStateQueryFailures; } }
        internal double HasValueMilliseconds { get { return hasValueTicks * 1000.0 / Stopwatch.Frequency; } }
        internal double OverrideQueryMilliseconds { get { return overrideQueryTicks * 1000.0 / Stopwatch.Frequency; } }
        internal double FormatCallMilliseconds { get { return formatCallTicks * 1000.0 / Stopwatch.Frequency; } }
        // Conservative retained strings/key/slot/doc-registry estimate, not a
        // total-process or native Document memory measurement.
        internal long RetainedBytes { get { return retained; } }

        internal RevitParameterDisplayCache() : this(DefaultMaximumEntries, DefaultMaximumBytes) { }
        internal RevitParameterDisplayCache(int maximumEntries, long maximumBytes)
        {
            if (maximumEntries <= 0 || maximumEntries > DefaultMaximumEntries) throw new ArgumentOutOfRangeException("maximumEntries");
            if (maximumBytes <= 0 || maximumBytes > DefaultMaximumBytes) throw new ArgumentOutOfRangeException("maximumBytes");
            MaximumEntries = maximumEntries; MaximumBytes = maximumBytes;
        }
        private static void Increment(ref long value) { if (value < Int64.MaxValue) value++; }
        private static long IdValue(ElementId id)
        {
#if REVIT_2024_OR_GREATER
            return id.Value;
#else
            return id.IntegerValue;
#endif
        }

        internal ElementContext Begin(Element element)
        {
            var context = new ElementContext { Owner = this, Element = element };
            if (disposed || element == null) return context;
            try
            {
                Document document = element.Document;
                if (document == null) return context;
                ElementId type = element.GetTypeId();
                if (type == null) return context;
                long typeId = IdValue(type);
                if (typeId < 0) return context;
                int ordinal;
                if (!documents.TryGetValue(document, out ordinal))
                {
                    // Also bound the document registry; different opened docs
                    // remain distinct even with identical saved paths/titles.
                    if (documents.Count >= MaximumEntries || DocumentOverheadBytes > MaximumBytes - retained) return context;
                    ordinal = documents.Count + 1; documents.Add(document, ordinal); retained += DocumentOverheadBytes;
                }
                context.DocumentOrdinal = ordinal; context.TypeId = typeId; context.Eligible = true;
            }
            catch (Exception) { } // An unavailable native context simply bypasses formatting reuse.
            return context;
        }

        // Called only for StorageType.Double AFTER the caller reads AsDouble.
        // The original raw number remains caller-owned and is never substituted.
        internal string Format(ElementContext context, Parameter parameter, ElementId nativeParameterId, string name, long parameterId, double raw)
        {
            bool? observedAssignment;
            return Format(context, parameter, nativeParameterId, name, parameterId, raw, out observedAssignment);
        }

        internal string Format(ElementContext context, Parameter parameter, ElementId nativeParameterId, string name, long parameterId, double raw,
            out bool? observedAssignment)
        {
            observedAssignment = null;
            if (parameter == null) throw new ArgumentNullException("parameter");
            if (disposed || context == null || context.Owner != this || !context.Eligible || context.Element == null
                || nativeParameterId == null || name == null || Double.IsNaN(raw) || Double.IsInfinity(raw))
                return Bypass(parameter);
            // UseDefault proves formatting source, not assignment state. An
            // unset numeric parameter must not alias an assigned zero/default
            // merely because AsDouble supplied the same bits.
            bool assigned;
            long step = Stopwatch.GetTimestamp();
            try { assigned = parameter.HasValue; }
            catch (Exception) { hasValueTicks += Stopwatch.GetTimestamp() - step; Increment(ref valueStateQueryFailures); return Bypass(parameter); }
            hasValueTicks += Stopwatch.GetTimestamp() - step;
            observedAssignment = assigned;
            if (!assigned) return Bypass(parameter);
            bool useDefault = false;
            step = Stopwatch.GetTimestamp();
            try
            {
                if (IdValue(nativeParameterId) == parameterId)
                {
                    Increment(ref overrideQueries);
                    // Do this for EVERY lookup, including potential hits. Two
                    // instances of the same type may have different overrides.
                    using (FormatOptions format = context.Element.GetParameterFormatOptions(nativeParameterId))
                        useDefault = format != null && format.UseDefault;
                }
            }
            catch (Exception) { overrideQueryTicks += Stopwatch.GetTimestamp() - step; Increment(ref overrideQueryFailures); return Bypass(parameter); }
            overrideQueryTicks += Stopwatch.GetTimestamp() - step;
            if (!useDefault) return Bypass(parameter);
            var key = new Key { DocumentOrdinal = context.DocumentOrdinal, TypeId = context.TypeId,
                ParameterId = parameterId, Name = name, RawBits = BitConverter.DoubleToInt64Bits(raw) };
            Entry existing;
            if (values.TryGetValue(key, out existing))
            {
                // Recency changes only after assignment and per-element override guards pass.
                if (existing.Node != recency.Last) { recency.Remove(existing.Node); recency.AddLast(existing.Node); }
                Increment(ref hits); return existing.Value;
            }
            Increment(ref misses); string value = OriginalFormat(parameter);
            long bytes = EntryOverheadBytes + 2L * name.Length + (value == null ? 0 : 2L * value.Length);
            long documentBytes = documents.Count * DocumentOverheadBytes;
            // Reject impossible admissions before eviction. A large one-off string must not
            // flush useful entries. The original result/exception has already been obtained once.
            if (bytes > MaximumBytes - documentBytes) { Increment(ref rejected); return value; }
            LinkedListNode<Key> node = null;
            try
            {
                node = new LinkedListNode<Key>(key);
                var entry = new Entry { Value = value, Bytes = bytes, Node = node };
                while (values.Count >= MaximumEntries || bytes > MaximumBytes - retained)
                {
                    LinkedListNode<Key> oldest = recency.First;
                    Entry removed = values[oldest.Value];
                    values.Remove(oldest.Value); recency.RemoveFirst(); retained -= removed.Bytes; Increment(ref evictions);
                }
                values.Add(key, entry); recency.AddLast(node); retained += bytes;
            }
            catch (OutOfMemoryException) { Increment(ref rejected); } // Formatting result remains valid without cache admission.
            return value;
        }
        private string Bypass(Parameter parameter) { Increment(ref bypasses); return OriginalFormat(parameter); }
        private string OriginalFormat(Parameter parameter)
        {
            Increment(ref formatCalls);
            long step = Stopwatch.GetTimestamp();
            try { return parameter.AsValueString(); }
            finally { formatCallTicks += Stopwatch.GetTimestamp() - step; }
        }
        public void Dispose() { disposed = true; values.Clear(); recency.Clear(); documents.Clear(); retained = 0; }
    }
}
