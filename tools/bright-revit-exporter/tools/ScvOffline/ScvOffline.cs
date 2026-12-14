// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using BrightVision.Export;

[assembly: System.Reflection.AssemblyTitle("BRIGHT VISION Offline SCV")]
[assembly: System.Reflection.AssemblyProduct("BRIGHT VISION")]
internal static class ScvOffline
{
    private const string Caption = "BRIGHT VISION · 离线 SCV 转换";
    private static volatile bool cancel;
    private static ScvConversionResult Run(string source, string output, bool fast, Action<string> progress)
    {
        return ScvConversionRunner.Convert(source, output, ScvConversionRunner.MaximumPackageBytes,
            ScvConversionRunner.AutomaticMemoryCeiling, delegate { return cancel; }, progress, fast);
    }
    private static string Size(long bytes) { return (bytes / 1048576.0).ToString("N2", CultureInfo.CurrentCulture) + " MiB"; }

    [STAThread] public static int Main(string[] args)
    {
        try {
            if (args.Length == 0) return Interactive();
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Length == 1 && args[0] == "--check") {
                ScvConversionRunner.ValidateAvailability();
                Console.WriteLine("OK  BRIGHT VISION · SCV 组件完整，未打开模型。");
                return 0;
            }
            if (args.Length < 2 || args.Length > 3 || (args.Length == 3 && args[2] != "--compact" && args[2] != "--fast")) {
                Console.WriteLine("Bright.Vision.Scv.exe <model.zip> <new.scv> [--fast|--compact]\nBright.Vision.Scv.exe --check");
                return args.Length == 1 && args[0] == "--help" ? 0 : 2;
            }
            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs eventArgs) {
                eventArgs.Cancel = true; cancel = true;
            };
            ScvConversionResult result = Run(args[0], args[1], args.Length < 3 || args[2] == "--fast", Console.WriteLine);
            Console.WriteLine("OK  {0}  {1}", Size(result.Bytes), result.OutputPath);
            foreach (string warning in result.Warnings) Console.WriteLine(warning);
            return 0;
        } catch (Exception error) {
            if (args.Length > 0) Console.Error.WriteLine(error.Message);
            else MessageBox.Show(error.Message, Caption, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return error is OperationCanceledException ? 3 : 1;
        }
    }

    private static int Interactive()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string source, output;
        using (var open = new OpenFileDialog { Title = "选择已导出的 BV 模型 ZIP", Filter = "BV ZIP|*.zip", RestoreDirectory = true, CheckFileExists = true }) {
            if (open.ShowDialog() != DialogResult.OK) return 3;
            source = open.FileName;
        }
        using (var save = new SaveFileDialog { Title = "另存 SCV · 请选择新文件名", DefaultExt = "scv", Filter = "SCV|*.scv",
            InitialDirectory = Path.GetDirectoryName(source), FileName = Path.GetFileNameWithoutExtension(source) + ".scv",
            RestoreDirectory = true, OverwritePrompt = false, AddExtension = true }) {
            for (;;) {
                if (save.ShowDialog() != DialogResult.OK) return 3;
                output = save.FileName;
                if (!File.Exists(output) && !Directory.Exists(output)) break;
                MessageBox.Show("目标已存在，请换一个文件名。已有文件将保留。", Caption);
            }
        }
        using (var form = new Form { Text = Caption, StartPosition = FormStartPosition.CenterScreen, MaximizeBox = false,
            FormBorderStyle = FormBorderStyle.FixedDialog, AutoScaleMode = AutoScaleMode.Dpi, ClientSize = new Size(568, 312),
            Font = new Font("Microsoft YaHei UI", 10F), BackColor = Color.White, Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) })
        using (var worker = new BackgroundWorker { WorkerReportsProgress = true }) {
            var intro = new Label { Text = "从已导出的 BV ZIP 提取 3D 与属性。不会修改原文件。", AutoSize = true, Left = 24, Top = 20 };
            var paths = new TextBox { ReadOnly = true, Multiline = true, Left = 24, Top = 52, Width = 520, Height = 82,
                Text = "输入  " + source + "\r\n输出  " + output, ScrollBars = ScrollBars.Vertical };
            var speed = new CheckBox { Left = 24, Top = 145, Width = 520, Height = 26, Text = "快速无损压缩（文件较大，取消勾选可提高压缩率）", Checked = true };
            var status = new Label { Left = 24, Top = 182, Width = 520, Height = 57, AutoEllipsis = true, Text = "仅在本机转换。SCV 不含 DWG 附件，云端导入效果需另行验证。" };
            var start = new Button { Left = 406, Top = 246, Width = 138, Height = 42, Text = "开始转换", BackColor = Color.FromArgb(12, 88, 75), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            var stop = new Button { Left = 278, Top = 246, Width = 112, Height = 42, Text = "取消" };
            form.Controls.AddRange(new Control[] { intro, paths, speed, status, start, stop });
            form.AcceptButton = start;
            int exitCode = 3;
            worker.DoWork += delegate(object sender, DoWorkEventArgs e) {
                e.Result = Run(source, output, (bool)e.Argument, delegate(string msg) { worker.ReportProgress(0, msg); });
            };
            worker.ProgressChanged += delegate(object sender, ProgressChangedEventArgs e) {
                if (!cancel) status.Text = (string)e.UserState;
            };
            worker.RunWorkerCompleted += delegate(object sender, RunWorkerCompletedEventArgs e) {
                if (e.Error != null) {
                    exitCode = e.Error is OperationCanceledException ? 3 : 1;
                    MessageBox.Show(form, e.Error.Message, Caption, MessageBoxButtons.OK, exitCode == 3 ? MessageBoxIcon.Information : MessageBoxIcon.Error);
                } else {
                    exitCode = 0;
                    var result = (ScvConversionResult)e.Result;
                    var details = new StringBuilder("SCV 已完成校验并保存（" + Size(result.Bytes) + "）。\n" + result.OutputPath);
                    for (int i = 0; i < Math.Min(3, result.Warnings.Length); i++) {
                        string hint = result.Warnings[i];
                        details.Append("\n\n").Append(hint.Length > 180 ? hint.Substring(0,180) + "…" : hint);
                    }
                    if (result.Warnings.Length > 3) details.Append("\n更多提示见 SCV 内的清单。");
                    MessageBox.Show(form, details.ToString(), Caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                form.Close();
            };
            start.Click += delegate {
                start.Enabled = speed.Enabled = false;
                status.Text = "正在校验本地转换组件…";
                worker.RunWorkerAsync(speed.Checked);
            };
            stop.Click += delegate { form.Close(); };
            form.FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (worker.IsBusy) { e.Cancel = true; cancel = true; stop.Enabled = false; status.Text = "正在取消并清理临时文件…"; }
            };
            Application.Run(form);
            return exitCode;
        }
    }
}
