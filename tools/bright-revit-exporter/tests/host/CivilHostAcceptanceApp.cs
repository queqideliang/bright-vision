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

namespace BrightVision.CivilHostAcceptance
{
    // Opt-in SDK integration test of our installed plugin, not desktop input.
    public sealed class App : IExternalApplication
    {
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
        private UIControlledApplication host;
        private Config config;
        private string boundary;
        private int assertions;

        public Result OnStartup(UIControlledApplication application)
        {
            string file = Environment.GetEnvironmentVariable("BV_CIVIL_ACCEPTANCE_CONFIG");
            string run = Environment.GetEnvironmentVariable("BV_CIVIL_ACCEPTANCE_RUN_ID");
            if (String.IsNullOrEmpty(file) || String.IsNullOrEmpty(run)) return Result.Succeeded;
            DirectoryInfo cursor = new FileInfo(Assembly.GetExecutingAssembly().Location).Directory;
            while (cursor != null && !File.Exists(Path.Combine(cursor.FullName, "tools", "bright-revit-exporter", "CivilQuantityModel.cs"))) cursor = cursor.Parent;
            if (cursor == null) return Result.Succeeded;
            boundary = Path.Combine(cursor.FullName, "test", "revit-civil-acceptance");
            try
            {
                file = Child(file);
                Config candidate = json.Deserialize<Config>(File.ReadAllText(file, Encoding.UTF8));
                if (candidate == null || candidate.runId != run) return Result.Succeeded;
                candidate.modelPath = Child(candidate.modelPath); candidate.outputDirectory = Child(candidate.outputDirectory);
                if (!File.Exists(candidate.modelPath) || !File.Exists(candidate.exporterPath) || String.IsNullOrEmpty(candidate.expectedExporterSha256)) return Result.Succeeded;
                config = candidate;
                Environment.SetEnvironmentVariable("BV_CIVIL_ACCEPTANCE_CONFIG", null);
                Environment.SetEnvironmentVariable("BV_CIVIL_ACCEPTANCE_RUN_ID", null);
                host = application; host.Idling += OnIdling;
                Status("waiting-for-model");
            }
            catch { config = null; }
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        { if (host != null) host.Idling -= OnIdling; return Result.Succeeded; }

        private void OnIdling(object sender, IdlingEventArgs args)
        {
            UIApplication application = sender as UIApplication;
            if (application == null || config == null) return;
            if (application.ActiveUIDocument == null) return;
            host.Idling -= OnIdling;
            Run(application);
        }

        private void Run(UIApplication application)
        {
            UIDocument ui = application.ActiveUIDocument;
            Document document = null;
            ICollection<ElementId> originalSelection = null;
            Stopwatch timer = Stopwatch.StartNew();
            Dictionary<string, object> report = Fields("result", "FAIL", "runId", config.runId,
                "processId", Process.GetCurrentProcess().Id, "revitYear", application.Application.VersionNumber,
                "revitBuild", application.Application.VersionBuild, "sourceSaved", false,
                "testMethod", "Official Revit SDK, installed production reader/schedule/focus resolver; no Ribbon mouse automation",
                "ribbonClickVerified", false, "nativeWorkbenchWindowVerified", false);
            try
            {
                Require(ui != null && SamePath(ui.Document.PathName, config.modelPath), "Only the dedicated sample copy may be tested.");
                document = ui.Document;
                foreach (Document open in application.Application.Documents)
                    Require(open.IsLinked || open.Equals(document), "Another user project is open; refusing SDK test.");
                report["source"] = Fields("path", config.modelPath, "bytes", new FileInfo(config.modelPath).Length,
                    "sha256Before", Hash(config.modelPath), "isModifiedBefore", document.IsModified);
                Require(String.Equals(Hash(config.exporterPath), config.expectedExporterSha256, StringComparison.OrdinalIgnoreCase), "Installed plugin hash mismatch.");
                Assembly assembly = Assembly.LoadFrom(config.exporterPath);
                Require(assembly.GetName().Name == "Bright.Vision.Revit" && assembly.GetName().Version == new Version(1, 5, 0, 0), "Expected exactly BV 1.5.0.");
                Require(SamePath(assembly.Location, config.exporterPath), "CLR resolved a different plugin.");
                report["plugin"] = Fields("path", assembly.Location, "version", assembly.GetName().Version.ToString(), "sha256", Hash(assembly.Location));
                Type reader = assembly.GetType("BrightVision.Revit.RevitCivilQuantityReader", true);
                Type schedule = assembly.GetType("BrightVision.Civil.CivilSchedule", true);
                Type command = assembly.GetType("BrightVision.Revit.CivilQuantityCommand", true);
                object request = Call(reader, "DefaultRequest", ui);
                Set(request, "Scope", "project");
                Status("reading-project");
                object snapshot = Call(reader, "Read", ui, request);
                IList records = (IList)Get(snapshot, "Elements");
                Require(records.Count > 0, "Sample produced no civil records.");
                Save("project-snapshot.json", snapshot);
                string groupedCsv = (string)Call(schedule, "ToCsv", snapshot, records, "kind");
                File.WriteAllText(Path.Combine(config.outputDirectory, "project-summary.csv"), groupedCsv, new UTF8Encoding(true));
                File.WriteAllText(Path.Combine(config.outputDirectory, "project-details.csv"), (string)Call(schedule, "ToCsv", snapshot, records, "element"), new UTF8Encoding(true));
                List<Dictionary<string, object>> references = new List<Dictionary<string, object>>();
                Dictionary<string, int> kinds = new Dictionary<string, int>(StringComparer.Ordinal);
                int available = 0;
                foreach (object row in records)
                {
                    Element element = document.GetElement((string)Get(row, "UniqueId"));
                    Require(element != null && Id(element.Id) == (string)Get(row, "ElementId"), "Record identity differs from native source.");
                    if (!(bool)Get(row, "Supported")) continue;
                    string kind = (string)Get(row, "KindCode");
                    if (!kinds.ContainsKey(kind)) kinds.Add(kind, 0); kinds[kind]++;
                    ElementOnPhaseStatus phase = element.GetPhaseStatus(new ElementId(Int32.Parse((string)Get(request, "PhaseId"), CultureInfo.InvariantCulture)));
                    Require(phase == ElementOnPhaseStatus.New || phase == ElementOnPhaseStatus.Existing, "Mixed historical/demolished phase entered supported result.");
                    ElementId option = element.DesignOption == null ? ElementId.InvalidElementId : element.DesignOption.Id;
                    Require(option == ElementId.InvalidElementId || Id(option) == (string)Get(request, "DesignOptionId"), "Other design option entered the result.");
                    object[] parameters = { BuiltInParameter.CURVE_ELEM_LENGTH, BuiltInParameter.HOST_AREA_COMPUTED, BuiltInParameter.HOST_VOLUME_COMPUTED };
                    string[] names = { "Length", "Area", "Volume" };
                    for (int index = 0; index < names.Length; index++)
                    {
                        object metric = Get(row, names[index]);
                        string status = (string)Get(metric, "Status");
                        bool applicable = index == 0 ? kind == "wall" || kind == "beam" : index == 1 ? kind == "wall" || kind == "floor" : true;
                        if (!applicable)
                        {
                            Require(status == "not-applicable" && Get(metric, "Value") == null, "Non-applicable business metric must remain N/A.");
                            continue;
                        }
                        Require(status != "not-applicable", "An applicable metric must not silently become N/A.");
                        Require((string)Get(metric, "Unit") == (index == 0 ? "m" : index == 1 ? "m2" : "m3"), "Native metric unit mismatch.");
                        Require((string)Get(metric, "Source") == parameters[index].ToString(), "Native metric source mismatch.");
                        Parameter parameter = element.get_Parameter((BuiltInParameter)parameters[index]);
                        string nativeStatus = "missing"; double? raw = null, value = null;
                        if (parameter != null && parameter.HasValue)
                        {
                            nativeStatus = "invalid";
                            if (parameter.StorageType == StorageType.Double)
                            {
                                double number = parameter.AsDouble();
                                if (!Double.IsNaN(number) && !Double.IsInfinity(number) && number >= 0)
                                { raw = number; value = number * Math.Pow(0.3048, index + 1); nativeStatus = "available"; }
                            }
                        }
                        Require(status == nativeStatus, "Metric status differs from independently read native parameter.");
                        if (value.HasValue)
                        {
                            Require(Get(metric, "Value") != null, "An available native metric must have a non-null value, including zero.");
                            double actual = Convert.ToDouble(Get(metric, "Value"), CultureInfo.InvariantCulture);
                            Require(Math.Abs(actual - value.Value) <= Math.Max(1e-10, Math.Abs(value.Value) * 1e-10), "SI value differs from independent native conversion."); available++;
                        }
                        else Require(Get(metric, "Value") == null, "Unavailable native metric must not fabricate a number.");
                        references.Add(Fields("elementId", Id(element.Id), "uniqueId", element.UniqueId, "kind", kind,
                            "metric", names[index], "status", nativeStatus, "rawValue", raw, "expectedSiValue", value, "reported", metric));
                    }
                }
                Require(available > 0, "No available native metric was independently checked.");
                report["nativeAvailableComparisons"] = available; report["supportedKinds"] = kinds;
                Save("native-references.json", references);

                originalSelection = ui.Selection.GetElementIds();
                IList selectedRecords = (IList)Activator.CreateInstance(records.GetType());
                HashSet<string> chosenKinds = new HashSet<string>(StringComparer.Ordinal);
                foreach (object row in records)
                    if ((bool)Get(row, "Supported") && chosenKinds.Add((string)Get(row, "KindCode"))) selectedRecords.Add(row);
                IList<ElementId> selectedIds = (IList<ElementId>)Call(command, "ResolveFocus", document, selectedRecords);
                Require(new HashSet<string>(selectedIds.Select(Id)).SetEquals(selectedRecords.Cast<object>().Select(x => (string)Get(x, "ElementId"))), "Resolved focus IDs must match the original chosen source records.");
                ui.Selection.SetElementIds(selectedIds);
                Require(new HashSet<int>(ui.Selection.GetElementIds().Select(x => x.IntegerValue)).SetEquals(selectedIds.Select(x => x.IntegerValue)), "Native selection differs from resolved row identities.");
                Set(request, "Scope", "selection");
                object selection = Call(reader, "Read", ui, request);
                IList selectedRead = (IList)Get(selection, "Elements");
                Require(selectedRead.Count == selectedRecords.Count, "Selection scope must contain exactly the selected supported records.");
                Require(new HashSet<string>(selectedRead.Cast<object>().Select(x => (string)Get(x, "UniqueId"))).SetEquals(selectedRecords.Cast<object>().Select(x => (string)Get(x, "UniqueId"))), "Selection scope must preserve the exact source UniqueId set.");
                report["selectionScopeCount"] = selectedRead.Count; report["nativeSelectionVerified"] = true;
                Save("selection-snapshot.json", selection);
                Set(request, "Scope", "view");
                object viewSnapshot = Call(reader, "Read", ui, request);
                Save("view-snapshot.json", viewSnapshot);
                report["viewScopeCount"] = ((IList)Get(viewSnapshot, "Elements")).Count;
                report["projectRecordCount"] = records.Count;

                Status("checking-refresh");
                long beforeRevision = Convert.ToInt64(Call(reader, "Revision", document), CultureInfo.InvariantCulture);
                WallType wallType = new FilteredElementCollector(document).OfClass(typeof(WallType)).Cast<WallType>().FirstOrDefault(x => x.Kind == WallKind.Basic);
                Level level = new FilteredElementCollector(document).OfClass(typeof(Level)).Cast<Level>().OrderBy(x => x.Elevation).FirstOrDefault();
                Require(wallType != null && level != null, "Known wall refresh test needs a basic wall type and level.");
                string newWallId = null;
                using (TransactionGroup group = new TransactionGroup(document, "BV SDK acceptance temporary refresh fixture"))
                {
                    group.Start();
                    try
                    {
                        using (Transaction transaction = new Transaction(document, "Create temporary wall in dedicated sample copy"))
                        {
                            transaction.Start();
                            Wall wall = Wall.Create(document, Line.CreateBound(new XYZ(1000, 1000, level.Elevation), new XYZ(1010, 1000, level.Elevation)), wallType.Id, level.Id, 10, 0, false, false);
                            wall.CreatedPhaseId = new ElementId(Int32.Parse((string)Get(request, "PhaseId"), CultureInfo.InvariantCulture));
                            newWallId = wall.UniqueId;
                            transaction.Commit();
                        }
                        Require(Convert.ToInt64(Call(reader, "Revision", document), CultureInfo.InvariantCulture) > beforeRevision, "Model change must invalidate the previous snapshot revision.");
                        Set(request, "Scope", "project");
                        object refreshed = Call(reader, "Read", ui, request);
                        Require(((IEnumerable)Get(refreshed, "Elements")).Cast<object>().Any(x => (string)Get(x, "UniqueId") == newWallId), "Refreshed project snapshot must include the newly created wall.");
                        report["refreshAfterNativeChangeVerified"] = true;
                    }
                    finally { if (group.GetStatus() == TransactionStatus.Started) group.RollBack(); }
                }
                Require(document.GetElement(newWallId) == null, "Temporary test wall must be rolled back.");
                report["temporaryFixtureRolledBack"] = true;
                report["result"] = "PASS";
            }
            catch (Exception error)
            {
                while (error is TargetInvocationException && error.InnerException != null) error = error.InnerException;
                report["error"] = error.ToString();
            }
            finally
            {
                if (ui != null && originalSelection != null) try { ui.Selection.SetElementIds(originalSelection); } catch { }
                timer.Stop(); report["elapsedSeconds"] = timer.Elapsed.TotalSeconds; report["assertions"] = assertions;
                if (document != null && report.ContainsKey("source"))
                {
                    Dictionary<string, object> source = (Dictionary<string, object>)report["source"];
                    source["sha256After"] = Hash(config.modelPath); source["isModifiedAfter"] = document.IsModified;
                    source["hashUnchanged"] = Object.Equals(source["sha256Before"], source["sha256After"]);
                    if (!(bool)source["hashUnchanged"]) report["result"] = "FAIL";
                }
                report["finishedUtc"] = DateTime.UtcNow.ToString("o");
                Save("civil-host-report.json", report); Status((string)report["result"] == "PASS" ? "completed" : "failed");
            }
        }

        private void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); assertions++; }
        private static object Get(object instance, string name) { return instance.GetType().GetProperty(name).GetValue(instance, null); }
        private static void Set(object instance, string name, object value) { instance.GetType().GetProperty(name).SetValue(instance, value, null); }
        private static object Call(Type type, string name, params object[] values)
        { return type.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Invoke(null, values); }
        private string Child(string path)
        {
            string full = Path.GetFullPath(path), root = Path.GetFullPath(boundary).TrimEnd('\\') + "\\";
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Path leaves the acceptance directory.");
            string cursor = full;
            while (cursor != null && cursor.Length >= root.Length - 1)
            {
                if ((File.Exists(cursor) || Directory.Exists(cursor)) && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Reparse acceptance path.");
                cursor = Path.GetDirectoryName(cursor);
            }
            return full;
        }
        private static string Id(ElementId id) { return id.IntegerValue.ToString(CultureInfo.InvariantCulture); }
        private static bool SamePath(string a, string b) { return String.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        private static string Hash(string path)
        {
            using (SHA256 sha = SHA256.Create()) using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
        private static Dictionary<string, object> Fields(params object[] values)
        { Dictionary<string, object> result = new Dictionary<string, object>(); for (int i = 0; i < values.Length; i += 2) result.Add((string)values[i], values[i + 1]); return result; }
        private void Status(string phase) { Save("civil-host-status.json", Fields("runId", config.runId, "phase", phase, "processId", Process.GetCurrentProcess().Id, "utc", DateTime.UtcNow.ToString("o"))); }
        private void Save(string name, object value)
        {
            Directory.CreateDirectory(config.outputDirectory);
            string path = Path.Combine(config.outputDirectory, name), temp = path + ".tmp";
            File.WriteAllText(temp, json.Serialize(value), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        public sealed class Config
        {
            public string runId { get; set; }
            public string modelPath { get; set; }
            public string outputDirectory { get; set; }
            public string exporterPath { get; set; }
            public string expectedExporterSha256 { get; set; }
        }
    }
}
