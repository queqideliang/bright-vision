using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

[assembly: AssemblyVersion("1.0.0.0")]

namespace BrightVision.CivilProjectHostAcceptance
{
    // Explicit opt-in SDK test. No UI input, transactions, ActiveView writes,
    // source saves, registration changes, process launching or security changes.
    public sealed class App : IExternalApplication
    {
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
        private UIControlledApplication host;
        private Config config;
        private string boundary;
        private string configurationPath;
        private int assertions;

        public Result OnStartup(UIControlledApplication application)
        {
            string file = Environment.GetEnvironmentVariable("BV_CIVIL_PROJECT_ACCEPTANCE_CONFIG");
            string run = Environment.GetEnvironmentVariable("BV_CIVIL_PROJECT_ACCEPTANCE_RUN_ID");
            Guid nonce;
            if (String.IsNullOrEmpty(file) || !Guid.TryParseExact(run, "N", out nonce) || nonce == Guid.Empty) return Result.Succeeded;
            DirectoryInfo cursor = new FileInfo(Assembly.GetExecutingAssembly().Location).Directory;
            while (cursor != null && !File.Exists(Path.Combine(cursor.FullName, "tools", "bright-revit-exporter", "CivilProject.cs"))) cursor = cursor.Parent;
            if (cursor == null) return Result.Succeeded;
            boundary = Path.Combine(cursor.FullName, "test", "revit-civil-acceptance", "phase2-20261028");
            try
            {
                file = Child(file);
                Config candidate = json.Deserialize<Config>(File.ReadAllText(file, Encoding.UTF8));
                if (candidate == null || candidate.runId != run) return Result.Succeeded;
                candidate.modelPath = Child(candidate.modelPath);
                candidate.outputDirectory = Child(candidate.outputDirectory);
                string expectedOutput = Path.Combine(Path.GetDirectoryName(file), "output");
                if (!SamePath(candidate.outputDirectory, expectedOutput) || Path.GetFileName(Path.GetDirectoryName(file)) != "run-" + run || Path.GetFileName(file) != "config.json") return Result.Succeeded;
                if (Path.GetFileName(candidate.modelPath) != "rst_basic_sample_project.rvt" || !File.Exists(candidate.modelPath) || !File.Exists(candidate.exporterPath)) return Result.Succeeded;
                if (!Sha(candidate.expectedModelSha256) || !Sha(candidate.expectedExporterSha256) || !Sha(candidate.expectedDriverSha256)) return Result.Succeeded;
                if (!String.Equals(Hash(Assembly.GetExecutingAssembly().Location), candidate.expectedDriverSha256, StringComparison.OrdinalIgnoreCase)) return Result.Succeeded;
                config = candidate; configurationPath = file;
                Environment.SetEnvironmentVariable("BV_CIVIL_PROJECT_ACCEPTANCE_CONFIG", null);
                Environment.SetEnvironmentVariable("BV_CIVIL_PROJECT_ACCEPTANCE_RUN_ID", null);
                host = application; host.Idling += OnIdling;
                Status("waiting-for-dedicated-model");
            }
            catch { config = null; }
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        { if (host != null) host.Idling -= OnIdling; return Result.Succeeded; }

        private void OnIdling(object sender, IdlingEventArgs args)
        {
            UIApplication application = sender as UIApplication;
            if (application == null || config == null || application.ActiveUIDocument == null) return;
            host.Idling -= OnIdling;
            Run(application);
        }

        private void Run(UIApplication application)
        {
            UIDocument ui = application.ActiveUIDocument;
            Document document = null;
            ICollection<ElementId> originalSelection = null;
            string originalView = null;
            Stopwatch timer = Stopwatch.StartNew();
            Dictionary<string, object> report = Fields("result", "FAIL", "runId", config.runId,
                "processId", Process.GetCurrentProcess().Id, "revitYear", application.Application.VersionNumber,
                "revitBuild", application.Application.VersionBuild, "sourceSaved", false, "transactionsStarted", false,
                "testMethod", "Official Revit SDK, installed BV 1.6 reader and civil project APIs; independent native references and CSV verification",
                "ribbonClickVerified", false, "nativeWorkbenchWindowVerified", false, "nativeProjectWindowVerified", false,
                "startupNonceConsumed", true, "configurationPath", configurationPath, "configurationSha256", Hash(configurationPath),
                "driver", Fields("path", Assembly.GetExecutingAssembly().Location, "sha256", Hash(Assembly.GetExecutingAssembly().Location)),
                "sdkReadyUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            try
            {
                Require(application.Application.VersionNumber == "2020", "This independently compiled driver targets Revit 2020 only.");
                Require(ui != null && SamePath(ui.Document.PathName, config.modelPath), "Only the exact dedicated official sample copy may be tested.");
                document = ui.Document;
                Require(!document.IsFamilyDocument && document.IsValidObject, "Dedicated project document is not ready.");
                foreach (Document open in application.Application.Documents)
                    Require(open.IsLinked || open.Equals(document), "Another user project is open; refusing SDK test.");
                originalSelection = ui.Selection.GetElementIds(); originalView = Id(ui.ActiveView.Id);
                report["activeViewBefore"] = Fields("id", originalView, "name", ui.ActiveView.Name);
                string modelHash = Hash(config.modelPath);
                report["source"] = Fields("path", config.modelPath, "bytes", new FileInfo(config.modelPath).Length,
                    "expectedSha256", config.expectedModelSha256, "sha256Before", modelHash, "isModifiedBefore", document.IsModified);
                Require(String.Equals(modelHash, config.expectedModelSha256, StringComparison.OrdinalIgnoreCase), "Dedicated sample copy hash differs from the recorded original sample.");
                Require(String.Equals(Hash(config.exporterPath), config.expectedExporterSha256, StringComparison.OrdinalIgnoreCase), "Installed plugin hash mismatch.");
                Assembly assembly = Assembly.LoadFrom(config.exporterPath);
                Require(assembly.GetName().Name == "Bright.Vision.Revit" && assembly.GetName().Version == new Version(1, 6, 0, 0), "Expected exactly BV 1.6.0 production assembly.");
                Require(SamePath(assembly.Location, config.exporterPath), "CLR resolved a different production plugin.");
                report["plugin"] = Fields("path", assembly.Location, "version", assembly.GetName().Version.ToString(), "sha256", Hash(assembly.Location));
                Type reader = assembly.GetType("BrightVision.Revit.RevitCivilQuantityReader", true);
                Type schedule = assembly.GetType("BrightVision.Civil.CivilSchedule", true);
                Type project = assembly.GetType("BrightVision.Civil.CivilProject", true);
                Type store = assembly.GetType("BrightVision.Civil.CivilProjectStore", true);
                object request = Call(reader, "DefaultRequest", ui); Set(request, "Scope", "project");
                Status("reading-native-project");
                object snapshot = Call(reader, "Read", ui, request);
                IList records = (IList)Get(snapshot, "Elements");
                Require(records.Count == 414 && records.Cast<object>().All(row => (bool)Get(row, "Supported")), "Official sample must have exactly 414 supported civil records.");
                Require(records.Cast<object>().Select(row => (string)Get(row, "UniqueId")).Distinct(StringComparer.Ordinal).Count() == records.Count, "Native record identities are duplicated.");
                Save("native-project-snapshot.json", snapshot);
                string nativeFingerprint = NativeFingerprint(snapshot);
                Dictionary<string, Dictionary<string, NativeMetric>> nativeMetrics = new Dictionary<string, Dictionary<string, NativeMetric>>(StringComparer.Ordinal);
                List<Dictionary<string, object>> metricReferences = new List<Dictionary<string, object>>();
                List<Dictionary<string, object>> levelReferences = new List<Dictionary<string, object>>();
                Dictionary<string, int> kinds = new Dictionary<string, int>(StringComparer.Ordinal);
                int available = 0, beamsRawInvalid = 0, beamsResolved = 0;
                foreach (object row in records)
                {
                    string uniqueId = (string)Get(row, "UniqueId");
                    Element element = document.GetElement(uniqueId);
                    Require(element != null && Id(element.Id) == (string)Get(row, "ElementId"), "Record identity differs from native source.");
                    string kind = (string)Get(row, "KindCode");
                    if (!kinds.ContainsKey(kind)) kinds.Add(kind, 0); kinds[kind]++;
                    ElementOnPhaseStatus phase = element.GetPhaseStatus(new ElementId(Int32.Parse((string)Get(request, "PhaseId"), CultureInfo.InvariantCulture)));
                    Require(phase == ElementOnPhaseStatus.New || phase == ElementOnPhaseStatus.Existing, "Excluded historical phase entered supported records.");
                    Require(element.DesignOption == null || Id(element.DesignOption.Id) == (string)Get(request, "DesignOptionId"), "Other design option entered supported records.");
                    Dictionary<string, NativeMetric> metrics = VerifyNativeMetrics(row, element, kind, metricReferences, ref available);
                    nativeMetrics.Add(uniqueId, metrics);
                    Dictionary<string, object> levelReference = VerifyNativeLevel(row, element, kind);
                    levelReferences.Add(levelReference);
                    if (kind == "beam")
                    {
                        if ((string)levelReference["rawLevelId"] == "-1") beamsRawInvalid++;
                        if ((string)levelReference["expectedResolvedLevelId"] != "-1") beamsResolved++;
                    }
                }
                Require(kinds.Count == 4 && kinds["wall"] == 9 && kinds["floor"] == 5 && kinds["structural-column"] == 30 && kinds["beam"] == 370, "Sample civil kind counts differ from the independently recorded baseline.");
                Require(available == 807, "Expected all 807 applicable sample native metrics to be independently verified.");
                Require(beamsRawInvalid == 370, "Sample must preserve all 370 original invalid beam Element.LevelId values.");
                Require(beamsResolved == 370, "All 370 sample beams should resolve from their consistent explicit native reference parameters.");
                report["projectRecordCount"] = records.Count; report["supportedKinds"] = kinds; report["nativeAvailableComparisons"] = available;
                report["beamRawInvalidLevelCount"] = beamsRawInvalid; report["beamResolvedReferenceLevelCount"] = beamsResolved;
                report["independentNativeMetricsVerified"] = true; report["independentNativeLevelsVerified"] = true;
                Save("native-metric-references.json", metricReferences); Save("native-level-references.json", levelReferences);
                VerifyLevelCatalogue(snapshot, document);

                Status("creating-project-settings");
                object profile = Call(project, "Create", snapshot, "SDK acceptance quantity project");
                Require((int)Get(profile, "SchemaVersion") == 1 && (int)Get(profile, "Revision") == 1, "New profile schema or revision is wrong.");
                Require((string)Get(profile, "SourceDocumentScope") == (string)Get(snapshot, "DocumentScope") && SamePath((string)Get(profile, "SourcePath"), document.PathName), "Project is not bound to the exact source path and document identity.");
                Set(profile, "PreferredScope", "project"); Set(profile, "PhaseId", Get(request, "PhaseId")); Set(profile, "DesignOptionId", Get(request, "DesignOptionId"));
                IList quantityLevels = (IList)Get(profile, "QuantityLevels"), mappings = (IList)Get(profile, "LevelMappings"), segments = (IList)Get(profile, "Segments");
                Dictionary<string, string> mappedLevelIds = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (Level level in new FilteredElementCollector(document).OfClass(typeof(Level)).Cast<Level>().OrderBy(level => level.ProjectElevation).ThenBy(level => level.Id.IntegerValue))
                {
                    string quantityId = "Q-" + Id(level.Id);
                    object quantityLevel = NewItem(quantityLevels); Set(quantityLevel, "Id", quantityId); Set(quantityLevel, "Name", "计量层 " + level.Name);
                    Set(quantityLevel, "ElevationMetres", (double?)(level.ProjectElevation * 0.3048)); quantityLevels.Add(quantityLevel);
                    object mapping = NewItem(mappings); Set(mapping, "SourceLevelUniqueId", level.UniqueId); Set(mapping, "QuantityLevelId", quantityId); mappings.Add(mapping);
                    mappedLevelIds.Add(level.UniqueId, quantityId);
                }
                Require(quantityLevels.Count > 0 && mappings.Count == quantityLevels.Count, "Native levels were not mapped one-to-one by their UniqueIds.");
                AddSegment(segments, "SEG-A", "施工段 A"); AddSegment(segments, "SEG-B", "施工段 B"); Call(project, "Touch", profile);
                IList selected = NewRecords(records);
                selected.Add(records.Cast<object>().First(row => (string)Get(row, "KindCode") == "wall"));
                selected.Add(records.Cast<object>().First(row => (string)Get(row, "KindCode") == "beam"));
                IList<ElementId> selectedIds = selected.Cast<object>().Select(row => document.GetElement((string)Get(row, "UniqueId")).Id).ToList();
                ui.Selection.SetElementIds(selectedIds);
                Require(new HashSet<string>(ui.Selection.GetElementIds().Select(Id)).SetEquals(selectedIds.Select(Id)), "SDK selection failed to match chosen wall and beam.");
                Set(request, "Scope", "selection");
                object selectionSnapshot = Call(reader, "Read", ui, request); IList selectionRecords = (IList)Get(selectionSnapshot, "Elements");
                Require(selectionRecords.Count == 2 && new HashSet<string>(selectionRecords.Cast<object>().Select(row => (string)Get(row, "UniqueId"))).SetEquals(selected.Cast<object>().Select(row => (string)Get(row, "UniqueId"))), "Selection reader did not preserve the exact chosen wall and beam.");
                Call(project, "AssignSegment", profile, selectionRecords, "SEG-A");
                HashSet<string> selectedUniqueIds = new HashSet<string>(selectionRecords.Cast<object>().Select(row => (string)Get(row, "UniqueId")), StringComparer.Ordinal);
                IList remainingWallsAndBeams = NewRecords(records);
                foreach (object row in records)
                    if (!selectedUniqueIds.Contains((string)Get(row, "UniqueId")) && ((string)Get(row, "KindCode") == "wall" || (string)Get(row, "KindCode") == "beam")) remainingWallsAndBeams.Add(row);
                Call(project, "AssignSegment", profile, remainingWallsAndBeams, "SEG-B");
                Require(remainingWallsAndBeams.Count == 377 && ((IList)Get(profile, "ElementSegments")).Count == 379, "Segment assignments must cover exactly the chosen and remaining walls and beams.");
                int assignmentRevision = (int)Get(profile, "Revision");
                Call(project, "AssignSegment", profile, selectionRecords, "SEG-A");
                Require((int)Get(profile, "Revision") == assignmentRevision, "An unchanged segment assignment must not create a new revision.");
                Call(project, "Validate", profile);
                object applied = Call(project, "Apply", snapshot, profile);
                Require(!Object.ReferenceEquals(applied, snapshot), "Apply must return an annotated snapshot without mutating native data.");
                VerifyApplied(snapshot, applied, profile, mappedLevelIds, selectedUniqueIds);
                Require(NativeFingerprint(snapshot) == nativeFingerprint && NativeFingerprint(applied) == nativeFingerprint, "Project annotations changed native metrics, identities, levels or scope.");
                Save("selection-native-snapshot.json", selectionSnapshot); Save("project-applied-snapshot.json", applied);
                report["selectedSegmentCount"] = 2; report["remainingWallBeamSegmentCount"] = remainingWallsAndBeams.Count;
                report["unassignedSegmentCount"] = 35; report["nativeSelectionVerified"] = true; report["nativeMetricsPreservedByApply"] = true;

                Status("saving-reloading-project");
                string projectPath = Child(Path.Combine(config.outputDirectory, "quantity-project.json"));
                Require(!File.Exists(projectPath), "Each SDK run needs a fresh output project file.");
                Call(store, "Save", projectPath, profile);
                string firstProjectHash = Hash(projectPath);
                object loaded = Call(store, "Load", projectPath);
                Require(json.Serialize(profile) == json.Serialize(loaded), "Saved project settings differ after loading.");
                object loadedApplied = Call(project, "Apply", snapshot, loaded);
                VerifyApplied(snapshot, loadedApplied, loaded, mappedLevelIds, selectedUniqueIds);
                Require(NativeFingerprint(loadedApplied) == nativeFingerprint, "Reloaded project changed native facts.");
                Set(loaded, "Name", "SDK acceptance quantity project reloaded"); Call(project, "Touch", loaded);
                Call(store, "Save", projectPath, loaded);
                object reloaded = Call(store, "Load", projectPath);
                Require(json.Serialize(loaded) == json.Serialize(reloaded) && (int)Get(reloaded, "Revision") == assignmentRevision + 1, "Atomic save of the same project lost the updated name or revision.");
                Require(firstProjectHash != Hash(projectPath), "Updated profile must produce a changed settings hash.");
                object finalSnapshot = Call(project, "Apply", snapshot, reloaded);
                VerifyApplied(snapshot, finalSnapshot, reloaded, mappedLevelIds, selectedUniqueIds);
                Require(NativeFingerprint(snapshot) == nativeFingerprint && NativeFingerprint(finalSnapshot) == nativeFingerprint, "Save/reload changed native facts or the source snapshot.");
                Save("project-reloaded-snapshot.json", finalSnapshot);
                report["project"] = Fields("id", Get(reloaded, "ProjectId"), "revision", Get(reloaded, "Revision"), "schemaVersion", Get(reloaded, "SchemaVersion"),
                    "sourceDocumentScope", Get(reloaded, "SourceDocumentScope"), "sourcePath", Get(reloaded, "SourcePath"), "quantityLevelCount", quantityLevels.Count,
                    "levelMappingCount", mappings.Count, "segmentCount", segments.Count, "assignmentCount", ((IList)Get(reloaded, "ElementSegments")).Count,
                    "path", projectPath, "firstSavedSha256", firstProjectHash, "reloadedSha256", Hash(projectPath), "saveLoadVerified", true, "replaceVerified", true);

                Status("verifying-project-csv");
                IList finalRecords = (IList)Get(finalSnapshot, "Elements");
                List<Dictionary<string, object>> csvReports = new List<Dictionary<string, object>>();
                foreach (string mode in new[] { "quantity-level", "segment", "element" })
                {
                    string csv = (string)Call(schedule, "ToCsv", finalSnapshot, finalRecords, mode);
                    string path = Child(Path.Combine(config.outputDirectory, "project-" + mode + ".csv"));
                    File.WriteAllText(path, csv, new UTF8Encoding(true));
                    csvReports.Add(VerifyCsv(csv, mode, finalRecords, finalSnapshot, nativeMetrics, path));
                }
                report["csv"] = csvReports; report["csvIndependentNativeCounterpartVerified"] = true;
                report["liveRevitProjectSdkVerified"] = true; report["result"] = "PASS";
            }
            catch (Exception error)
            {
                while (error is TargetInvocationException && error.InnerException != null) error = error.InnerException;
                report["error"] = error.ToString();
            }
            finally
            {
                try
                {
                    if (ui != null && originalSelection != null)
                    {
                        ui.Selection.SetElementIds(originalSelection);
                        bool restored = new HashSet<string>(ui.Selection.GetElementIds().Select(Id)).SetEquals(originalSelection.Select(Id));
                        report["selectionRestored"] = restored; if (!restored) report["result"] = "FAIL";
                    }
                    if (document != null && report.ContainsKey("source"))
                    {
                        Dictionary<string, object> source = (Dictionary<string, object>)report["source"];
                        source["sha256After"] = Hash(config.modelPath); source["isModifiedAfter"] = document.IsModified;
                        source["hashUnchanged"] = Object.Equals(source["sha256Before"], source["sha256After"]);
                        source["isModifiedUnchanged"] = Object.Equals(source["isModifiedBefore"], source["isModifiedAfter"]);
                        report["activeViewAfter"] = Fields("id", Id(ui.ActiveView.Id), "name", ui.ActiveView.Name);
                        report["activeViewUnchanged"] = originalView == Id(ui.ActiveView.Id);
                        if (!(bool)source["hashUnchanged"] || !(bool)source["isModifiedUnchanged"] || !(bool)report["activeViewUnchanged"]) report["result"] = "FAIL";
                    }
                }
                catch (Exception error) { report["cleanupError"] = error.ToString(); report["result"] = "FAIL"; }
                timer.Stop(); report["elapsedSeconds"] = timer.Elapsed.TotalSeconds; report["assertions"] = assertions;
                report["finishedUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                // Status is mutable and the report cannot hash itself.
                report["artifactHashScope"] = "Completed data files only; status and this report are excluded.";
                report["artifacts"] = Directory.GetFiles(config.outputDirectory).Where(path => !path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(path) != "civil-project-host-status.json" && Path.GetFileName(path) != "civil-project-host-report.json")
                    .Select(path => Fields("name", Path.GetFileName(path), "bytes", new FileInfo(path).Length, "sha256", Hash(path))).ToList();
                Save("civil-project-host-report.json", report); Status((string)report["result"] == "PASS" ? "completed" : "failed");
            }
        }

        private Dictionary<string, NativeMetric> VerifyNativeMetrics(object row, Element element, string kind,
            IList<Dictionary<string, object>> references, ref int available)
        {
            BuiltInParameter[] parameters = { BuiltInParameter.CURVE_ELEM_LENGTH, BuiltInParameter.HOST_AREA_COMPUTED, BuiltInParameter.HOST_VOLUME_COMPUTED };
            string[] names = { "Length", "Area", "Volume" };
            Dictionary<string, NativeMetric> metrics = new Dictionary<string, NativeMetric>(StringComparer.Ordinal);
            for (int index = 0; index < names.Length; index++)
            {
                object metric = Get(row, names[index]);
                bool applicable = index == 0 ? kind == "wall" || kind == "beam" : index == 1 ? kind == "wall" || kind == "floor" : true;
                NativeMetric native = new NativeMetric { Status = applicable ? "missing" : "not-applicable", Unit = index == 0 ? "m" : index == 1 ? "m2" : "m3" };
                if (applicable)
                {
                    Parameter parameter = element.get_Parameter(parameters[index]);
                    if (parameter != null && parameter.HasValue)
                    {
                        native.Status = "invalid";
                        if (parameter.StorageType == StorageType.Double)
                        {
                            double number = parameter.AsDouble();
                            if (!Double.IsNaN(number) && !Double.IsInfinity(number) && number >= 0)
                            { native.RawValue = number; native.Value = number * Math.Pow(0.3048, index + 1); native.Status = "available"; }
                        }
                    }
                    Require((string)Get(metric, "Source") == parameters[index].ToString(), "Native metric source mismatch.");
                }
                Require((string)Get(metric, "Status") == native.Status && (string)Get(metric, "Unit") == native.Unit, "Native metric status or unit mismatch.");
                if (native.Value.HasValue)
                {
                    Require(Get(metric, "Value") != null && Close(Convert.ToDouble(Get(metric, "Value"), CultureInfo.InvariantCulture), native.Value.Value), "Metric differs from independently read native raw-to-SI counterpart."); available++;
                }
                else Require(Get(metric, "Value") == null, "Unavailable or inapplicable metric fabricated a value.");
                metrics.Add(names[index], native);
                references.Add(Fields("elementId", Id(element.Id), "uniqueId", element.UniqueId, "kind", kind, "metric", names[index],
                    "status", native.Status, "unit", native.Unit, "rawValue", native.RawValue, "expectedSiValue", native.Value, "reported", metric));
            }
            return metrics;
        }

        private Dictionary<string, object> VerifyNativeLevel(object row, Element element, string kind)
        {
            Document document = element.Document;
            ElementId rawId = element.LevelId; Level rawLevel = document.GetElement(rawId) as Level;
            Require((string)Get(row, "RawLevelId") == Id(rawId) && (string)Get(row, "RawLevelName") == (rawLevel == null ? String.Empty : rawLevel.Name), "Original Element.LevelId or name was not preserved.");
            BuiltInParameter[] parameters = kind == "wall" ? new[] { BuiltInParameter.WALL_BASE_CONSTRAINT }
                : kind == "floor" ? new[] { BuiltInParameter.LEVEL_PARAM }
                : kind == "beam" ? new[] { BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM, BuiltInParameter.FAMILY_LEVEL_PARAM, BuiltInParameter.SCHEDULE_LEVEL_PARAM }
                : new[] { BuiltInParameter.FAMILY_BASE_LEVEL_PARAM, BuiltInParameter.FAMILY_LEVEL_PARAM, BuiltInParameter.SCHEDULE_LEVEL_PARAM };
            List<Dictionary<string, object>> candidates = new List<Dictionary<string, object>>();
            List<KeyValuePair<BuiltInParameter, Level>> valid = new List<KeyValuePair<BuiltInParameter, Level>>();
            bool incomplete = false;
            foreach (BuiltInParameter parameterId in parameters)
            {
                Parameter parameter = element.get_Parameter(parameterId);
                string state = "absent"; string id = null;
                if (parameter != null && parameter.HasValue)
                {
                    state = "invalid-storage";
                    if (parameter.StorageType == StorageType.ElementId)
                    {
                        ElementId referenceId = parameter.AsElementId(); id = Id(referenceId);
                        if (referenceId == null || referenceId.Equals(ElementId.InvalidElementId)) state = "unset";
                        else
                        {
                            Level referenceLevel = document.GetElement(referenceId) as Level;
                            state = referenceLevel == null ? "not-current-document-level" : "valid";
                            if (referenceLevel != null) valid.Add(new KeyValuePair<BuiltInParameter, Level>(parameterId, referenceLevel));
                        }
                    }
                    if (state == "invalid-storage" || state == "not-current-document-level") incomplete = true;
                }
                candidates.Add(Fields("source", parameterId.ToString(), "status", state, "elementId", id));
            }
            int distinct = valid.Select(pair => Id(pair.Value.Id)).Distinct(StringComparer.Ordinal).Count();
            Level expected = rawLevel;
            string expectedSource = rawLevel == null ? String.Empty : "Element.LevelId";
            if (expected == null && distinct == 1 && !incomplete)
            { expected = valid[0].Value; expectedSource = valid[0].Key.ToString(); }
            Require((string)Get(row, "LevelId") == (expected == null ? "-1" : Id(expected.Id)), "Resolved level differs from independent explicit reference-parameter interpretation.");
            Require((string)Get(row, "LevelUniqueId") == (expected == null ? String.Empty : expected.UniqueId) &&
                (string)Get(row, "LevelName") == (expected == null ? "未指定楼层" : expected.Name) && (string)Get(row, "LevelSource") == expectedSource, "Resolved level identity, name or provenance is wrong.");
            return Fields("elementId", Id(element.Id), "uniqueId", element.UniqueId, "kind", kind, "rawLevelId", Id(rawId),
                "rawLevelName", rawLevel == null ? String.Empty : rawLevel.Name, "explicitNativeParameters", candidates,
                "distinctValidReferences", distinct, "incompleteReference", incomplete, "expectedResolvedLevelId", expected == null ? "-1" : Id(expected.Id),
                "expectedResolvedLevelUniqueId", expected == null ? String.Empty : expected.UniqueId, "expectedSource", expectedSource,
                "reportedRawLevelId", Get(row, "RawLevelId"), "reportedResolvedLevelId", Get(row, "LevelId"), "reportedSource", Get(row, "LevelSource"));
        }

        private void VerifyLevelCatalogue(object snapshot, Document document)
        {
            IList catalogue = (IList)Get(snapshot, "Levels");
            List<Level> levels = new FilteredElementCollector(document).OfClass(typeof(Level)).Cast<Level>().ToList();
            Require(catalogue.Count == levels.Count, "Native level catalogue lost a level.");
            foreach (Level level in levels)
            {
                object item = catalogue.Cast<object>().Single(value => (string)Get(value, "UniqueId") == level.UniqueId);
                Require((string)Get(item, "Id") == Id(level.Id) && (string)Get(item, "Name") == level.Name && Get(item, "ElevationMetres") != null &&
                    Close(Convert.ToDouble(Get(item, "ElevationMetres"), CultureInfo.InvariantCulture), level.ProjectElevation * 0.3048), "Level catalogue differs from native identity/name/ProjectElevation metres.");
            }
        }

        private void VerifyApplied(object native, object applied, object profile, IDictionary<string, string> mappedLevelIds, ISet<string> selected)
        {
            Require((string)Get(applied, "ProjectId") == (string)Get(profile, "ProjectId") && (string)Get(applied, "ProjectName") == (string)Get(profile, "Name") &&
                (int)Get(applied, "ProjectRevision") == (int)Get(profile, "Revision"), "Applied snapshot lacks the exact project identity or revision.");
            IList nativeRecords = (IList)Get(native, "Elements"), appliedRecords = (IList)Get(applied, "Elements");
            Require(appliedRecords.Count == nativeRecords.Count, "Applying project settings changed the record count.");
            foreach (object row in appliedRecords)
            {
                string expectedLevel;
                if (!mappedLevelIds.TryGetValue((string)Get(row, "LevelUniqueId"), out expectedLevel)) expectedLevel = String.Empty;
                string kind = (string)Get(row, "KindCode");
                string expectedSegment = selected.Contains((string)Get(row, "UniqueId")) ? "SEG-A" : kind == "wall" || kind == "beam" ? "SEG-B" : String.Empty;
                Require((string)Get(row, "QuantityLevelId") == expectedLevel && (string)Get(row, "SegmentId") == expectedSegment, "Annotations differ from explicit source-level mapping or source-element assignment.");
                Require(((IList)Get(row, "ProjectIssues")).Count == (expectedLevel.Length == 0 ? 1 : 0) + (expectedSegment.Length == 0 ? 1 : 0), "Unmapped/unassigned issues were hidden or duplicated.");
            }
            Require(nativeRecords.Cast<object>().All(row => String.IsNullOrEmpty((string)Get(row, "QuantityLevelId")) && String.IsNullOrEmpty((string)Get(row, "SegmentId")) && ((IList)Get(row, "ProjectIssues")).Count == 0), "Native records were mutated by project Apply.");
        }

        private Dictionary<string, object> VerifyCsv(string text, string mode, IList records, object snapshot,
            IDictionary<string, Dictionary<string, NativeMetric>> nativeMetrics, string path)
        {
            List<List<string>> parsed = ParseCsv(text);
            int headerIndex = parsed.FindIndex(row => row.Count > 0 && row[0] == "分组标识");
            Require(headerIndex >= 0, "Project CSV has no quantity table header.");
            List<string> header = parsed[headerIndex];
            List<List<string>> table = parsed.Skip(headerIndex + 1).TakeWhile(row => row.Count > 1).ToList();
            Dictionary<string, List<object>> expected = records.Cast<object>().GroupBy(row => GroupKey(row, mode), StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
            Require(table.Count == expected.Count, "CSV group count differs from independent source grouping.");
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            string[] metricNames = { "Length", "Area", "Volume" }, metricLabels = { "长度", "面积", "体积" }, units = { "m", "m2", "m3" };
            foreach (List<string> csvRow in table)
            {
                Require(csvRow.Count == header.Count, "CSV row width differs from its header.");
                string[] ids = Cell(csvRow, header, "来源UniqueIds").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                Require(ids.Length > 0 && ids.Distinct(StringComparer.Ordinal).Count() == ids.Length, "CSV contains missing or duplicated source identities.");
                object first = records.Cast<object>().Single(row => (string)Get(row, "UniqueId") == ids[0]);
                string key = GroupKey(first, mode);
                Require(seen.Add(key) && expected.ContainsKey(key), "CSV repeated or invented a group.");
                List<object> members = expected[key];
                Require(new HashSet<string>(ids, StringComparer.Ordinal).SetEquals(members.Select(row => (string)Get(row, "UniqueId"))), "CSV group membership differs from the independently assigned sources.");
                Require(new HashSet<string>(Cell(csvRow, header, "来源ElementIds").Split('\n'), StringComparer.Ordinal).SetEquals(members.Select(row => (string)Get(row, "ElementId"))), "CSV ElementIds differ from native members.");
                Require(Cell(csvRow, header, "记录数") == members.Count.ToString(CultureInfo.InvariantCulture) && Cell(csvRow, header, "受支持记录数") == members.Count.ToString(CultureInfo.InvariantCulture), "CSV source coverage count differs from native membership.");
                Require(Cell(csvRow, header, "计量工程标识") == (string)Get(snapshot, "ProjectId") && Cell(csvRow, header, "计量工程名称") == (string)Get(snapshot, "ProjectName") &&
                    Cell(csvRow, header, "计量工程修订号") == Convert.ToString(Get(snapshot, "ProjectRevision"), CultureInfo.InvariantCulture), "CSV project metadata differs from the reloaded profile.");
                // Appended provenance cells retain one entry per source member,
                // in the same order as 来源UniqueIds. They are not distinct or
                // scalar group labels. Preserve empty entries and CSV formula
                // protection (notably RawLevelId=-1 and leading empty entries).
                List<object> orderedMembers = ids.Select(id => members.Single(member => (string)Get(member, "UniqueId") == id)).ToList();
                string[] provenanceColumns = { "计量层标识", "施工段标识", "原始Element.LevelId", "原始Element.LevelName", "参照层UniqueId", "参照层解析来源", "工程设置问题" };
                string[] provenanceProperties = { "QuantityLevelId", "SegmentId", "RawLevelId", "RawLevelName", "LevelUniqueId", "LevelSource", "ProjectIssues" };
                for (int provenanceIndex = 0; provenanceIndex < provenanceColumns.Length; provenanceIndex++)
                {
                    string property = provenanceProperties[provenanceIndex];
                    string expectedCell = String.Join("\n", orderedMembers.Select(member => property == "ProjectIssues"
                        ? String.Join("；", ((IEnumerable)Get(member, property)).Cast<string>()) : (string)Get(member, property) ?? String.Empty));
                    Require(Cell(csvRow, header, provenanceColumns[provenanceIndex]) == ExpectedCsvText(expectedCell), "CSV per-source provenance differs from the independently matched source order: " + provenanceColumns[provenanceIndex]);
                }
                for (int index = 0; index < metricNames.Length; index++)
                {
                    List<NativeMetric> metrics = members.Select(row => nativeMetrics[(string)Get(row, "UniqueId")][metricNames[index]]).ToList();
                    int valid = metrics.Count(metric => metric.Status == "available");
                    string value = Cell(csvRow, header, "原生" + metricLabels[index] + "(" + units[index] + ")");
                    if (valid > 0) Require(Close(Double.Parse(value, CultureInfo.InvariantCulture), metrics.Where(metric => metric.Value.HasValue).Sum(metric => metric.Value.Value)), "CSV value differs from the sum of independent native parameter counterparts.");
                    else Require(value == "NA", "Inapplicable sample metric must remain NA in the CSV.");
                    string[] statuses = { "available", "missing", "invalid", "unavailable", "not-applicable" }, labels = { "有效数", "缺失数", "无效数", "读取失败数", "不适用数" };
                    for (int statusIndex = 0; statusIndex < statuses.Length; statusIndex++)
                        Require(Cell(csvRow, header, metricLabels[index] + labels[statusIndex]) == metrics.Count(metric => metric.Status == statuses[statusIndex]).ToString(CultureInfo.InvariantCulture), "CSV metric coverage differs from native counterparts.");
                }
            }
            Require(seen.Count == expected.Count, "CSV omitted an expected group.");
            return Fields("mode", mode, "rows", table.Count, "sourceCount", records.Count, "columns", header.Count,
                "path", path, "bytes", new FileInfo(path).Length, "sha256", Hash(path), "independentNativeCounterpartVerified", true);
        }

        private string NativeFingerprint(object snapshot)
        {
            return json.Serialize(Fields("documentScope", Get(snapshot, "DocumentScope"), "sourcePath", Get(snapshot, "SourcePath"),
                "scope", Get(snapshot, "ScopeLabel"), "phase", Get(snapshot, "PhaseLabel"), "option", Get(snapshot, "DesignOptionLabel"),
                "revision", Get(snapshot, "Revision"), "candidateCount", Get(snapshot, "CandidateCount"), "exclusions", Get(snapshot, "Exclusions"),
                "notices", Get(snapshot, "Notices"), "levels", Get(snapshot, "Levels"), "elements", ((IList)Get(snapshot, "Elements")).Cast<object>().Select(row =>
                    Fields("elementId", Get(row, "ElementId"), "uniqueId", Get(row, "UniqueId"), "kind", Get(row, "KindCode"), "supported", Get(row, "Supported"),
                        "rawLevelId", Get(row, "RawLevelId"), "rawLevelName", Get(row, "RawLevelName"), "levelId", Get(row, "LevelId"), "levelName", Get(row, "LevelName"),
                        "levelUniqueId", Get(row, "LevelUniqueId"), "levelSource", Get(row, "LevelSource"), "issues", Get(row, "Issues"),
                        "length", Get(row, "Length"), "area", Get(row, "Area"), "volume", Get(row, "Volume"))).ToList()));
        }

        private static string GroupKey(object row, string mode)
        { return mode == "element" ? (string)Get(row, "UniqueId") : (string)Get(row, mode == "quantity-level" ? "QuantityLevelId" : "SegmentId") + "\0" + (string)Get(row, "KindCode"); }
        private static string ExpectedCsvText(string value)
        {
            int first = 0; while (first < value.Length && (Char.IsWhiteSpace(value[first]) || Char.IsControl(value[first]) || value[first] == '\ufeff')) first++;
            bool leadingControl = value.Length > 0 && (value[0] == '\t' || value[0] == '\r' || value[0] == '\n');
            bool formula = first < value.Length && "=+-@".IndexOf(value[first]) >= 0;
            return leadingControl || formula ? "'" + value : value;
        }
        private static string Cell(IList<string> row, IList<string> header, string name)
        { int index = header.IndexOf(name); if (index < 0) throw new InvalidOperationException("Missing CSV column: " + name); return row[index]; }
        private List<List<string>> ParseCsv(string text)
        {
            List<List<string>> result = new List<List<string>>(); List<string> row = new List<string>(); StringBuilder value = new StringBuilder(); bool quoted = false;
            for (int index = 0; index < text.Length; index++)
            {
                char current = text[index];
                if (current == '"') { if (quoted && index + 1 < text.Length && text[index + 1] == '"') { value.Append('"'); index++; } else quoted = !quoted; }
                else if (!quoted && current == ',') { row.Add(value.ToString()); value.Length = 0; }
                else if (!quoted && (current == '\r' || current == '\n'))
                { if (current == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++; row.Add(value.ToString()); value.Length = 0; result.Add(row); row = new List<string>(); }
                else value.Append(current);
            }
            Require(!quoted && value.Length == 0 && row.Count == 0, "CSV has an unclosed quote or missing final row delimiter."); return result;
        }

        private static void AddSegment(IList segments, string id, string name)
        { object segment = NewItem(segments); Set(segment, "Id", id); Set(segment, "Name", name); segments.Add(segment); }
        private static object NewItem(IList list) { return Activator.CreateInstance(list.GetType().GetGenericArguments()[0], true); }
        private static IList NewRecords(IList source) { return (IList)Activator.CreateInstance(source.GetType()); }
        private void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); assertions++; }
        private static bool Close(double actual, double expected) { return !Double.IsNaN(actual) && !Double.IsInfinity(actual) && Math.Abs(actual - expected) <= Math.Max(1e-10, Math.Abs(expected) * 1e-10); }
        private static object Get(object instance, string name) { return instance.GetType().GetProperty(name).GetValue(instance, null); }
        private static void Set(object instance, string name, object value) { instance.GetType().GetProperty(name).SetValue(instance, value, null); }
        private static object Call(Type type, string name, params object[] values)
        { return type.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Invoke(null, values); }
        private string Child(string path)
        {
            string full = Path.GetFullPath(path), root = Path.GetFullPath(boundary).TrimEnd('\\') + "\\";
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Path leaves this phase's acceptance directory.");
            string cursor = full;
            while (cursor != null && cursor.Length >= root.Length - 1)
            {
                if ((File.Exists(cursor) || Directory.Exists(cursor)) && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Reparse acceptance path.");
                cursor = Path.GetDirectoryName(cursor);
            }
            return full;
        }
        private static bool Sha(string value) { return value != null && value.Length == 64 && value.All(character => "0123456789abcdefABCDEF".IndexOf(character) >= 0); }
        private static string Id(ElementId id) { return id == null ? "-1" : id.IntegerValue.ToString(CultureInfo.InvariantCulture); }
        private static bool SamePath(string a, string b) { return String.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        private static string Hash(string path)
        {
            using (SHA256 sha = SHA256.Create()) using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        private static Dictionary<string, object> Fields(params object[] values)
        { Dictionary<string, object> result = new Dictionary<string, object>(); for (int i = 0; i < values.Length; i += 2) result.Add((string)values[i], values[i + 1]); return result; }
        private void Status(string phase) { Save("civil-project-host-status.json", Fields("runId", config.runId, "phase", phase, "processId", Process.GetCurrentProcess().Id, "utc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture))); }
        private void Save(string name, object value)
        {
            Directory.CreateDirectory(config.outputDirectory);
            string path = Child(Path.Combine(config.outputDirectory, name)), temporary = path + ".tmp";
            File.WriteAllText(temporary, json.Serialize(value), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        }
        private sealed class NativeMetric
        { internal string Status; internal string Unit; internal double? RawValue; internal double? Value; }
        public sealed class Config
        {
            public string runId { get; set; }
            public string modelPath { get; set; }
            public string outputDirectory { get; set; }
            public string exporterPath { get; set; }
            public string expectedExporterSha256 { get; set; }
            public string expectedModelSha256 { get; set; }
            public string expectedDriverSha256 { get; set; }
        }
    }
}
