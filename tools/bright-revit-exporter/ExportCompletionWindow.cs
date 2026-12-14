using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using BrightVision.Export;
using Forms = System.Windows.Forms;

namespace BrightVision.Revit
{
    internal sealed class ExportCompletionData
    {
        internal string OutputPath;
        internal TimeSpan Duration;
        internal SourceModelSize Source;
        internal bool SourceModified;
        internal long? ZipBytes;
        internal string Counts;
        internal string Details;
        internal bool ScvRequested;
        internal bool ScvOnly;
        internal string StageTiming;
        internal long? DeliveredBytes { get { return ScvOnly ? (ScvSucceeded ? ScvBytes : null) : ZipBytes; } }
        internal string ScvOutputPath;
        internal long? ScvBytes;
        internal string ScvError;
        internal bool ScvCancelled;
        internal bool ScvSucceeded { get { return ScvRequested && !ScvCancelled && String.IsNullOrEmpty(ScvError) && !String.IsNullOrWhiteSpace(ScvOutputPath) && ScvBytes.HasValue && ScvBytes.Value > 0; } }
        internal string Headline { get { return ScvOnly ? (ScvSucceeded ? "SCV 已导出" : "SCV 未完成") : !ScvRequested ? "模型 ZIP 已导出" : ScvSucceeded ? "BV ZIP 与 SCV 已导出" : "BV ZIP 已保存，SCV 未完成"; } }
        internal string ScvStatusText
        {
            get
            {
                if (!ScvRequested) return "";
                if (ScvOnly) return ScvSucceeded ? "SCV 已保存，包含三维与属性。未交付 BV ZIP。" : "SCV 未完成。" + ScvError;
                if (ScvSucceeded) return "SCV 已保存（" + CompactBytes(ScvBytes) + "），包含三维与属性；二维 DWG 附件保留在 BV ZIP 中。";
                return (ScvCancelled ? "SCV 转换已取消。" : "SCV 转换未成功。") + "BV ZIP 已保存，可点击“打开模型”使用；已有 SCV 文件保持不变。"
                    + (String.IsNullOrWhiteSpace(ScvError) ? "" : "\n原因：" + ScvError);
            }
        }
        internal string DurationText { get { return ((long)Duration.TotalHours).ToString("00", CultureInfo.InvariantCulture) + ":" + Duration.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" + Duration.Seconds.ToString("00", CultureInfo.InvariantCulture); } }
        internal double? SizeRatio { get { return Source != null && Source.Bytes.HasValue && Source.Bytes.Value > 0 && DeliveredBytes.HasValue && DeliveredBytes.Value >= 0 ? (double?)((double)DeliveredBytes.Value / Source.Bytes.Value) : null; } }
        internal string RatioText { get { return SizeRatio.HasValue ? (SizeRatio.Value * 100).ToString("0", CultureInfo.InvariantCulture) + "%" : "—"; } }
        internal string ComparisonText
        {
            get
            {
                SizeComparison comparison = ExportStatistics.Compare(Source == null ? null : Source.Bytes, DeliveredBytes);
                if (!comparison.ChangePercent.HasValue) return "源大小不可用，无法比较";
                return (comparison.Direction == "reduced" ? "体积缩减 " : comparison.Direction == "increased" ? "体积增加 " : "体积相同 ") + comparison.ChangePercent.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%";
            }
        }
        internal static string CompactBytes(long? bytes) { return ExportStatistics.FormatBytes(bytes).Split('（')[0]; }
    }
    internal sealed class ExportCompletionWindow : Window
    {
        private readonly TextBlock actionStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        internal ExportCompletionWindow(ExportCompletionData data, Action openFolder, Action openModel)
        {
            onlyScv = data.ScvOnly;
            Title = data.ScvRequested && !data.ScvSucceeded ? "BV · 导出部分完成" : "BV · 模型导出完成"; Icon = Branding.Icon(32);
            Width = 840; Height = 740; MinWidth = 700; MinHeight = 520; MaxHeight = Math.Max(520, SystemParameters.WorkArea.Height - 24);
            FontFamily = new FontFamily("Microsoft YaHei UI"); FontSize = 12; Foreground = Brush(27, 43, 64); Background = Brushes.White; ShowInTaskbar = true; WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Grid layout = new Grid { Background = Brushes.White }; layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(62) }); layout.RowDefinitions.Add(new RowDefinition()); layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); Content = layout;
            Border header = new Border { Background = Brush(17, 35, 55), Padding = new Thickness(24, 14, 24, 14), Child = new TextBlock { Text = "BV  ·  BRIGHT VISION", Foreground = Brushes.White, FontSize = 19, FontWeight = FontWeights.SemiBold } }; layout.Children.Add(header);
            ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }; Grid.SetRow(scroll, 1); layout.Children.Add(scroll);
            StackPanel body = new StackPanel { Margin = new Thickness(28, 20, 28, 18) }; scroll.Content = body;
            body.Children.Add(new TextBlock { Text = data.Headline, FontSize = 25, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (data.ScvRequested) body.Children.Add(new TextBlock { Text = data.ScvStatusText, TextWrapping = TextWrapping.Wrap,
                Foreground = data.ScvSucceeded ? Brush(37, 112, 76) : Brush(166, 74, 28), Margin = new Thickness(0, 8, 0, 4) });
            body.Children.Add(new TextBlock { Text = data.Counts, Margin = new Thickness(0, 8, 0, 12), Foreground = Brush(91, 108, 127), TextWrapping = TextWrapping.Wrap });
            Grid summary = new Grid { Margin = new Thickness(0, 4, 0, 14) }; summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) }); summary.ColumnDefinitions.Add(new ColumnDefinition()); body.Children.Add(summary);
            Grid circle = new Grid { Width = 220, Height = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 8, 0, 0) }; circle.Children.Add(new SizeRing(data.SizeRatio));
            StackPanel center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            center.Children.Add(new TextBlock { Text = data.RatioText, FontSize = 36, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center }); center.Children.Add(new TextBlock { Text = data.ScvOnly ? "SCV 占源 RVT 大小" : "ZIP 占源 RVT 大小", FontSize = 12, Foreground = Brush(91, 108, 127), Margin = new Thickness(0, 4, 0, 0) }); circle.Children.Add(center); summary.Children.Add(circle);
            StackPanel metrics = new StackPanel(); Grid.SetColumn(metrics, 1); summary.Children.Add(metrics);
            Metric(metrics, "导出耗时", data.DurationText, data.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " 秒");
            Metric(metrics, "源 RVT 大小", ExportCompletionData.CompactBytes(data.Source == null ? null : data.Source.Bytes), data.Source == null || data.Source.Status != "available" ? "源工程未保存或磁盘大小不可读取" : data.SourceModified ? "磁盘最后保存版本 · 有未保存修改" : "主 RVT 磁盘最后保存版本");
            Metric(metrics, data.ScvOnly ? "SCV 大小" : "模型 ZIP 大小", ExportCompletionData.CompactBytes(data.DeliveredBytes), data.ComparisonText);
            if (!String.IsNullOrEmpty(data.StageTiming)) body.Children.Add(new TextBlock { Text = data.StageTiming, Foreground = Brush(39, 86, 125), Margin = new Thickness(0, 0, 0, 8) });
            if (!data.ScvOnly)
            {
            body.Children.Add(new TextBlock { Text = "BV ZIP 保存位置", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 4) });
            body.Children.Add(new TextBox { Text = data.OutputPath, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), Margin = new Thickness(0, 0, 0, 10) });
            }
            if (data.ScvSucceeded)
            {
                body.Children.Add(new TextBlock { Text = "SCV 保存位置", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 4) });
                body.Children.Add(new TextBox { Text = data.ScvOutputPath, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), Margin = new Thickness(0, 0, 0, 10) });
            }
            Expander details = new Expander { Header = "导出内容与提示", IsExpanded = false, Margin = new Thickness(0, 0, 0, 10), Content = new TextBlock { Text = data.Details, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Foreground = Brush(75, 91, 111) } }; body.Children.Add(details);
            body.Children.Add(new TextBlock { Text = "体积比较针对所选三维视图及附件与主 RVT，不代表完整 RVT 的无损压缩。", TextWrapping = TextWrapping.Wrap, Foreground = Brush(104, 117, 132) }); body.Children.Add(actionStatus); actionStatus.Margin = new Thickness(0, 10, 0, 0);
            Border footer = new Border { Background = Brush(245, 248, 252), Padding = new Thickness(24, 14, 24, 14) }; Grid.SetRow(footer, 2); layout.Children.Add(footer);
            DockPanel buttons = new DockPanel(); footer.Child = buttons;
            Button done = MakeButton("完成", false); done.IsCancel = true; done.Click += delegate { Close(); }; DockPanel.SetDock(done, Dock.Left); buttons.Children.Add(done);
            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button folder = MakeButton("打开文件夹", false); folder.Click += delegate { RunAction(openFolder, data.ScvSucceeded ? "已在文件夹中选中 SCV。" : "已在文件夹中选中模型 ZIP。"); }; actions.Children.Add(folder);
            if (!data.ScvOnly) { Button model = MakeButton("打开模型", true); model.Click += delegate { RunAction(openModel, "已发送到 BRIGHT VISION 查看器。"); }; actions.Children.Add(model); }
            buttons.Children.Add(actions);
        }
        private readonly bool onlyScv;
        private void RunAction(Action action, string success)
        {
            try { action(); actionStatus.Foreground = Brush(37, 112, 76); actionStatus.Text = success; }
            catch (OperationCanceledException) { actionStatus.Foreground = Brush(91, 108, 127); actionStatus.Text = "未选择查看器。模型 ZIP 已保存，可稍后打开。"; }
            catch (Exception error) { actionStatus.Foreground = Brush(166, 74, 28); actionStatus.Text = (onlyScv ? "SCV 已保存，但未能完成打开操作：" : "模型 ZIP 已保存，但未能完成打开操作：") + error.Message; }
        }
        private static Button MakeButton(string label, bool primary) { return new Button { Content = label, MinWidth = 112, Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 10, 0), Background = primary ? Brush(36, 104, 184) : Brushes.White, Foreground = primary ? Brushes.White : Brush(36, 104, 184), BorderBrush = Brush(36, 104, 184) }; }
        private static void Metric(Panel parent, string label, string value, string description)
        {
            parent.Children.Add(new TextBlock { Text = label, Foreground = Brush(36, 104, 184), FontWeight = FontWeights.SemiBold }); parent.Children.Add(new TextBlock { Text = value, FontSize = 28, FontWeight = FontWeights.Bold }); parent.Children.Add(new TextBlock { Text = description, FontSize = 11, Foreground = Brush(91, 108, 127), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 10) });
        }
        private static SolidColorBrush Brush(byte r, byte g, byte b) { return new SolidColorBrush(Color.FromRgb(r, g, b)); }
        internal static void ShowResult(ExportCompletionData data)
        {
            IntPtr owner = IntPtr.Zero;
            try { owner = Process.GetCurrentProcess().MainWindowHandle; } catch (InvalidOperationException) { }
            ShowResult(data, owner);
        }
        internal static void ShowResult(ExportCompletionData data, IntPtr owner)
        {
            ExportCompletionWindow window = new ExportCompletionWindow(data, delegate { LocalViewerLauncher.OpenFolder(data.ScvSucceeded ? data.ScvOutputPath : data.OutputPath); }, delegate
            {
                string executable = LocalViewerLauncher.FindViewer();
                if (executable == null)
                    using (Forms.OpenFileDialog choose = new Forms.OpenFileDialog { Title = "选择支持直接打开模型的 BRIGHT VISION 查看器", Filter = "BRIGHT VISION 查看器|BIM Model Viewer.exe", CheckFileExists = true, Multiselect = false })
                    {
                        if (choose.ShowDialog() != Forms.DialogResult.OK) throw new OperationCanceledException();
                        executable = choose.FileName;
                        if (!LocalViewerLauncher.IsCompatible(executable)) throw new InvalidOperationException("此查看器不支持直接打开模型，请使用配套新版查看器。旧包仍可在查看器内手动选择打开。");
                        try { LocalViewerLauncher.RememberViewer(executable); } catch (IOException) { } catch (UnauthorizedAccessException) { } catch (System.Security.SecurityException) { }
                    }
                Process.Start(LocalViewerLauncher.StartInfo(executable, data.OutputPath));
            });
            try { if (owner != IntPtr.Zero) new WindowInteropHelper(window).Owner = owner; } catch (InvalidOperationException) { }
            window.ShowDialog();
        }
        private sealed class SizeRing : FrameworkElement
        {
            private readonly double? ratio;
            internal SizeRing(double? ratio) { this.ratio = ratio; }
            protected override void OnRender(DrawingContext drawing)
            {
                base.OnRender(drawing); Point center = new Point(110, 110); double radius = 95;
                drawing.DrawEllipse(null, new Pen(Brush(232, 237, 242), 18), center, radius, radius);
                if (!ratio.HasValue || ratio.Value <= 0) return;
                Pen pen = new Pen(ratio.Value > 1 ? Brush(213, 139, 46) : Brush(81, 163, 114), 18); double value = Math.Min(1, ratio.Value);
                if (value >= 1) { drawing.DrawEllipse(null, pen, center, radius, radius); return; }
                double angle = value * Math.PI * 2; StreamGeometry arc = new StreamGeometry();
                using (StreamGeometryContext geometry = arc.Open()) { geometry.BeginFigure(new Point(110, 15), false, false); geometry.ArcTo(new Point(110 + radius * Math.Sin(angle), 110 - radius * Math.Cos(angle)), new Size(radius, radius), 0, value > .5, SweepDirection.Clockwise, true, false); }
                drawing.DrawGeometry(null, pen, arc);
            }
        }
    }
}
