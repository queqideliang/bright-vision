// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using BrightVision.Export;

namespace BrightVision.Revit
{
    // This thread owns only WPF controls and immutable telemetry. Never pass it a
    // Revit object, invoke the Revit dispatcher, or pump messages on the export thread.
    internal sealed class ExportProgressWindow : IDisposable
    {
        private readonly ExportTelemetry telemetry;
        private readonly IntPtr ownerHandle;
        private readonly string initialForecast;
        private readonly long forecastMaximumMilliseconds;
        private int cancellationRequested, released, threadExited;
        private long refreshCount;
        private ExportTelemetryState terminalState;
        private volatile Dispatcher dispatcher;
        private volatile string windowError;
        private Window window;
        private DispatcherTimer timer;
        private TextBlock stage, elapsed, forecast, counts, bytes, source, status, footerHint;
        private Button cancel;
        private StackPanel body;
        private bool allowClose, closed, ownsDispatcher, closeHint;
        private HwndSource nativeSource;
        private const int GwlStyle = -16, WsMinimizeBox = 0x20000, WmSysCommand = 0x112, ScMinimize = 0xf020;
        internal bool CancellationRequested { get { return Interlocked.CompareExchange(ref cancellationRequested, 0, 0) != 0; } }
        internal string WindowError { get { return windowError; } }

        internal static ExportProgressWindow Start(ExportTelemetry telemetry)
        { return Start(telemetry, IntPtr.Zero); }
        internal static ExportProgressWindow Start(ExportTelemetry telemetry, IntPtr ownerHandle)
        { return Start(telemetry, ownerHandle, null, 0); }
        internal static ExportProgressWindow Start(ExportTelemetry telemetry, IntPtr ownerHandle, ExportForecastEstimate estimate)
        { return Start(telemetry, ownerHandle, ExportForecast.ProgressText(estimate), ForecastMaximumMilliseconds(estimate)); }
        internal static ExportProgressWindow Start(ExportTelemetry telemetry, IntPtr ownerHandle, string forecastText, long maximumMilliseconds)
        {
            var progress = new ExportProgressWindow(telemetry, ownerHandle, forecastText, maximumMilliseconds);
            try
            {
                var thread = new Thread(progress.Run) { IsBackground = true, Name = "BRIGHT VISION export progress" };
                thread.SetApartmentState(ApartmentState.STA); thread.Start();
            }
            catch (Exception error) { progress.windowError = error.GetType().Name + ": " + error.Message; Interlocked.Exchange(ref progress.threadExited, 1); }
            return progress;
        }
        // The constructor and BuildWindow also support off-screen layout fixtures.
        internal ExportProgressWindow(ExportTelemetry telemetry) : this(telemetry, IntPtr.Zero) { }
        internal ExportProgressWindow(ExportTelemetry telemetry, IntPtr ownerHandle)
            : this(telemetry, ownerHandle, null, 0) { }
        internal ExportProgressWindow(ExportTelemetry telemetry, IntPtr ownerHandle, ExportForecastEstimate estimate)
            : this(telemetry, ownerHandle, ExportForecast.ProgressText(estimate), ForecastMaximumMilliseconds(estimate)) { }
        internal ExportProgressWindow(ExportTelemetry telemetry, IntPtr ownerHandle, string forecastText, long maximumMilliseconds)
        {
            if (telemetry == null) throw new ArgumentNullException("telemetry");
            this.telemetry = telemetry; this.ownerHandle = ownerHandle;
            initialForecast = String.IsNullOrWhiteSpace(forecastText) ? ExportForecast.ProgressText(null) : forecastText;
            forecastMaximumMilliseconds = Math.Max(0, maximumMilliseconds);
        }
        private static long ForecastMaximumMilliseconds(ExportForecastEstimate estimate)
        { return estimate != null && estimate.IsAvailable ? (long)(estimate.MaximumSeconds * 1000) : 0; }
        internal void RequestCancellation() { if (!DisplayState().IsTerminal) Interlocked.Exchange(ref cancellationRequested, 1); }
        private void Run()
        { RunWindowLoop(true); }
        // The false branch permits an independent STA/timer fixture without
        // creating any HWND or showing a native window.
        private void RunWindowLoop(bool showWindow)
        {
            try
            {
                dispatcher = Dispatcher.CurrentDispatcher; ownsDispatcher = true;
                window = BuildWindow();
                timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
                timer.Tick += delegate { Refresh(); };
                Refresh(); if (!DisplayState().IsTerminal) timer.Start();
                // Release may precede the STA startup. Still present the final
                // immutable result; only the user closes a terminal window.
                if (showWindow) window.Show();
                if (!dispatcher.HasShutdownStarted) Dispatcher.Run();
            }
            catch (Exception error) { windowError = error.GetType().Name + ": " + error.Message; }
            finally
            {
                if (timer != null) timer.Stop();
                allowClose = true;
                try { if (window != null && !closed) window.Close(); } catch (Exception) { }
                if (dispatcher != null && !dispatcher.HasShutdownStarted) dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
                Interlocked.Exchange(ref threadExited, 1);
            }
        }

        internal Window BuildWindow()
        {
            if (dispatcher == null) dispatcher = Dispatcher.CurrentDispatcher;
            window = new Window
            {
                Title = "BRIGHT VISION · 模型导出进度" + (String.IsNullOrWhiteSpace(telemetry.ModelName) ? "" : " · " + ExportTelemetry.Bound(telemetry.ModelName, 80)), Width = 620, Height = 520, MinWidth = 440, MinHeight = 340,
                MaxHeight = Math.Max(340, SystemParameters.WorkArea.Height - 32), ShowInTaskbar = true,
                ResizeMode = ResizeMode.CanResizeWithGrip, ShowActivated = false, Topmost = false,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = Brushes.White,
                FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 13, Foreground = ColorBrush(30, 48, 68)
            };
            if (ownerHandle != IntPtr.Zero)
            {
                // A HWND is the only host value allowed across this thread
                // boundary. Ownership keeps the window above Revit without
                // setting global Topmost or activating another application.
                try { new WindowInteropHelper(window).Owner = ownerHandle; }
                catch (Exception error) { windowError = "Owner: " + error.GetType().Name + ": " + error.Message; }
            }
            window.Closing += OnClosing; window.Closed += OnClosed;
            window.SourceInitialized += OnSourceInitialized;
            window.StateChanged += OnStateChanged;
            var layout = new Grid { Background = Brushes.White }; layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition()); layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); window.Content = layout;
            var header = new Border { Background = ColorBrush(17, 35, 55), Padding = new Thickness(22, 15, 22, 15),
                Child = new TextBlock { Text = "BV  ·  BRIGHT VISION", FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White } };
            layout.Children.Add(header);
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Grid.SetRow(scroll, 1); layout.Children.Add(scroll); body = new StackPanel { Margin = new Thickness(22, 18, 22, 16) }; scroll.Content = body;
            stage = Text("", 20, true); body.Children.Add(stage);
            if (!String.IsNullOrWhiteSpace(telemetry.ModelName)) { var model = Text("模型  " + telemetry.ModelName, 12, false); model.Margin = new Thickness(0, 5, 0, 0); body.Children.Add(model); }
            elapsed = Text("", 14, false); elapsed.Margin = new Thickness(0, 7, 0, 14); body.Children.Add(elapsed);
            forecast = Text("", 12, false); forecast.Foreground = ColorBrush(54, 109, 94);
            forecast.Margin = new Thickness(0, 0, 0, 10); body.Children.Add(forecast);
            counts = Text("", 14, false); counts.Margin = new Thickness(0, 0, 0, 10); body.Children.Add(counts);
            bytes = Text("", 13, false); bytes.Margin = new Thickness(0, 0, 0, 12); body.Children.Add(bytes);
            source = Text("", 12, false); source.Foreground = ColorBrush(89, 105, 123); body.Children.Add(source);
            status = Text("", 12, false); status.Margin = new Thickness(0, 14, 0, 0); status.Foreground = ColorBrush(89, 105, 123); body.Children.Add(status);
            var footer = new Border { Background = ColorBrush(245, 248, 252), Padding = new Thickness(22, 12, 22, 12) }; Grid.SetRow(footer, 2); layout.Children.Add(footer);
            var actions = new DockPanel { LastChildFill = true }; footer.Child = actions;
            cancel = new Button { Content = "取消导出", MinWidth = 110, Height = 34, Margin = new Thickness(16, 0, 0, 0), Padding = new Thickness(12, 0, 12, 0), Background = Brushes.White, Foreground = ColorBrush(36, 104, 184) };
            cancel.Click += delegate { if (DisplayState().IsTerminal) window.Close(); else { RequestCancellation(); Refresh(); } }; DockPanel.SetDock(cancel, Dock.Right); actions.Children.Add(cancel);
            footerHint = Text("导出期间保留此窗口；结束后可关闭。", 12, false); actions.Children.Add(footerHint);
            Refresh(); return window;
        }
        internal void Refresh()
        {
            if (closed || stage == null) return;
            Interlocked.Increment(ref refreshCount);
            ExportTelemetryState state = DisplayState(); ExportProgressSnapshot p = state.Progress;
            stage.Text = state.Status == "completed" ? "导出完成" : state.Status == "partial" ? "导出部分完成" : state.Status == "failed" ? "导出未完成" : state.Status == "cancelled" ? "导出已取消" : StageLabel(p.Stage);
            long milliseconds = state.IsTerminal ? state.ElapsedMilliseconds : telemetry.ElapsedMilliseconds;
            long staleSeconds = Math.Max(0, milliseconds - state.ElapsedMilliseconds) / 1000;
            elapsed.Text = "已用时间  " + FormatElapsed(milliseconds)
                + (state.IsTerminal ? "  ·  结果已固定" : "\n最近导出数据更新  " + staleSeconds.ToString(CultureInfo.InvariantCulture) + " 秒前");
            forecast.Visibility = Visibility.Visible;
            forecast.Text = initialForecast + (!state.IsTerminal && forecastMaximumMilliseconds > 0 && milliseconds > forecastMaximumMilliseconds
                ? "\n已超出初始预估，正在继续处理；实际用时以上方计时为准。" : "");
            counts.Text = "累计构件  " + Number(p.Components) + "    节点  " + Number(p.Nodes) + "\n几何网格  " + Number(p.Meshes) + "    三角形  " + Number(p.Triangles);
            bytes.Text = "模型 JSON 已写出  " + FormatBytes(p.ModelJsonBytes)
                + (p.BinaryGeometryBytes > 0 ? "    二进制几何已写出  " + FormatBytes(p.BinaryGeometryBytes) : "")
                + "\n附件已写出  " + FormatBytes(p.AssetBytes) + "    ZIP 已写出  " + FormatBytes(p.ZipBytes);
            source.Text = "最近构件  " + (String.IsNullOrEmpty(p.ElementName) ? "—" : p.ElementName)
                + (String.IsNullOrEmpty(p.ElementId) ? "" : "  [" + p.ElementId + "]")
                + (String.IsNullOrEmpty(p.Category) ? "" : "\n类别  " + p.Category)
                + (String.IsNullOrEmpty(p.LinkScope) ? "" : "\n链接实例  " + p.LinkScope);
            status.Text = state.IsTerminal ? TerminalText(state) : CancellationRequested
                ? "已请求取消，正在等待当前构件处理到安全检查点。" : forecastMaximumMilliseconds <= 0
                ? "显示已处理数量；模型总量未知，不估算百分比。复杂构件处理中数量可能暂时不变。"
                : "时间为导出前预估；下方计数反映实际已处理工作量。复杂构件处理中数量可能暂时不变。";
            if (state.Status == "completed" && !String.IsNullOrWhiteSpace(telemetry.OutputPath)) status.Text += "\n保存位置：" + telemetry.OutputPath;
            if (!state.IsTerminal && staleSeconds >= 15) status.Text += "\n当前阶段尚未返回新进度；界面计时更新不表示模型处理已有新的结果。";
            if (!state.IsTerminal && closeHint) status.Text += "\n导出尚未结束，此窗口会继续显示。需要停止请点击“取消导出”。";
            if (telemetry.DiagnosticError != null) status.Text += state.IsTerminal
                ? "\n诊断文件未能完整写入；上方显示本次导出结果。" : "\n诊断文件暂时无法写入，导出仍可继续。";
            cancel.IsEnabled = state.IsTerminal || !CancellationRequested;
            cancel.Content = state.IsTerminal ? "关闭" : CancellationRequested ? "正在取消…" : "取消导出";
            footerHint.Text = state.IsTerminal ? "结果保留供查看；点击“关闭”结束此窗口。" : "导出期间保留此窗口；结束后可关闭。";
            if (state.IsTerminal && body.Children.IndexOf(status) > body.Children.IndexOf(counts))
            {
                // Put the outcome/reason ahead of detailed counts so a compact
                // window does not bury a failure below the scroll viewport.
                body.Children.Remove(status); body.Children.Insert(body.Children.IndexOf(counts), status);
                status.Margin = new Thickness(0, 0, 0, 12);
            }
            if (state.IsTerminal && timer != null) timer.Stop();
        }
        private void OnClosing(object sender, CancelEventArgs args)
        {
            if (!allowClose && !DisplayState().IsTerminal) { args.Cancel = true; closeHint = true; Refresh(); }
        }
        private void OnClosed(object sender, EventArgs args)
        {
            closed = true;
            if (timer != null) timer.Stop();
            if (nativeSource != null) { nativeSource.RemoveHook(NativeMessage); nativeSource = null; }
            if (ownsDispatcher && dispatcher != null && !dispatcher.HasShutdownStarted) dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
        }
        private void OnSourceInitialized(object sender, EventArgs args)
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            try
            {
                int style = GetWindowLong(handle, GwlStyle); SetWindowLong(handle, GwlStyle, style & ~WsMinimizeBox);
                SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);
                nativeSource = HwndSource.FromHwnd(handle); if (nativeSource != null) nativeSource.AddHook(NativeMessage);
            }
            catch (Exception error) { windowError = "Window style: " + error.GetType().Name + ": " + error.Message; }
        }
        private IntPtr NativeMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == WmSysCommand && (wParam.ToInt64() & 0xfff0) == ScMinimize && !DisplayState().IsTerminal)
            { handled = true; closeHint = true; Refresh(); }
            return IntPtr.Zero;
        }
        private void OnStateChanged(object sender, EventArgs args)
        {
            if (window.WindowState == WindowState.Minimized && !DisplayState().IsTerminal)
            { window.WindowState = WindowState.Normal; closeHint = true; Refresh(); }
        }
        // Finish is safe before the STA exists. A late callback after user Close
        // never creates or reopens a window. No producer waits on the dispatcher.
        internal void Finish()
        { DisplayState(); NotifyWindow(); }
        internal void Release()
        {
            if (Interlocked.Exchange(ref released, 1) != 0) return;
            ExportTelemetryState state = DisplayState();
            if (!state.IsTerminal)
            {
                // The command must end telemetry before releasing the consumer.
                // Preserve a visible failure if that contract is ever violated;
                // do not write telemetry from this independent consumer thread.
                Interlocked.CompareExchange(ref terminalState, new ExportTelemetryState("failed", DateTime.UtcNow,
                    telemetry.ElapsedMilliseconds, state.Progress, null, "导出命令已结束，但未收到最终结果。请查看导出诊断。"), null);
            }
            NotifyWindow();
        }
        public void Dispose() { Release(); }
        private ExportTelemetryState DisplayState()
        {
            ExportTelemetryState frozen = Interlocked.CompareExchange(ref terminalState, null, null);
            if (frozen != null) return frozen;
            ExportTelemetryState state = telemetry.Latest;
            if (state.IsTerminal) { Interlocked.CompareExchange(ref terminalState, state, null); return terminalState; }
            return state;
        }
        private void NotifyWindow()
        {
            Dispatcher current = dispatcher;
            if (current == null || current.HasShutdownStarted || Interlocked.CompareExchange(ref threadExited, 0, 0) != 0) return;
            if (current.CheckAccess()) { Refresh(); return; }
            try { current.BeginInvoke(new Action(Refresh), DispatcherPriority.Background); }
            catch (InvalidOperationException) { }
        }
        private static string TerminalText(ExportTelemetryState state)
        {
            string result = !String.IsNullOrWhiteSpace(state.Hint) ? state.Hint : state.Status == "completed"
                ? "模型 ZIP 已保存。" : state.Status == "partial" ? "BV ZIP 已保存，后续步骤未完成。" : state.Status == "cancelled" ? "用户取消导出，未生成完成状态的模型包。" : "导出未完成，请查看原因。";
            if ((state.Status == "failed" || state.Status == "partial") && !String.IsNullOrWhiteSpace(state.Exception))
            {
                // Preserve the full exception in telemetry, but do not bury the
                // useful counts beneath stack frames in the result window.
                foreach (string line in state.Exception.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (String.IsNullOrWhiteSpace(line)) continue;
                    result += "\n原因：" + ExportTelemetry.Bound(line.Trim(), 1000) + "\n完整错误见导出诊断记录。";
                    break;
                }
            }
            return result;
        }
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr handle, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr handle, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);
        internal static string StageLabel(string value)
        {
            switch (value)
            {
                case "starting": return "准备导出";
                case "geometry": case "exporting": return "正在导出模型几何";
                case "attachments": return "正在写入模型附件";
                case "metadata": return "正在写入构件信息";
                case "packaging-records": return "正在写入剩余模型记录";
                case "packaging-metadata": return "正在写入模型清单";
                case "packaging-archive": return "正在完成 ZIP 压缩目录";
                case "packaging-flushing": return "正在将 ZIP 写入磁盘";
                case "committing": return "正在提交完成的模型 ZIP";
                case "packaging": case "complete": return "正在完成模型 ZIP";
                default: return String.IsNullOrWhiteSpace(value) ? "正在导出模型" : value;
            }
        }
        internal static string FormatElapsed(long milliseconds)
        {
            var duration = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
            return ((long)duration.TotalHours).ToString("00", CultureInfo.InvariantCulture) + ":" + duration.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" + duration.Seconds.ToString("00", CultureInfo.InvariantCulture);
        }
        internal static string FormatBytes(long? value)
        {
            if (!value.HasValue) return "待测量";
            double bytes = value.Value; string[] units = { "B", "KiB", "MiB", "GiB", "TiB" }; int unit = 0;
            while (bytes >= 1024 && unit < units.Length - 1) { bytes /= 1024; unit++; }
            return bytes.ToString(unit == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[unit];
        }
        private static string Number(long value) { return value.ToString("N0", CultureInfo.InvariantCulture); }
        private static TextBlock Text(string value, double size, bool bold)
        { return new TextBlock { Text = value, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }; }
        private static SolidColorBrush ColorBrush(byte r, byte g, byte b) { return new SolidColorBrush(Color.FromRgb(r, g, b)); }
    }
}
