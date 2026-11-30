using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

[assembly: AssemblyTitle("Bright Vision isolated Revit host acceptance")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]

namespace BrightVision.HostAcceptance
{
    // Test-only, opt-in startup application. This does not alter or reconstruct
    // the production exporter. It invokes that verified installed assembly in
    // an actual Revit API context, with independent native parameter references.
    public sealed class App : IExternalApplication
    {
        private const BindingFlags AllInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags AllStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private const int MaximumReferences = 2000;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue, RecursionLimit = 100 };
        private UIControlledApplication controlled;
        private Config config;
        private bool started;

        public Result OnStartup(UIControlledApplication application)
        {
            // A manifest left behind cannot activate the test in an ordinary
            // Revit session: both process-scoped opt-ins must match a config
            // beneath this workspace's dedicated acceptance directory.
            try
            {
                string configPath = Environment.GetEnvironmentVariable("BRIGHT_HOST_ACCEPTANCE_CONFIG");
                string runId = Environment.GetEnvironmentVariable("BRIGHT_HOST_ACCEPTANCE_RUN_ID");
                if (String.IsNullOrWhiteSpace(configPath) || String.IsNullOrWhiteSpace(runId)) return Result.Succeeded;
                string workspace = FindWorkspace();
                if (workspace == null) return Result.Succeeded;
                string boundary = Path.Combine(workspace, "test", "revit-host-acceptance");
                configPath = RequireChildPath(configPath, boundary);
                if (!File.Exists(configPath)) return Result.Succeeded;
                Config candidate = json.Deserialize<Config>(File.ReadAllText(configPath, Encoding.UTF8));
                if (candidate == null || !String.Equals(runId, candidate.runId, StringComparison.Ordinal)) return Result.Succeeded;
                candidate.Validate(boundary);
                config = candidate;
                Environment.SetEnvironmentVariable("BRIGHT_HOST_ACCEPTANCE_CONFIG", null);
                Environment.SetEnvironmentVariable("BRIGHT_HOST_ACCEPTANCE_RUN_ID", null);
                Directory.CreateDirectory(config.outputDirectory);
                WriteStatus("waiting-for-idling", "Configured; no document opened or export executed yet.");
                controlled = application;
                controlled.Idling += OnIdling;
            }
            catch
            {
                // Invalid opt-in is inert. Never turn a user's normal Revit
                // startup into a test failure dialog or an unsolicited export.
                config = null;
            }
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            if (controlled != null) controlled.Idling -= OnIdling;
            return Result.Succeeded;
        }

        private void OnIdling(object sender, IdlingEventArgs args)
        {
            if (started || config == null) return;
            started = true;
            if (controlled != null) controlled.Idling -= OnIdling;
            UIApplication application = sender as UIApplication;
            if (application == null)
            {
                WriteJson("host-report.json", Fields("result", "FAIL", "runId", config.runId,
                    "error", Fields("type", "InvalidIdlingSender", "message", "Idling sender was not UIApplication.")));
                WriteStatus("failed", "Idling sender was not UIApplication.");
                return;
            }
            Run(application);
        }

        private void Run(UIApplication application)
        {
            Document document = null;
            object writer = null;
            object context = null;
            Stopwatch elapsed = new Stopwatch();
            Dictionary<string, object> model = Fields("path", config.modelPath, "sourceSaved", false);
            Dictionary<string, object> export = Fields("path", null);
            Dictionary<string, object> report = Fields("schemaVersion", 1, "result", "FAIL", "runId", config.runId,
                "startedUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                "testMethod", "Revit IExternalApplication/Idling + installed production CustomExporter engine",
                "uiInteractionVerified", false,
                "host", Fields("processId", Process.GetCurrentProcess().Id, "version", application.Application.VersionNumber,
                    "build", application.Application.VersionBuild),
                "model", model, "export", export, "referenceQuantities", new object[0]);
            try
            {
                WriteStatus("validating-inputs", "Checking source copy and installed exporter identity.");
                model["bytes"] = new FileInfo(config.modelPath).Length;
                model["sha256"] = HashFile(config.modelPath);
                Assembly assembly = VerifyExporter(report);

                // Do not change an existing user's project. Opening a file only
                // occurs when Revit has no active document and no other user doc.
                UIDocument uiDocument = application.ActiveUIDocument;
                if (uiDocument != null)
                {
                    if (!SamePath(uiDocument.Document.PathName, config.modelPath))
                        throw new InvalidOperationException("A different user document is active; host test refused without changing it.");
                }
                else
                {
                    foreach (Document openDocument in application.Application.Documents)
                        if (!openDocument.IsLinked)
                            throw new InvalidOperationException("A user document is already open; host test refused to activate or change it.");
                    WriteStatus("opening-model", "Opening the dedicated small-model copy through the Revit API.");
                    uiDocument = application.OpenAndActivateDocument(config.modelPath);
                }
                document = uiDocument.Document;
                if (document == null || !document.IsValidObject || document.IsFamilyDocument)
                    throw new InvalidOperationException("The configured file is not a valid project document.");
                if (!SamePath(document.PathName, config.modelPath))
                    throw new InvalidOperationException("Opened document path does not match the dedicated test copy.");
                model["title"] = document.Title;
                model["isModifiedBefore"] = document.IsModified;

                WriteStatus("selecting-view", "Choosing and validating a non-template orthographic 3D view.");
                View3D selected = new FilteredElementCollector(document).OfClass(typeof(View3D)).Cast<View3D>()
                    .Where(v => !v.IsTemplate && !v.IsPerspective)
                    .OrderBy(v => String.Equals(v.Name, "{3D}", StringComparison.Ordinal) ? 0 : 1)
                    .ThenBy(v => v.Name, StringComparer.Ordinal).ThenBy(v => v.Id.IntegerValue).FirstOrDefault();
                if (selected == null) throw new InvalidOperationException("No non-template orthographic 3D view exists; the test will not create or modify a view.");
                Type resolverType = RequireType(assembly, "BrightVision.Revit.SelectedViewResolver");
                View3D view = (View3D)Invoke(RequireMethod(resolverType, "Resolve", AllStatic), null, document, selected);
                report["view"] = Fields("id", Id(view.Id), "uniqueId", view.UniqueId, "name", view.Name,
                    "isPerspective", view.IsPerspective, "isTemplate", view.IsTemplate);

                Type optionsType = RequireType(assembly, "BrightVision.Revit.ExportOptions");
                object options = Activator.CreateInstance(optionsType, true);
                string outputZip = Path.Combine(config.outputDirectory, "Commercial_Sample_Project-" + config.runId + ".zip");
                if (File.Exists(outputZip)) throw new IOException("Test output already exists; refusing to replace it: " + outputZip);
                SetField(options, "ModelName", document.Title);
                SetField(options, "OutputPath", outputZip);
                SetField(options, "View", view);
                SetField(options, "Include2DViews", false);
                SetField(options, "Views2D", new List<ElementId>());
                export["path"] = outputZip;
                export["options"] = OptionsRecord(options);

                WriteStatus("reading-native-references", "Reading fixed native instance parameters independently of the exporter's quantity reader.");
                CaptureReferences(document, view, report);
                WriteStatus("exporting", "Executing the installed BV 1.4.0 CustomExporter engine in actual Revit.");
                elapsed.Start();
                Type writerType = RequireType(assembly, "BrightVision.Export.PackageWriter");
                writer = Activator.CreateInstance(writerType, AllInstance, null, new object[] { outputZip }, CultureInfo.InvariantCulture);
                Type contextType = RequireType(assembly, "BrightVision.Revit.ExportContext");
                context = Activator.CreateInstance(contextType, AllInstance, null, new object[] { document, view, writer, options }, CultureInfo.InvariantCulture);
                using (CustomExporter nativeExporter = new CustomExporter(document, (IExportContext)context))
                {
                    nativeExporter.IncludeGeometricObjects = false;
                    nativeExporter.ShouldStopOnError = true;
                    nativeExporter.Export((View)view);
                }
                CheckCancellation(context);
                WriteStatus("writing-attachments", "Writing the default requested attachments, with 2D views disabled.");
                Invoke(RequireMethod(contextType, "WriteAttachments", AllInstance), context);
                CheckCancellation(context);
                Dictionary<string, object> manifest = (Dictionary<string, object>)Invoke(RequireMethod(contextType, "Manifest", AllInstance), context);
                object sourceSize = Invoke(RequireMethod(RequireType(assembly, "BrightVision.Revit.ExportCommand"), "ReadSourceSize", AllStatic), null, document);
                manifest["exportStatistics"] = Invoke(RequireMethod(RequireType(assembly, "BrightVision.Export.ExportStatistics"), "SourceManifest", AllStatic), null, sourceSize, document.IsModified);
                report["manifestDocumentScope"] = manifest["documentScope"];
                AddReferenceScope(report, Convert.ToString(manifest["documentScope"], CultureInfo.InvariantCulture));
                WriteStatus("completing-package", "Completing the new ZIP atomically through the production package writer.");
                Invoke(RequireMethod(writerType, "Complete", AllInstance), writer, manifest);
                elapsed.Stop();
                export["elapsedSeconds"] = elapsed.Elapsed.TotalSeconds;
                foreach (string property in new[] { "ComponentCount", "NodeCount", "GeometryCount", "TriangleCount", "ModelJsonBytes", "AssetBytes", "AssetCount", "TextureCount" })
                    export[Char.ToLowerInvariant(property[0]) + property.Substring(1)] = GetProperty(writer, property);
                export["warnings"] = RequireField(writerType, "Warnings").GetValue(writer);
                ((IDisposable)writer).Dispose();
                writer = null;
                if (!File.Exists(outputZip)) throw new IOException("Production writer completed without producing the final ZIP.");
                export["zipBytes"] = new FileInfo(outputZip).Length;
                export["sha256"] = HashFile(outputZip);
                if (Convert.ToInt32(export["componentCount"], CultureInfo.InvariantCulture) <= 0 ||
                    Convert.ToInt32(export["geometryCount"], CultureInfo.InvariantCulture) <= 0 ||
                    Convert.ToInt64(export["triangleCount"], CultureInfo.InvariantCulture) <= 0)
                    throw new InvalidDataException("Actual export contains no components, geometry, or triangles.");
                report["result"] = "PASS";
            }
            catch (Exception error)
            {
                elapsed.Stop();
                Exception unwrapped = Unwrap(error);
                export["elapsedSeconds"] = elapsed.Elapsed.TotalSeconds;
                report["result"] = "FAIL";
                report["error"] = Fields("type", unwrapped.GetType().FullName, "message", unwrapped.Message,
                    "detail", unwrapped.ToString(), "outerDetail", error.ToString(),
                    "cancelled", unwrapped is OperationCanceledException,
                    "outOfMemory", unwrapped is OutOfMemoryException);
            }
            finally
            {
                if (writer != null)
                {
                    try { ((IDisposable)writer).Dispose(); }
                    catch (Exception disposeError)
                    {
                        report["result"] = "FAIL";
                        report["disposeError"] = Unwrap(disposeError).ToString();
                    }
                }
                try
                {
                    if (document != null && document.IsValidObject) model["isModifiedAfter"] = document.IsModified;
                    model["sha256After"] = HashFile(config.modelPath);
                    model["hashUnchanged"] = Object.Equals(model["sha256"], model["sha256After"]);
                    if (!(bool)model["hashUnchanged"])
                    {
                        report["result"] = "FAIL";
                        report["sourceIntegrityError"] = "The dedicated source RVT file hash changed during the test.";
                    }
                }
                catch (Exception integrityError)
                {
                    report["result"] = "FAIL";
                    report["sourceIntegrityError"] = integrityError.ToString();
                }
                report["finishedUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                WriteJson("host-report.json", report);
                WriteStatus((string)report["result"] == "PASS" ? "completed" : "failed",
                    "API test finished; test model remains open. No source model was saved or closed by this test.");
            }
        }

        private Assembly VerifyExporter(Dictionary<string, object> report)
        {
            string hash = HashFile(config.exporterPath);
            if (!String.Equals(hash, config.expectedExporterSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Installed exporter SHA-256 differs from the configured frozen artifact.");
            AssemblyName name = AssemblyName.GetAssemblyName(config.exporterPath);
            if (name.Name != "Bright.Vision.Revit" || name.Version != new Version(1, 4, 0, 0))
                throw new InvalidDataException("Expected exactly Bright.Vision.Revit assembly version 1.4.0.0.");
            report["plugin"] = Fields("path", config.exporterPath, "sha256", hash, "assemblyVersion", name.Version.ToString());
            Assembly found = null;
            foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!String.Equals(loaded.GetName().Name, name.Name, StringComparison.OrdinalIgnoreCase)) continue;
                if (loaded.GetName().Version != name.Version || !SamePath(loaded.Location, config.exporterPath) ||
                    !String.Equals(HashFile(loaded.Location), hash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("A different exporter assembly is already loaded; refusing mixed-version testing.");
                found = loaded;
            }
            if (found == null) found = Assembly.LoadFrom(config.exporterPath);
            if (found.GetName().Version != name.Version || !SamePath(found.Location, config.exporterPath))
                throw new InvalidOperationException("The CLR resolved a different exporter assembly.");
            return found;
        }

        private void CaptureReferences(Document document, View3D view, Dictionary<string, object> report)
        {
            IList<Element> candidates = new FilteredElementCollector(document, view.Id).WhereElementIsNotElementType().ToElements();
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            foreach (Element element in candidates.OrderBy(ReferencePriority).ThenBy(e => e.Id.IntegerValue).Take(MaximumReferences))
            {
                Category category = element.Category;
                rows.Add(Fields("elementId", Id(element.Id), "uniqueId", element.UniqueId,
                    "category", category == null ? null : category.Name,
                    "categoryCode", category == null ? null : Id(category.Id), "linkInstanceScope", "root",
                    "metrics", Fields(
                        "length", ReadNativeMetric(element, BuiltInParameter.CURVE_ELEM_LENGTH, 1, "m"),
                        "area", ReadNativeMetric(element, BuiltInParameter.HOST_AREA_COMPUTED, 2, "m2"),
                        "volume", ReadNativeMetric(element, BuiltInParameter.HOST_VOLUME_COMPUTED, 3, "m3"))));
            }
            report["referenceQuantities"] = rows;
            report["referenceCategoryTargets"] = new object[] {
                Fields("kind", "wall", "categoryCode", ((int)BuiltInCategory.OST_Walls).ToString(CultureInfo.InvariantCulture), "name", "Walls"),
                Fields("kind", "floor", "categoryCode", ((int)BuiltInCategory.OST_Floors).ToString(CultureInfo.InvariantCulture), "name", "Floors")
            };
            report["nativeReferenceCollection"] = Fields("candidateCount", candidates.Count, "capturedCount", rows.Count,
                "truncated", candidates.Count > MaximumReferences, "maxCount", MaximumReferences,
                "filter", "view-specific-nontypes-root-document");
        }

        private static int ReferencePriority(Element element)
        {
            Category category = element.Category;
            int id = category == null ? 0 : category.Id.IntegerValue;
            if (id == (int)BuiltInCategory.OST_Walls) return 0;
            if (id == (int)BuiltInCategory.OST_Floors) return 1;
            if (id == (int)BuiltInCategory.OST_StructuralColumns) return 2;
            if (id == (int)BuiltInCategory.OST_StructuralFraming) return 3;
            return 100;
        }

        // Deliberately independent of all BrightVision quantity helpers. Raw
        // Revit internal units are retained for a separate external validator.
        private static Dictionary<string, object> ReadNativeMetric(Element element, BuiltInParameter id, int dimension, string unit)
        {
            Dictionary<string, object> metric = Fields("status", "missing", "rawValue", null, "value", null,
                "unit", unit, "parameter", id.ToString());
            try
            {
                Parameter parameter = element.get_Parameter(id);
                if (parameter == null || !parameter.HasValue) return metric;
                if (parameter.StorageType != StorageType.Double) { metric["status"] = "invalid"; return metric; }
                double raw = parameter.AsDouble();
                if (Double.IsNaN(raw) || Double.IsInfinity(raw) || raw < 0)
                {
                    metric["status"] = "invalid";
                    metric["rawText"] = raw.ToString("R", CultureInfo.InvariantCulture);
                    return metric;
                }
                double value = raw * Math.Pow(0.3048, dimension);
                if (Double.IsNaN(value) || Double.IsInfinity(value)) { metric["status"] = "invalid"; return metric; }
                metric["status"] = "available";
                metric["rawValue"] = raw;
                metric["value"] = value;
            }
            catch (Exception error)
            {
                if (error is OperationCanceledException || error is OutOfMemoryException) throw;
                metric["status"] = "unavailable";
                metric["error"] = error.GetType().FullName + ": " + error.Message;
            }
            return metric;
        }

        private static void AddReferenceScope(Dictionary<string, object> report, string scope)
        {
            foreach (Dictionary<string, object> row in (List<Dictionary<string, object>>)report["referenceQuantities"])
                row["documentScope"] = scope;
        }

        private static Dictionary<string, object> OptionsRecord(object options)
        {
            Dictionary<string, object> result = new Dictionary<string, object>();
            foreach (string name in new[] { "IncludeTextures", "IncludeSystemTree", "IncludeSpaceTree", "IncludeDisciplineTree", "IncludeCadLinks", "IncludeGrids", "Include2DViews" })
                result[Char.ToLowerInvariant(name[0]) + name.Substring(1)] = RequireField(options.GetType(), name).GetValue(options);
            result["selected2DViewCount"] = 0;
            result["defaultsSource"] = "installed production ExportOptions field initializers";
            return result;
        }

        private static void CheckCancellation(object context)
        {
            if ((bool)GetProperty(context, "Cancelled") || (bool)Invoke(RequireMethod(context.GetType(), "IsCanceled", AllInstance), context))
                throw new OperationCanceledException("Production export reported cancellation.");
        }

        private static Type RequireType(Assembly assembly, string name)
        { return assembly.GetType(name, true, false); }
        private static FieldInfo RequireField(Type type, string name)
        { return type.GetField(name, AllInstance) ?? throwMissingField(type, name); }
        private static FieldInfo throwMissingField(Type type, string name)
        { throw new MissingFieldException(type.FullName, name); }
        private static MethodInfo RequireMethod(Type type, string name, BindingFlags flags)
        {
            MethodInfo method = type.GetMethod(name, flags);
            if (method == null) throw new MissingMethodException(type.FullName, name);
            return method;
        }
        private static object Invoke(MethodInfo method, object target, params object[] arguments)
        { return method.Invoke(target, arguments); }
        private static void SetField(object target, string name, object value)
        { RequireField(target.GetType(), name).SetValue(target, value); }
        private static object GetProperty(object target, string name)
        {
            PropertyInfo property = target.GetType().GetProperty(name, AllInstance);
            if (property == null) throw new MissingMemberException(target.GetType().FullName, name);
            return property.GetValue(target, null);
        }
        private static Exception Unwrap(Exception error)
        {
            while (error is TargetInvocationException && error.InnerException != null) error = error.InnerException;
            return error;
        }
        private static string Id(ElementId id)
        { return id.IntegerValue.ToString(CultureInfo.InvariantCulture); }
        private static bool SamePath(string left, string right)
        {
            if (String.IsNullOrWhiteSpace(left) || String.IsNullOrWhiteSpace(right)) return false;
            return String.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }
        private static string HashFile(string path)
        {
            using (SHA256 hash = SHA256.Create())
            using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
        }
        private static Dictionary<string, object> Fields(params object[] pairs)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int index = 0; index < pairs.Length; index += 2) fields.Add((string)pairs[index], pairs[index + 1]);
            return fields;
        }
        private static string FindWorkspace()
        {
            DirectoryInfo directory = new FileInfo(Assembly.GetExecutingAssembly().Location).Directory;
            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "tools", "bright-revit-exporter", "RevitApp.cs")) &&
                    Directory.Exists(Path.Combine(directory.FullName, "test", "revit-host-acceptance"))) return directory.FullName;
                directory = directory.Parent;
            }
            return null;
        }
        private static string RequireChildPath(string path, string parent)
        {
            string full = Path.GetFullPath(path);
            string prefix = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Acceptance path is outside the dedicated workspace directory.");
            // Refuse junctions/symlinks that could redirect this write/read out
            // of the intended acceptance tree, including an existing file.
            string cursor = full;
            while (cursor != null && cursor.Length >= prefix.Length - 1)
            {
                if ((File.Exists(cursor) || Directory.Exists(cursor)) && (File.GetAttributes(cursor) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Acceptance paths cannot contain reparse points.");
                cursor = Path.GetDirectoryName(cursor);
            }
            return full;
        }
        private void WriteStatus(string phase, string message)
        {
            WriteJson("host-status.json", Fields("schemaVersion", 1, "runId", config.runId, "phase", phase,
                "message", message, "processId", Process.GetCurrentProcess().Id,
                "utc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)));
        }
        private void WriteJson(string name, object value)
        {
            string path = Path.Combine(config.outputDirectory, name);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, json.Serialize(value), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }

        public sealed class Config
        {
            public string runId { get; set; }
            public string modelPath { get; set; }
            public string outputDirectory { get; set; }
            public string exporterPath { get; set; }
            public string expectedExporterSha256 { get; set; }
            internal void Validate(string boundary)
            {
                if (String.IsNullOrWhiteSpace(runId) || runId.Length > 96 || runId.Any(c => !(Char.IsLetterOrDigit(c) || c == '-' || c == '_')))
                    throw new InvalidDataException("Invalid acceptance runId.");
                modelPath = RequireChildPath(modelPath, boundary);
                outputDirectory = RequireChildPath(outputDirectory, boundary);
                exporterPath = Path.GetFullPath(exporterPath);
                if (!File.Exists(modelPath) || !String.Equals(Path.GetExtension(modelPath), ".rvt", StringComparison.OrdinalIgnoreCase))
                    throw new FileNotFoundException("Dedicated RVT source copy is missing.", modelPath);
                if (!File.Exists(exporterPath) || !String.Equals(Path.GetFileName(exporterPath), "Bright.Vision.Revit.dll", StringComparison.OrdinalIgnoreCase))
                    throw new FileNotFoundException("Installed independent exporter is missing.", exporterPath);
                if (expectedExporterSha256 == null || expectedExporterSha256.Length != 64 || expectedExporterSha256.Any(c => !Uri.IsHexDigit(c)))
                    throw new InvalidDataException("Expected exporter SHA-256 must be a 64-digit hexadecimal value.");
            }
        }
    }
}
