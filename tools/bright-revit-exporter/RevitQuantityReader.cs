using System;
using System.Collections.Generic;
using System.Diagnostics;
using Autodesk.Revit.DB;
using BrightVision.Export;

namespace BrightVision.Revit
{
    internal static class RevitQuantityReader
    {
        // Export-scoped aggregates only; no parameter/element wrappers retained.
        // Reasons describe observations before the fixed native read, not proof
        // that a missing parameter is stable across exporter callbacks.
        internal sealed class Diagnostics
        {
            internal sealed class Metric
            {
                internal long Reused, Fallback, FallbackTicks;
                internal readonly long[] Reasons = new long[7], Outcomes = new long[8];
                internal readonly long[] ApiCalls = new long[4], ApiTicks = new long[4], ApiFailures = new long[4];
                internal long BeginApi(int stage) { ApiCalls[stage]++; return Stopwatch.GetTimestamp(); }
                internal void EndApi(int stage, long start, bool failed)
                { ApiTicks[stage] += Stopwatch.GetTimestamp() - start; if (failed) ApiFailures[stage]++; }
            }
            private readonly Metric[] metrics = { new Metric(), new Metric(), new Metric() };
            internal Metric ForDimension(int dimension) { return metrics[dimension - 1]; }
            private static double Milliseconds(long ticks) { return ticks * 1000.0 / Stopwatch.Frequency; }
            internal Dictionary<string, object> Statistics()
            {
                var result = new Dictionary<string, object>();
                string[] names = { "length", "area", "volume" };
                string[] reasons = { "noCapturedValues", "differentElement", "notObserved", "sameIdAliases", "unconfirmedBuiltIn", "rawDoubleNotObserved", "assignmentNotObserved" };
                string[] outcomes = { "nullParameter", "unassigned", "nonDouble", "available", "invalidNumber", "unavailable", "cancelled", "outOfMemory" };
                string[] apis = { "get_Parameter", "HasValue", "StorageType", "AsDouble" };
                for (int i = 0; i < metrics.Length; i++)
                {
                    Metric metric = metrics[i];
                    var reasonCounts = new Dictionary<string, object>();
                    var outcomeCounts = new Dictionary<string, object>();
                    var api = new Dictionary<string, object>();
                    for (int j = 0; j < reasons.Length; j++) reasonCounts[reasons[j]] = metric.Reasons[j];
                    for (int j = 0; j < outcomes.Length; j++) outcomeCounts[outcomes[j]] = metric.Outcomes[j];
                    for (int j = 0; j < apis.Length; j++) api[apis[j]] = PackageWriter.Fields(
                        "calls", metric.ApiCalls[j], "milliseconds", Milliseconds(metric.ApiTicks[j]), "failures", metric.ApiFailures[j]);
                    result[names[i]] = PackageWriter.Fields("reusedMetrics", metric.Reused, "nativeFallbackMetrics", metric.Fallback,
                        "nativeFallbackMilliseconds", Milliseconds(metric.FallbackTicks), "fallbackReasons", reasonCounts,
                        "nativeOutcomes", outcomeCounts, "api", api);
                }
                result["scope"] = "Diagnostic only. Fallback reasons are mutually exclusive: no capture, owner mismatch, absent observation, aliases, unconfirmed identity, missing raw double, unknown assignment. They do not prove stable absence. API timings include timestamp overhead and are nested in nativeFallbackMilliseconds and quantitySnapshotMilliseconds; do not add to parent intervals. Fatal exceptions are counted and rethrown. No native calls added or reordered.";
                return result;
            }
        }

        // One live element frame only. Accept only an unambiguous observation
        // whose InternalDefinition confirms the exact built-in ID, never a
        // type fallback, localized-name lookup, or ambiguous same-ID alias.
        internal sealed class CapturedValues
        {
            private sealed class Observation
            {
                internal int Count;
                internal bool Eligible, Assigned, BuiltInConfirmed, RawObserved, AssignmentObserved;
                internal double Raw;
            }
            private readonly Element owner;
            private readonly Observation length = new Observation(), area = new Observation(), volume = new Observation();
            internal int ReusedMetrics { get; private set; }
            internal CapturedValues(Element owner) { this.owner = owner; }
            private Observation Find(long id)
            {
                if (id == (long)BuiltInParameter.CURVE_ELEM_LENGTH) return length;
                if (id == (long)BuiltInParameter.HOST_AREA_COMPUTED) return area;
                if (id == (long)BuiltInParameter.HOST_VOLUME_COMPUTED) return volume;
                return null;
            }
            internal void Observe(long id, bool builtInConfirmed, double? raw, bool? assigned)
            {
                Observation value = Find(id);
                if (value == null) return;
                value.Count++;
                value.BuiltInConfirmed = builtInConfirmed; value.RawObserved = raw.HasValue; value.AssignmentObserved = assigned.HasValue;
                value.Eligible = value.Count == 1 && builtInConfirmed && raw.HasValue && assigned.HasValue;
                if (value.Eligible) { value.Raw = raw.Value; value.Assigned = assigned.Value; }
            }
            internal bool TryRead(Element element, BuiltInParameter builtIn, int dimension, out QuantityMetric metric)
            {
                metric = null;
                if (!Object.ReferenceEquals(owner, element)) return false;
                Observation value = Find((long)builtIn);
                if (value == null || !value.Eligible || value.Count != 1) return false;
                metric = value.Assigned ? QuantitySnapshot.FromInternalValue(value.Raw, dimension) : QuantitySnapshot.Missing();
                ReusedMetrics++;
                return true;
            }
            internal int FallbackReason(Element element, BuiltInParameter builtIn)
            {
                if (!Object.ReferenceEquals(owner, element)) return 1;
                Observation value = Find((long)builtIn);
                if (value == null || value.Count == 0) return 2;
                if (value.Count != 1) return 3;
                if (!value.BuiltInConfirmed) return 4;
                if (!value.RawObserved) return 5;
                return 6;
            }
        }

        internal static Dictionary<string, object> Capture(Element element, string elementId, string documentScope, string linkInstanceScope)
        { return Capture(element, elementId, documentScope, linkInstanceScope, null); }

        internal static Dictionary<string, object> Capture(Element element, string elementId, string documentScope, string linkInstanceScope,
            CapturedValues captured)
        { return Capture(element, elementId, documentScope, linkInstanceScope, captured, null); }

        internal static Dictionary<string, object> Capture(Element element, string elementId, string documentScope, string linkInstanceScope,
            CapturedValues captured, Diagnostics diagnostics)
        {
            if (element == null) throw new ArgumentNullException("element");
            return QuantitySnapshot.Create(element.UniqueId, elementId, documentScope, linkInstanceScope,
                ReadOrCaptured(element, BuiltInParameter.CURVE_ELEM_LENGTH, 1, captured, diagnostics),
                ReadOrCaptured(element, BuiltInParameter.HOST_AREA_COMPUTED, 2, captured, diagnostics),
                ReadOrCaptured(element, BuiltInParameter.HOST_VOLUME_COMPUTED, 3, captured, diagnostics));
        }

        private static QuantityMetric ReadOrCaptured(Element element, BuiltInParameter builtIn, int dimension, CapturedValues captured, Diagnostics diagnostics)
        {
            QuantityMetric metric;
            Diagnostics.Metric counts = diagnostics == null ? null : diagnostics.ForDimension(dimension);
            if (captured != null && captured.TryRead(element, builtIn, dimension, out metric))
            { if (counts != null) counts.Reused++; return metric; }
            if (counts != null)
            {
                counts.Fallback++; counts.Reasons[captured == null ? 0 : captured.FallbackReason(element, builtIn)]++;
                long start = Stopwatch.GetTimestamp();
                try { return ReadDiagnosed(element, builtIn, dimension, counts); }
                finally { counts.FallbackTicks += Stopwatch.GetTimestamp() - start; }
            }
            return Read(element, builtIn, dimension);
        }

        private static QuantityMetric ReadDiagnosed(Element element, BuiltInParameter builtIn, int dimension, Diagnostics.Metric counts)
        {
            int stage = 0;
            long start = counts.BeginApi(stage);
            try
            {
                Parameter parameter = element.get_Parameter(builtIn);
                counts.EndApi(stage, start, false); stage = -1;
                if (parameter == null) { counts.Outcomes[0]++; return QuantitySnapshot.Missing(); }
                stage = 1; start = counts.BeginApi(stage);
                bool assigned = parameter.HasValue;
                counts.EndApi(stage, start, false); stage = -1;
                if (!assigned) { counts.Outcomes[1]++; return QuantitySnapshot.Missing(); }
                stage = 2; start = counts.BeginApi(stage);
                StorageType storage = parameter.StorageType;
                counts.EndApi(stage, start, false); stage = -1;
                if (storage != StorageType.Double) { counts.Outcomes[2]++; return QuantitySnapshot.Invalid(); }
                stage = 3; start = counts.BeginApi(stage);
                double raw = parameter.AsDouble();
                counts.EndApi(stage, start, false); stage = -1;
                QuantityMetric value = QuantitySnapshot.FromInternalValue(raw, dimension);
                counts.Outcomes[value.Status == "available" ? 3 : 4]++;
                return value;
            }
            catch (Exception error)
            {
                if (stage >= 0) counts.EndApi(stage, start, true);
                if (error is OperationCanceledException) { counts.Outcomes[6]++; throw; }
                if (error is OutOfMemoryException) { counts.Outcomes[7]++; throw; }
                counts.Outcomes[5]++;
                return QuantitySnapshot.Unavailable();
            }
        }

        private static QuantityMetric Read(Element element, BuiltInParameter builtIn, int dimension)
        {
            try
            {
                // Fixed instance built-ins only: no localized-name lookup,
                // type-parameter fallback, or displayed/triangulated geometry.
                Parameter parameter = element.get_Parameter(builtIn);
                if (parameter == null || !parameter.HasValue) return QuantitySnapshot.Missing();
                if (parameter.StorageType != StorageType.Double) return QuantitySnapshot.Invalid();
                return QuantitySnapshot.FromInternalValue(parameter.AsDouble(), dimension);
            }
            catch (Exception error)
            {
                // Host parameter failures should leave an explicit unavailable
                // cell, while cancellation and process exhaustion remain fatal.
                if (error is OperationCanceledException || error is OutOfMemoryException) throw;
                return QuantitySnapshot.Unavailable();
            }
        }
    }
}
