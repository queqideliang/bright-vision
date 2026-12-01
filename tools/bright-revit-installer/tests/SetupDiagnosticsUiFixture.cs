using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// Compiled with our installer source as a library. It never constructs
// SetupEngine, invokes Program.Main, shows a window, or launches a process.
public static class SetupDiagnosticsUiFixture
{
    private static readonly BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<string> checks = new List<string>();

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("ASSERT: " + message);
        checks.Add(message);
    }

    private static void Rejects(Action action, string message)
    {
        bool rejected = false;
        try { action(); } catch (ArgumentException) { rejected = true; }
        Assert(rejected, message);
    }

    private static T Field<T>(SetupForm form, string name)
    {
        return (T)typeof(SetupForm).GetField(name, PrivateInstance).GetValue(form);
    }

    private static void Invoke(SetupForm form, string name, params object[] arguments)
    {
        typeof(SetupForm).GetMethod(name, PrivateInstance).Invoke(form, arguments);
    }

    private static void SetBusy(SetupForm form, bool value)
    {
        typeof(SetupForm).GetField("busy", PrivateInstance).SetValue(form, value);
        Invoke(form, "UpdateButtons");
    }

    private static Dictionary<string, object> Row(string year, bool detected, bool managed, bool payload, string runtime)
    {
        return new Dictionary<string, object> {
            { "RevitVersion", year }, { "Detected", detected }, { "Managed", managed },
            { "HasPayload", payload }, { "Runtime", runtime }, { "LegacyUserCount", 0 },
            { "LegacyMachineCount", 0 }, { "BridgeMigrationRequired", false }
        };
    }

    private static void Detect(SetupForm form, bool preserve, params Dictionary<string, object>[] rows)
    {
        Invoke(form, "LoadDetection", new Dictionary<string, object> { { "results", rows } }, preserve);
        // No window has been shown and no ItemCheck BeginInvoke is pending.
        Invoke(form, "UpdateButtons");
    }

    private static void Render(SetupForm form, string path)
    {
        form.CreateControl();
        using (Bitmap bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
        {
            using (Graphics graphics = Graphics.FromImage(bitmap)) graphics.Clear(form.BackColor);
            foreach (Control control in form.Controls) control.DrawToBitmap(bitmap, control.Bounds);
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
        Assert(File.Exists(path) && new FileInfo(path).Length > 1024, "Own UI offscreen PNG created: " + Path.GetFileName(path));
        using (Bitmap bitmap = new Bitmap(path))
            Assert(bitmap.Width == form.ClientSize.Width && bitmap.Height == form.ClientSize.Height, "Preview preserves own client bounds: " + Path.GetFileName(path));
    }

    private static void Options(string root)
    {
        SetupOptions defaults = SetupOptions.Parse(new string[0]);
        Assert(defaults.Action == null && defaults.Versions == null, "Opening setup has no default CLI action or selected years");
        string report = Path.Combine(root, "reports with spaces");
        SetupOptions diagnostic = SetupOptions.Parse(new[] {
            "--action", "Diagnose", "--report-directory", report,
            "--versions", "2015,2020,2026", "--replace-legacy", "false"
        });
        Assert(diagnostic.Action == "Diagnose", "CLI accepts the Diagnose action");
        Assert(diagnostic.ReportDirectory == Path.GetFullPath(report), "CLI preserves a report directory containing spaces");
        Assert(String.Join(",", diagnostic.Versions) == "2015,2020,2026", "CLI preserves explicitly requested years");
        Assert(!diagnostic.ReplaceLegacy && !Directory.Exists(report), "Parsing diagnostic options performs no report write");
        Assert(SetupOptions.Parse(new[] { "--action", "Diagnose" }).Versions == null, "Diagnosis may omit year selection");
        foreach (string action in new[] { "Detect", "Validate", "Plan", "Install", "Uninstall" })
            Assert(SetupOptions.Parse(new[] { "--action", action }).Action == action, "Existing explicit CLI action remains accepted: " + action);
        Rejects(delegate { SetupOptions.Parse(new[] { "--action", "AutoInstall" }); }, "CLI rejects an AutoInstall action");
        Rejects(delegate { SetupOptions.Parse(new[] { "--action", "unexpected" }); }, "CLI rejects unknown actions");
        Rejects(delegate { SetupOptions.Parse(new[] { "--auto-install", "true" }); }, "CLI rejects an unrequested automatic-install option");
        Rejects(delegate { SetupOptions.Parse(new[] { "--versions", "2014" }); }, "CLI rejects a year below supported bounds");
        Rejects(delegate { SetupOptions.Parse(new[] { "--versions", "2027" }); }, "CLI rejects a year above supported bounds");
        Rejects(delegate { SetupOptions.Parse(new[] { "--versions", "2026," }); }, "CLI rejects empty year entries");
        Rejects(delegate { SetupOptions.Parse(new[] { "--report-directory" }); }, "CLI rejects a missing report-directory value");
    }

    private static void Logs(string root)
    {
        string logRoot = Path.Combine(root, "explicit-log-root");
        SetupLog log = new SetupLog(logRoot);
        Assert(log.FilePath != null && Path.GetDirectoryName(log.FilePath) == logRoot, "SetupLog uses only its explicit fixture root");
        log.Write("Install", "begin", "started", null);
        log.Write("Install", "complete", "succeeded", null);
        Exception failure = new InvalidOperationException("fixture outer failure", new IOException("fixture inner failure"));
        log.Write("Diagnose", "complete", "failed", failure);
        string[] lines = File.ReadAllLines(log.FilePath, Encoding.UTF8);
        Assert(lines.Length == 3, "SetupLog preserves begin, success and failure events");
        JavaScriptSerializer serializer = new JavaScriptSerializer();
        Dictionary<string, object> success = serializer.Deserialize<Dictionary<string, object>>(lines[1]);
        Dictionary<string, object> failed = serializer.Deserialize<Dictionary<string, object>>(lines[2]);
        DateTime timestamp;
        Assert((string)success["action"] == "Install" && (string)success["stage"] == "complete" && (string)success["status"] == "succeeded", "Successful outcome retains action, stage and status");
        Assert(success["errorType"] == null && success["errorMessage"] == null, "Successful log event has no fabricated error");
        Assert((string)failed["action"] == "Diagnose" && (string)failed["status"] == "failed" && (string)failed["errorType"] == typeof(InvalidOperationException).FullName, "Failure outcome retains exception type and action");
        Assert(((string)failed["errorMessage"]).Contains("fixture outer failure") && ((string)failed["errorMessage"]).Contains("fixture inner failure"), "Failure log retains outer and inner exception detail");
        Assert(DateTime.TryParse((string)failed["utc"], out timestamp), "Log includes a readable UTC timestamp");
        Assert(File.ReadAllBytes(log.FilePath)[0] == (byte)'{', "Log is newline JSON without a UTF-8 BOM");

        using (FileStream locked = new FileStream(log.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            log.Write("Diagnose", "complete", "failed", new IOException("must be ignored while locked"));
            Assert(File.ReadAllLines(log.FilePath).Length == 3, "Unwritable log append is ignored without replacing prior events");
        }
        log.Write("Diagnose", "complete", "succeeded", null);
        Assert(File.ReadAllLines(log.FilePath).Length == 4, "Logging recovers after transient write failure");

        string blockedRoot = Path.Combine(root, "file-is-not-a-directory");
        File.WriteAllText(blockedRoot, "fixture blocker", new UTF8Encoding(false));
        SetupLog blocked = new SetupLog(blockedRoot);
        blocked.Write("Install", "complete", "failed", failure);
        Assert(blocked.FilePath == null && File.ReadAllText(blockedRoot) == "fixture blocker", "Unwritable log root does not throw or alter its blocker");
        SetupLog missingRoot = new SetupLog((string)null);
        missingRoot.Write("Diagnose", "complete", "failed", failure);
        Assert(missingRoot.FilePath == null, "Invalid log root is best effort and nonthrowing");
    }

    private static void Ui(string root)
    {
        using (SetupForm form = new SetupForm(null))
        {
            Assert(Field<SetupEngine>(form, "engine") == null, "Pure UI fixture has no SetupEngine instance");
            Assert(!form.Visible, "Pure UI fixture remains offscreen");
            Button install = Field<Button>(form, "install");
            Button uninstall = Field<Button>(form, "uninstall");
            Button diagnose = Field<Button>(form, "diagnose");
            Button refresh = Field<Button>(form, "refresh");
            CheckedListBox versions = Field<CheckedListBox>(form, "versions");
            CheckBox replace = Field<CheckBox>(form, "replaceLegacy");
            TextBox status = Field<TextBox>(form, "status");
            Assert(diagnose.Text == "保存诊断" && diagnose.Enabled, "Diagnosis is available on initial setup screen");
            Assert(!install.Enabled && !uninstall.Enabled && versions.CheckedItems.Count == 0, "Initial setup does not enable installation without an explicit selection");

            Detect(form, false);
            Assert(diagnose.Enabled && refresh.Enabled && !install.Enabled && !uninstall.Enabled, "Diagnosis stays available with no detected Revit");
            Assert(status.Text.Contains("未检测到 Revit 2015–2026") && status.ReadOnly, "No-Revit status is readable and accurate");
            Render(form, Path.Combine(root, "setup-no-revit.png"));

            Detect(form, false, Row("2020", true, false, true, "netframework"), Row("2026", true, true, true, "net8"));
            Assert(install.Enabled && uninstall.Enabled && diagnose.Enabled && versions.CheckedItems.Count == 2, "Detection offers supported and managed years without starting installation");
            Assert(status.Text.Contains("尚未执行安装") && status.Text.Contains("保存诊断") && status.Text.Contains("无需关闭 Revit"), "Detection status requires an installation click and explains diagnosis availability");
            Assert(!status.Text.Contains("请先退出 Revit") && !status.Text.Contains("请先保存模型并关闭"), "The initial detection screen does not report a running process");
            Assert(versions.Items[0].ToString().Contains(".NET Framework") && versions.Items[1].ToString().Contains(".NET 8"), "Year rows expose the runtime family");
            for (int i = 0; i < versions.Items.Count; i++) versions.SetItemChecked(i, false);
            Invoke(form, "UpdateButtons");
            Assert(diagnose.Enabled && !install.Enabled && !uninstall.Enabled && versions.CheckedItems.Count == 0, "Diagnosis stays enabled when all years are unchecked");

            SetBusy(form, true);
            Assert(!diagnose.Enabled && !install.Enabled && !uninstall.Enabled && !refresh.Enabled && !versions.Enabled && !replace.Enabled, "Busy state interlocks diagnosis, mutation actions and input controls");
            FormClosingEventArgs closing = new FormClosingEventArgs(CloseReason.UserClosing, false);
            typeof(Form).GetMethod("OnFormClosing", PrivateInstance).Invoke(form, new object[] { closing });
            Assert(closing.Cancel, "Busy operation prevents accidental form close");
            SetBusy(form, false);
            Assert(diagnose.Enabled && refresh.Enabled && versions.Enabled && replace.Enabled, "Idle state restores diagnosis and selection controls");
            closing = new FormClosingEventArgs(CloseReason.UserClosing, false);
            typeof(Form).GetMethod("OnFormClosing", PrivateInstance).Invoke(form, new object[] { closing });
            Assert(!closing.Cancel, "Idle form can close");

            Detect(form, false, Row("2026", false, true, true, "net8"));
            Assert(diagnose.Enabled && uninstall.Enabled && !install.Enabled, "Existing registration without a Revit executable allows diagnosis and removal only");
            Detect(form, false, Row("2026", true, false, false, "net8"));
            versions.SetItemChecked(0, true);
            Invoke(form, "UpdateButtons");
            Assert(diagnose.Enabled && !install.Enabled, "Missing payload cannot enable installation or block diagnosis");

            Detect(form, false, Row("2018", true, false, true, "netframework"), Row("2020", true, false, true, "netframework"), Row("2026", true, true, true, "net8"));
            Render(form, Path.Combine(root, "setup-diagnostics-ui.png"));
            status.Text = "诊断已保存：fixture summary";
            Detect(form, true, Row("2026", true, true, true, "net8"));
            Assert(status.Text == "诊断已保存：fixture summary", "Detection can preserve an operation result message");
            Assert(Field<SetupEngine>(form, "engine") == null && !form.Visible, "UI checks completed without an engine or a visible window");
        }
    }

    private static string RunOnSta(string root)
    {
        checks.Clear();
        Directory.CreateDirectory(root);
        using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("BrightVision.Module.zip"))
        using (ZipArchive zip = new ZipArchive(resource, ZipArchiveMode.Read))
            Assert(zip.Entries.Count == 1 && zip.Entries[0].FullName == "fixture-only.txt", "Embedded resource is an inert fixture ZIP without installer scripts");
        Options(root);
        Logs(root);
        Ui(root);
        return new JavaScriptSerializer().Serialize(new {
            success = true, assertions = checks.Count, checks = checks.ToArray(), outputDirectory = root,
            previews = new[] { Path.Combine(root, "setup-no-revit.png"), Path.Combine(root, "setup-diagnostics-ui.png") },
            scope = "Library fixture: SetupOptions, explicit-root SetupLog and offscreen SetupForm only",
            exclusions = new[] { "No SetupEngine constructor or Run", "No Program.Main", "No PowerShell child process", "No installation or Revit/vendor execution", "No default AppData log", "No desktop window or capture" }
        });
    }

    public static string Run(string root)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return RunOnSta(root);
        string result = null;
        Exception failure = null;
        Thread thread = new Thread(new ThreadStart(delegate { try { result = RunOnSta(root); } catch (Exception error) { failure = error; } }));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw new InvalidOperationException("STA UI fixture failed.", failure);
        return result;
    }
}
