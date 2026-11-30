using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using BrightVision.Export;
using BrightVision.Revit;

internal static class QuantitySnapshotFixture
{
    private static int checks;
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }
    private static Dictionary<string, object> Metric(Dictionary<string, object> snapshot, string key)
    { return (Dictionary<string, object>)((Dictionary<string, object>)snapshot["metrics"])[key]; }
    private static Dictionary<string, object> Capture(Element element)
    { return RevitQuantityReader.Capture(element, "123", "document-a", "link-placement-a"); }
    private static void Status(Dictionary<string, object> metric, string expected)
    { Check((string)metric["status"] == expected && metric["value"] == null, "Incorrect missing/error state: " + expected); }

    private static RevitQuantityReader.Diagnostics Diagnose(Element element, RevitQuantityReader.CapturedValues captured)
    {
        Element.Trace.Clear();
        string original = Json.Encode(RevitQuantityReader.Capture(element, "123", "document-a", "link-placement-a", captured));
        string trace = String.Join(",", Element.Trace.ToArray());
        Element.Trace.Clear();
        var diagnostics = new RevitQuantityReader.Diagnostics();
        string measured = Json.Encode(RevitQuantityReader.Capture(element, "123", "document-a", "link-placement-a", captured, diagnostics));
        Check(original == measured, "Diagnostics changed quantity output.");
        Check(trace == String.Join(",", Element.Trace.ToArray()), "Diagnostics added, removed or reordered a native API call.");
        for (int dimension = 1; dimension <= 3; dimension++)
        {
            var count = diagnostics.ForDimension(dimension);
            long reasons = 0, outcomes = 0;
            foreach (long value in count.Reasons) reasons += value;
            foreach (long value in count.Outcomes) outcomes += value;
            Check(reasons == count.Fallback && outcomes == count.Fallback && count.Fallback + count.Reused == 1,
                "Diagnostic reason/outcome partition does not reconcile.");
            for (int stage = 0; stage < 4; stage++)
                Check(count.ApiTicks[stage] >= 0 && count.ApiFailures[stage] <= count.ApiCalls[stage], "Invalid API timing/count.");
        }
        Check(Json.Encode(diagnostics.Statistics()).Contains("get_Parameter"), "Diagnostic report omitted API breakdown.");
        return diagnostics;
    }

    private static void DiagnosticChecks()
    {
        Element element = new Element();
        element.Values.Add(BuiltInParameter.CURVE_ELEM_LENGTH, new Parameter { Number = 10 });
        for (int reason = 0; reason < 7; reason++)
        {
            RevitQuantityReader.CapturedValues captured = reason == 0 ? null : new RevitQuantityReader.CapturedValues(reason == 1 ? new Element() : element);
            if (reason >= 3)
            {
                captured.Observe((long)BuiltInParameter.CURVE_ELEM_LENGTH, reason != 4, reason == 5 ? (double?)null : 10, reason == 6 ? (bool?)null : true);
                if (reason == 3) captured.Observe((long)BuiltInParameter.CURVE_ELEM_LENGTH, true, 10, true);
            }
            var result = Diagnose(element, captured).ForDimension(1);
            Check(result.Reasons[reason] == 1 && result.Outcomes[3] == 1, "Incorrect fallback observation reason.");
            for (int stage = 0; stage < 4; stage++) Check(result.ApiCalls[stage] == 1, "Available fallback API count changed.");
        }
        var empty = Diagnose(new Element(), null).ForDimension(1);
        Check(empty.Outcomes[0] == 1 && empty.ApiCalls[0] == 1 && empty.ApiCalls[1] == 0, "Null lookup must short-circuit.");
        var value = element.Values[BuiltInParameter.CURVE_ELEM_LENGTH];
        value.Present = false;
        var unassigned = Diagnose(element, null).ForDimension(1);
        Check(unassigned.Outcomes[1] == 1 && unassigned.ApiCalls[1] == 1 && unassigned.ApiCalls[2] == 0, "Unset parameter must short-circuit.");
        value.Present = true; value.Type = StorageType.String;
        var nonDouble = Diagnose(element, null).ForDimension(1);
        Check(nonDouble.Outcomes[2] == 1 && nonDouble.ApiCalls[2] == 1 && nonDouble.ApiCalls[3] == 0, "Non-double must short-circuit.");
        value.Type = StorageType.Double;
        foreach (double number in new[] { 0.0, -0.0, -1.0, Double.NaN, Double.PositiveInfinity, Double.NegativeInfinity })
        {
            value.Number = number;
            var result = Diagnose(element, null).ForDimension(1);
            Check(result.Outcomes[number == 0 ? 3 : 4] == 1, "Diagnostic numeric outcome differs from original SI/status logic.");
        }
        value.Number = 10;
        foreach (int stage in new[] { 0, 1, 2, 3 })
        {
            var error = new InvalidOperationException("fixture stage failure");
            element.Error = stage == 0 ? error : null;
            value.HasValueError = stage == 1 ? error : null;
            value.StorageError = stage == 2 ? error : null;
            value.Error = stage == 3 ? error : null;
            var result = Diagnose(element, null).ForDimension(1);
            Check(result.ApiFailures[stage] == 1 && result.Outcomes[5] == 1, "Diagnostic error stage/outcome was lost.");
            for (int later = stage + 1; later < 4; later++) Check(result.ApiCalls[later] == 0, "Native call continued after an exception.");
            foreach (Exception fatal in new Exception[] { new OperationCanceledException(), new OutOfMemoryException() })
            {
                element.Error = stage == 0 ? fatal : null;
                value.HasValueError = stage == 1 ? fatal : null;
                value.StorageError = stage == 2 ? fatal : null;
                value.Error = stage == 3 ? fatal : null;
                var diagnostics = new RevitQuantityReader.Diagnostics();
                bool rethrown = false;
                try { RevitQuantityReader.Capture(element, "123", "document-a", "root", null, diagnostics); }
                catch (Exception caught) { rethrown = Object.ReferenceEquals(fatal, caught); }
                var counts = diagnostics.ForDimension(1);
                Check(rethrown && counts.ApiFailures[stage] == 1 && counts.Outcomes[fatal is OperationCanceledException ? 6 : 7] == 1,
                    "Fatal exception must be timed and rethrown unchanged.");
                Check(diagnostics.ForDimension(2).Fallback == 0, "Capture continued to the next metric after a fatal exception.");
            }
        }
        element.Error = null; value.HasValueError = null; value.StorageError = null; value.Error = null;
        var reuse = new RevitQuantityReader.CapturedValues(element);
        reuse.Observe((long)BuiltInParameter.CURVE_ELEM_LENGTH, true, 10, true);
        var reused = Diagnose(element, reuse).ForDimension(1);
        Check(reused.Reused == 1 && reused.Fallback == 0 && reused.ApiCalls[0] == 0, "Reused metric incurred a native call.");
        var unset = new RevitQuantityReader.CapturedValues(element);
        unset.Observe((long)BuiltInParameter.CURVE_ELEM_LENGTH, true, 10, false);
        Check(Diagnose(element, unset).ForDimension(1).Reused == 1, "Observed unassigned state lost reuse semantics.");
    }

    private static int Main()
    {
        try
        {
            double[] expected = { 0.3048, 0.09290304, 0.028316846592 };
            for (int power = 1; power <= 3; power++)
            {
                QuantityMetric value = QuantitySnapshot.FromInternalValue(1, power);
                Check(value.Status == "available" && Math.Abs(value.Value.Value - expected[power - 1]) < 1e-15, "Dimension power was not preserved.");
                QuantityMetric zero = QuantitySnapshot.FromInternalValue(0, power);
                Check(zero.Status == "available" && zero.Value == 0, "Zero became a missing quantity.");
                foreach (double invalid in new double[] { -0.1, Double.NaN, Double.PositiveInfinity, Double.NegativeInfinity })
                {
                    QuantityMetric rejected = QuantitySnapshot.FromInternalValue(invalid, power);
                    Check(rejected.Status == "invalid" && !rejected.Value.HasValue, "Invalid value was treated as a quantity.");
                }
            }
            bool dimensionRejected = false;
            try { QuantitySnapshot.FromInternalValue(1, 4); } catch (ArgumentOutOfRangeException) { dimensionRejected = true; }
            Check(dimensionRejected, "Unknown quantity dimension was accepted.");

            Element element = new Element();
            Parameter length = new Parameter { Number = 10 };
            Parameter area = new Parameter { Number = 100 };
            Parameter volume = new Parameter { Number = 0 };
            element.Values.Add(BuiltInParameter.CURVE_ELEM_LENGTH, length);
            element.Values.Add(BuiltInParameter.HOST_AREA_COMPUTED, area);
            element.Values.Add(BuiltInParameter.HOST_VOLUME_COMPUTED, volume);
            Dictionary<string, object> snapshot = Capture(element);
            Check((int)snapshot["schemaVersion"] == 1 && (string)snapshot["source"] == "revit-parameters", "Snapshot contract identity failed.");
            Dictionary<string, object> source = (Dictionary<string, object>)snapshot["sourceElement"];
            Check((string)source["uniqueId"] == element.UniqueId && (string)source["elementId"] == "123" && (string)source["documentScope"] == "document-a" && (string)source["linkInstanceScope"] == "link-placement-a", "Source identity was changed.");
            Check(element.Reads.Count == 3 && element.Reads[0] == BuiltInParameter.CURVE_ELEM_LENGTH && element.Reads[1] == BuiltInParameter.HOST_AREA_COMPUTED && element.Reads[2] == BuiltInParameter.HOST_VOLUME_COMPUTED, "Reader did not request exactly the fixed instance built-ins.");
            Check(length.ValueReads == 1 && area.ValueReads == 1 && volume.ValueReads == 1, "Reader repeated or omitted numeric parameter reads.");
            Check((string)Metric(snapshot, "length")["unit"] == "m" && (string)Metric(snapshot, "area")["unit"] == "m2" && (string)Metric(snapshot, "volume")["unit"] == "m3", "SI unit declarations failed.");
            Check((string)Metric(snapshot, "length")["parameter"] == "CURVE_ELEM_LENGTH" && (string)Metric(snapshot, "area")["parameter"] == "HOST_AREA_COMPUTED" && (string)Metric(snapshot, "volume")["parameter"] == "HOST_VOLUME_COMPUTED", "Built-in provenance was lost.");
            Check(Math.Abs((double)Metric(snapshot, "length")["value"] - 3.048) < 1e-14 && Math.Abs((double)Metric(snapshot, "area")["value"] - 9.290304) < 1e-13 && (double)Metric(snapshot, "volume")["value"] == 0, "Reader converted parameters incorrectly.");

            Element absent = new Element();
            Dictionary<string, object> missing = Capture(absent);
            foreach (string key in new string[] { "length", "area", "volume" }) Status(Metric(missing, key), "missing");
            Parameter noValue = new Parameter { Present = false, Number = 900 };
            absent.Values.Add(BuiltInParameter.CURVE_ELEM_LENGTH, noValue);
            Status(Metric(Capture(absent), "length"), "missing");
            Check(noValue.ValueReads == 0, "A parameter without value was still read.");
            absent.Values[BuiltInParameter.CURVE_ELEM_LENGTH] = new Parameter { Type = StorageType.Integer, Number = 10 };
            Status(Metric(Capture(absent), "length"), "invalid");
            absent.Values[BuiltInParameter.CURVE_ELEM_LENGTH] = new Parameter { Error = new InvalidOperationException("host read failed") };
            Status(Metric(Capture(absent), "length"), "unavailable");
            absent.Error = new InvalidOperationException("lookup failed");
            Dictionary<string, object> failedLookup = Capture(absent);
            foreach (string key in new string[] { "length", "area", "volume" }) Status(Metric(failedLookup, key), "unavailable");
            absent.Error = new OperationCanceledException();
            bool cancelled = false; try { Capture(absent); } catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "Cancellation was hidden as a missing quantity.");
            absent.Error = new OutOfMemoryException();
            bool exhausted = false; try { Capture(absent); } catch (OutOfMemoryException) { exhausted = true; }
            Check(exhausted, "Process exhaustion was hidden as a missing quantity.");
            string json = Json.Encode(missing);
            Check(json.Contains("\"value\":null") && !json.Contains("\"value\":0"), "Missing quantity serialized as zero.");
            Element reuseOwner = new Element();
            reuseOwner.Values.Add(BuiltInParameter.CURVE_ELEM_LENGTH, new Parameter { Number = 10 });
            reuseOwner.Values.Add(BuiltInParameter.HOST_AREA_COMPUTED, new Parameter { Number = 100 });
            reuseOwner.Values.Add(BuiltInParameter.HOST_VOLUME_COMPUTED, new Parameter { Number = 0 });
            var observed = new RevitQuantityReader.CapturedValues(reuseOwner);
            observed.Observe((long)BuiltInParameter.CURVE_ELEM_LENGTH, true, 10, true);
            observed.Observe((long)BuiltInParameter.HOST_AREA_COMPUTED, true, 100, true);
            observed.Observe((long)BuiltInParameter.HOST_VOLUME_COMPUTED, true, 0, true);
            var reused = RevitQuantityReader.Capture(reuseOwner, "123", "document-a", "link-placement-a", observed);
            Check(reuseOwner.Reads.Count == 0 && observed.ReusedMetrics == 3, "Proven observations must avoid exactly three redundant native metric reads.");
            Check(Json.Encode(reused) == Json.Encode(Capture(reuseOwner)), "Observed quantities changed units, values, status or provenance.");
            Element foreign = new Element();
            foreign.Values.Add(BuiltInParameter.CURVE_ELEM_LENGTH, new Parameter { Number = 20 });
            var foreignSnapshot = RevitQuantityReader.Capture(foreign, "123", "document-b", "link-placement-b", observed);
            Check(foreign.Reads.Count == 3 && Math.Abs((double)Metric(foreignSnapshot, "length")["value"] - 6.096) < 1e-14,
                "Observations must not cross element/document/link ownership even with the same unique ID.");
            var duplicate = new RevitQuantityReader.CapturedValues(reuseOwner);
            duplicate.Observe((long)BuiltInParameter.CURVE_ELEM_LENGTH, true, 999, true);
            duplicate.Observe((long)BuiltInParameter.CURVE_ELEM_LENGTH, false, 888, true);
            var duplicateSnapshot = RevitQuantityReader.Capture(reuseOwner, "123", "document-a", "link-placement-a", duplicate);
            Check(duplicate.ReusedMetrics == 0 && (double)Metric(duplicateSnapshot, "length")["value"] == (double)Metric(reused, "length")["value"],
                "Same-ID aliases must force the original fixed-built-in read.");
            foreach (int bypass in new[] { 0, 1, 2 })
            {
                var unknown = new RevitQuantityReader.CapturedValues(reuseOwner);
                unknown.Observe((long)BuiltInParameter.CURVE_ELEM_LENGTH, bypass != 0, bypass == 1 ? (double?)null : 999, bypass == 2 ? (bool?)null : true);
                var fallback = RevitQuantityReader.Capture(reuseOwner, "123", "document-a", "link-placement-a", unknown);
                Check(unknown.ReusedMetrics == 0 && (double)Metric(fallback, "length")["value"] == (double)Metric(reused, "length")["value"],
                    "Unconfirmed built-in definition, missing raw or unknown assignment must use native fallback.");
            }
            var unset = new RevitQuantityReader.CapturedValues(reuseOwner);
            unset.Observe((long)BuiltInParameter.CURVE_ELEM_LENGTH, true, 900, false);
            Status(Metric(RevitQuantityReader.Capture(reuseOwner, "123", "document-a", "link-placement-a", unset), "length"), "missing");
            Check(unset.ReusedMetrics == 1, "Observed unset state must remain missing even with a nonzero raw value.");
            foreach (double invalidRaw in new[] { -1.0, Double.NaN, Double.PositiveInfinity })
            {
                var invalidObserved = new RevitQuantityReader.CapturedValues(reuseOwner);
                invalidObserved.Observe((long)BuiltInParameter.HOST_VOLUME_COMPUTED, true, invalidRaw, true);
                Status(Metric(RevitQuantityReader.Capture(reuseOwner, "123", "document-a", "link-placement-a", invalidObserved), "volume"), "invalid");
            }
            DiagnosticChecks();
            Console.WriteLine("PASS: " + checks + " quantity assertions; production reader and diagnostic API trace equivalence with isolated API stubs, no Revit host.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error.ToString()); return 1; }
    }
}
