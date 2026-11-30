using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using BrightVision.Export;
using BrightVision.Revit;

internal static class ExportProgressWindowFixture
{
    private static int checks;
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); checks++; }
    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (DependencyObject child in Tree(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static string Texts(DependencyObject root)
    {
        var content = root as FrameworkElement;
        if (content != null && !content.IsMeasureValid)
        {
            double width = content.RenderSize.Width > 0 ? content.RenderSize.Width : 620;
            double height = content.RenderSize.Height > 0 ? content.RenderSize.Height : 520;
            content.Measure(new Size(width, height)); content.Arrange(new Rect(0, 0, width, height)); content.UpdateLayout();
        }
        var result = new StringBuilder(); foreach (var item in Tree(root)) { var text = item as TextBlock; if (text != null) result.AppendLine(text.Text); } return result.ToString();
    }
    private static Button CancelButton(DependencyObject root)
    { foreach (var item in Tree(root)) { var button = item as Button; if (button != null) return button; } throw new InvalidOperationException("Cancel button missing."); }
    private static void Layout(Window window, double width, double height, string path)
    {
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(width, height)); content.Arrange(new Rect(0, 0, width, height)); content.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using (var stream = File.Create(path)) encoder.Save(stream);
        Button cancel = CancelButton(content); Rect bounds = cancel.TransformToAncestor(content).TransformBounds(new Rect(new Point(), cancel.RenderSize));
        Check(bounds.Top >= 0 && bounds.Bottom <= height && bounds.Left >= 0 && bounds.Right <= width, "Cancel button was clipped in compact layout.");
        Check(!window.IsVisible && !window.IsLoaded, "Off-screen fixture displayed or loaded a native window.");
    }
    private static object Field(object target, string name)
    { return target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target); }
    private static void Wait(Func<bool> ready, string message)
    {
        var watch = Stopwatch.StartNew();
        while (!ready()) { if (watch.ElapsedMilliseconds > 6000) throw new InvalidOperationException(message); Thread.Sleep(20); }
    }
    private static void OnSta(ExportProgressWindow progress, Action<Window> action)
    {
        Wait(delegate { return Field(progress, "window") != null && (long)Field(progress, "refreshCount") >= 2; }, "Progress STA did not build its content.");
        var dispatcher = (Dispatcher)Field(progress, "dispatcher");
        using (var completed = new ManualResetEvent(false))
        {
            Exception failure = null;
            dispatcher.BeginInvoke(new Action(delegate { try { action((Window)Field(progress, "window")); } catch (Exception error) { failure = error; } finally { completed.Set(); } }), DispatcherPriority.ContextIdle);
            if (!completed.WaitOne(6000)) throw new InvalidOperationException("Progress STA callback did not run.");
            if (failure != null) throw failure;
        }
    }
    private static Thread StartHiddenLoop(ExportProgressWindow progress)
    {
        var thread = new Thread(delegate()
        {
            typeof(ExportProgressWindow).GetMethod("RunWindowLoop", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(progress, new object[] { false });
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return thread;
    }
    private static void CheckNativeMinimize(ExportProgressWindow progress, bool expected)
    {
        object[] args = { IntPtr.Zero, 0x112, new IntPtr(0xf020), IntPtr.Zero, false };
        typeof(ExportProgressWindow).GetMethod("NativeMessage", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(progress, args);
        Check((bool)args[4] == expected, "Minimize command policy differs from running/terminal state.");
    }
    private static void Run(string root)
    {
        long time = 3661000;
        var telemetry = new ExportTelemetry(Path.Combine(root, "diagnostics"), "output.zip", "合模", "当前三维", "2018", delegate { return DateTime.UtcNow; }, delegate { return time; });
        telemetry.ReportSnapshot(new ExportProgressSnapshot("geometry", 12345, 2100000, 456, 7000000000L,
            1073741824L, 0, null, "doc-1", "link-1", "123456", "uid", "链接建筑墙体 " + new String('长', 100), "墙", 2147483648L));
        var progress = new ExportProgressWindow(telemetry); Window window = progress.BuildWindow();
        var content = (FrameworkElement)window.Content; bool closed = false; window.Closed += delegate { closed = true; };
        Layout(window, 620, 520, Path.Combine(root, "progress-normal.png"));
        string text = Texts(content);
        Check(text.Contains("01:01:01") && text.Contains("2,100,000") && text.Contains("7,000,000,000"), "Elapsed or large counters were not rendered.");
        Check(text.Contains("1.0 GiB") && text.Contains("0 B") && text.Contains("待测量"), "Byte values or unknown state were misleading.");
        Check(text.Contains("二进制几何已写出") && text.Contains("2.0 GiB"), "Binary bytes must render separately from JSON and ZIP bytes.");
        Check(text.Contains("不估算百分比") && text.Contains("导出期间保留此窗口"), "Progress scope or close behavior was not explained.");
        Check(text.Contains("link-1") && text.Contains("123456"), "Last source context was not displayed.");
        Check(!progress.CancellationRequested && CancelButton(content).IsEnabled, "Cancellation was requested without user action.");
        time += 5000; progress.Refresh();
        Check(Texts(content).Contains("01:01:06"), "Elapsed time stopped while processing one element.");
        Visibility visibility = window.Visibility; window.Close();
        Check(!closed && window.Visibility == visibility && !progress.CancellationRequested, "Running X hid/destroyed the window or cancelled export.");
        Check(Texts(content).Contains("此窗口会继续显示"), "Rejected running X was not explained.");
        CheckNativeMinimize(progress, true);
        window.WindowState = WindowState.Minimized;
        // WPF raises StateChanged only after native creation. Invoke the exact
        // handler for this entirely off-screen state-policy assertion.
        typeof(ExportProgressWindow).GetMethod("OnStateChanged", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(progress, new object[] { window, EventArgs.Empty });
        Check(window.WindowState != WindowState.Minimized, "Running window stayed minimized.");
        Check(!window.Topmost && !window.ShowActivated && window.ResizeMode == ResizeMode.CanResizeWithGrip, "Progress window steals global foreground or cannot resize.");
        Check(window.Title.Contains("合模") && Texts(content).Contains("模型  合模"), "Concurrent export results cannot be distinguished by model name.");
        time += 20000; progress.Refresh();
        Check(Texts(content).Contains("25 秒前") && Texts(content).Contains("不表示模型处理已有新的结果"), "Stale source updates were confused with UI heartbeat.");
        Layout(window, 440, 340, Path.Combine(root, "progress-compact.png"));
        CancelButton(content).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(progress.CancellationRequested && !CancelButton(content).IsEnabled, "Cancel button did not set the flag or remained active.");
        Check(Texts(content).Contains("安全检查点"), "Delayed cancellation was not explained.");
        bool cancelObserved = false;
        var reader = new Thread(delegate() { cancelObserved = progress.CancellationRequested; }); reader.Start(); reader.Join();
        Check(cancelObserved, "Export thread could not observe cancellation.");
        Check(telemetry.Latest.Status == "running", "UI mutated the exporter terminal status instead of requesting cancellation.");
        telemetry.Cancel("用户取消导出。"); progress.Refresh();
        Check(Texts(content).Contains("导出已取消") && CancelButton(content).IsEnabled && (string)CancelButton(content).Content == "关闭", "Terminal cancellation did not expose a working Close button.");
        string frozen = Texts(content); time += 50000;
        progress.Finish(); progress.Dispose(); progress.Dispose(); progress.Refresh();
        Check(!closed && Texts(content) == frozen, "Release destroyed terminal result or elapsed/counters did not freeze.");
        CheckNativeMinimize(progress, false);
        Layout(window, 440, 340, Path.Combine(root, "progress-cancelled.png"));
        Check(ExportProgressWindow.FormatElapsed(90061000) == "25:01:01", "Long exports wrapped the hour counter.");
        Check(ExportProgressWindow.FormatBytes(null) != ExportProgressWindow.FormatBytes(0), "Unknown bytes were shown as zero.");
        CancelButton(content).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(closed && !window.IsVisible, "Terminal Close did not close the window.");
        progress.Finish(); progress.Release();
        Check(closed, "Late Finish/Release reopened terminal window.");
        telemetry.Dispose();
        FailureAndFallback(root);
        PartialCompletion(root);
        IndependentTimer(root);
        FastFinish(root);
        StartupFailure(root);
        NativeOwner(root);
        InitialForecast(root);
        UnavailableForecast(root);
        foreach (string key in new[] { "packaging-records", "packaging-metadata", "packaging-archive", "packaging-flushing", "committing" })
            Check(ExportProgressWindow.StageLabel(key) != key, "Finalization milestone is not localized: " + key);
        File.WriteAllText(Path.Combine(root, "report.json"), Json.Encode(new Dictionary<string, object> { { "result", "PASS" }, { "assertions", checks }, { "scope", "Production WPF off-screen layouts; real Calculate to forecast-object constructor with visible valid/unavailable/null forecasts and overrun; running X/minimize, safe cancellation, immutable terminal results, exact STA timer, fast finish before startup and hidden native owner with blocked owner thread; no Revit or native desktop input" }, { "uiShown", false }, { "hiddenNativeOwnerFixture", true } }), new UTF8Encoding(false));
    }
    private static ExportTelemetry Telemetry(string root, string name, Func<long> time)
    { return new ExportTelemetry(Path.Combine(root, name), "output.zip", "Model", "3D", "2018", delegate { return DateTime.UtcNow; }, time); }
    private static TextBlock VisibleForecast(ExportProgressWindow progress, Window window)
    {
        Texts((DependencyObject)window.Content); // Measure and arrange production controls off-screen.
        var forecast = (TextBlock)Field(progress, "forecast");
        Check(forecast.Visibility == Visibility.Visible && forecast.ActualHeight > 0, "Forecast text exists but is hidden or has zero layout height.");
        Check(!String.IsNullOrWhiteSpace(forecast.Text), "Forecast area is blank.");
        return forecast;
    }
    private static void InitialForecast(string root)
    {
        long now = 1000;
        var telemetry = Telemetry(root, "forecast", delegate { return now; });
        var estimate = ExportForecast.Calculate(new ExportForecastRequest { CandidateElements = 2300, OptimizeMeshes = true, FastCompression = true }, null);
        Check(estimate.IsAvailable && estimate.CalibrationSamples == 0 && estimate.MaximumSeconds > 1, "Fixture must exercise a real available first forecast.");
        Check(Math.Abs(estimate.ExpectedSeconds - 31.6) < 0.00001 && estimate.MaximumSeconds == 90 && estimate.RangeText.Contains("1 分 30 秒"), "Forecast display rounds raw 79 seconds up to 90; its numeric upper bound must match without changing the expected duration.");
        // Same scalar forecast-object entry point used by RevitApp, rather than a fabricated display string.
        var progress = new ExportProgressWindow(telemetry, IntPtr.Zero, estimate);
        Window window = progress.BuildWindow();
        Layout(window, 620, 520, Path.Combine(root, "progress-forecast.png"));
        TextBlock forecast = VisibleForecast(progress, window);
        Check(forecast.Text.Contains(estimate.RangeText) && forecast.Text.Contains(estimate.BasisText) && forecast.Text.Contains("首次粗估"), "Calculated forecast range or basis was omitted by the actual entry point.");
        Check(!forecast.Text.Contains("已超出初始预估"), "Forecast overrun appeared before its upper bound.");
        now = 80000; progress.Refresh();
        Check(!VisibleForecast(progress, window).Text.Contains("已超出初始预估"), "80 seconds was marked overdue although the displayed forecast upper bound is 90 seconds.");
        now = (long)(estimate.MaximumSeconds * 1000); progress.Refresh();
        Check(!VisibleForecast(progress, window).Text.Contains("已超出初始预估"), "The exact forecast upper bound was prematurely treated as an overrun.");
        now += 1000; progress.Refresh();
        Check(VisibleForecast(progress, window).Text.Contains("已超出初始预估") && !forecast.Text.Contains("剩余 0"), "Overrun was presented as zero remaining time.");
        Layout(window, 440, 340, Path.Combine(root, "progress-forecast-compact.png"));
        telemetry.Complete(); progress.Finish();
        Check(!VisibleForecast(progress, window).Text.Contains("正在继续处理"), "Completed export retained an active overrun message.");
        window.Close(); telemetry.Dispose();
    }
    private static void UnavailableForecast(string root)
    {
        string reason = "检测到循环链接，无法确定完整候选总量。";
        ExportForecastEstimate[] estimates = {
            ExportForecast.Calculate(new ExportForecastRequest { CandidateElements = -1 }, null),
            ExportForecast.Calculate(new ExportForecastRequest { CandidateElements = -1, UnavailableReason = reason }, null),
            null
        };
        for (int index = 0; index < estimates.Length; index++)
        {
            ExportForecastEstimate estimate = estimates[index];
            if (estimate != null) Check(!estimate.IsAvailable && !String.IsNullOrWhiteSpace(estimate.BasisText), "Unavailable test must use the real forecast decision and reason.");
            long now = 1000;
            var telemetry = Telemetry(root, "forecast-unavailable-" + index, delegate { return now; });
            var progress = new ExportProgressWindow(telemetry, IntPtr.Zero, estimate);
            Window window = progress.BuildWindow();
            Layout(window, 620, 520, Path.Combine(root, "progress-forecast-unavailable-" + index + ".png"));
            TextBlock forecast = VisibleForecast(progress, window);
            Check(forecast.Text.Contains("预估") || forecast.Text.Contains("预计"), "Missing estimate was not explained as forecast status.");
            Check(estimate == null ? forecast.Text.Contains("尚未取得预估数据") : forecast.Text.Contains(estimate.BasisText), "Unavailable reason was discarded between Calculate and the progress window.");
            if (index == 1) Check(forecast.Text.Contains(reason), "Specific probe failure became a generic unavailable message.");
            now = 7L * 24 * 60 * 60 * 1000; progress.Refresh();
            Check(!VisibleForecast(progress, window).Text.Contains("已超出初始预估") && !forecast.Text.Contains("剩余 0"), "Unavailable estimate invented a numeric upper bound or countdown.");
            Check(CancelButton((DependencyObject)window.Content).IsEnabled, "Unavailable forecast prevented normal export cancellation.");
            if (index == 1) Layout(window, 440, 340, Path.Combine(root, "progress-forecast-unavailable-compact.png"));
            telemetry.Complete(); progress.Finish();
            Check(VisibleForecast(progress, window).Text.Contains(estimate == null ? "尚未取得预估数据" : estimate.BasisText), "Terminal result hid the initial unavailable reason.");
            window.Close(); telemetry.Dispose();
        }
        // Legacy/no-forecast callers must also get an explanatory visible fallback.
        var fallbackTelemetry = Telemetry(root, "forecast-legacy-null", delegate { return 1000; });
        var fallback = new ExportProgressWindow(fallbackTelemetry, IntPtr.Zero, null, 0);
        Window fallbackWindow = fallback.BuildWindow();
        Check(VisibleForecast(fallback, fallbackWindow).Text.Contains("尚未取得预估数据"), "Legacy null entry hid the forecast area.");
        fallbackTelemetry.Complete(); fallback.Finish(); fallbackWindow.Close(); fallbackTelemetry.Dispose();
    }
    private static void FailureAndFallback(string root)
    {
        var telemetry = Telemetry(root, "failure", delegate { return 12000; });
        var progress = new ExportProgressWindow(telemetry); Window window = progress.BuildWindow();
        try { ThrowFixtureFailure(); } catch (IOException failure) { telemetry.Fail(failure); }
        progress.Finish(); progress.Release();
        string text = Texts((DependencyObject)window.Content);
        Check(text.Contains("导出未完成") && text.Contains("Disk write failed with the actual reason."), "Failure reason disappeared when no explicit hint was provided.");
        Check(telemetry.Latest.Exception.Contains("ThrowFixtureFailure") && telemetry.Latest.Exception.Contains("Additional detail"), "Fixture did not retain a real multiline exception and stack in telemetry.");
        Check(!text.Contains("ThrowFixtureFailure") && !text.Contains("Additional detail") && text.Contains("完整错误见导出诊断记录"), "Default terminal UI exposed the full multiline exception stack.");
        Check(text.Contains("00:00:12") && (string)CancelButton((DependencyObject)window.Content).Content == "关闭", "Failure result has no final duration or Close action.");
        Layout(window, 440, 340, Path.Combine(root, "progress-failed.png")); window.Close();
        var unknown = Telemetry(root, "missing-terminal", delegate { return 5000; });
        var fallback = new ExportProgressWindow(unknown); Window fallbackWindow = fallback.BuildWindow(); fallback.Release();
        Check(Texts((DependencyObject)fallbackWindow.Content).Contains("未收到最终结果"), "Release without a terminal state silently removed the window.");
        Check(unknown.Latest.Status == "running", "Progress consumer mutated producer telemetry.");
        fallbackWindow.Close(); unknown.Dispose();
    }
    private static void PartialCompletion(string root)
    {
        foreach (bool cancelled in new[] { false, true })
        {
            long now = 2265312;
            var telemetry = Telemetry(root, cancelled ? "partial-cancelled" : "partial-failed", delegate { return now; });
            telemetry.ReportSnapshot(new ExportProgressSnapshot("SCV conversion", 240674, 255739, 49457, 100991979, 2476475607L, 3588600, 588721252));
            string hint = "BV ZIP 已保存，可正常打开：output.zip；" + (cancelled ? "SCV 转换已取消。" : "SCV 转换未完成。");
            telemetry.Partial(cancelled ? null : new InvalidDataException("SCV memory preflight exceeds budget.\nDiagnostic detail remains in the log."), hint);
            var progress = new ExportProgressWindow(telemetry); Window window = progress.BuildWindow(); progress.Finish(); progress.Release();
            string text = Texts((DependencyObject)window.Content);
            Check(text.Contains("导出部分完成") && text.Contains("BV ZIP 已保存") && text.Contains("output.zip"), "Partial result must show the usable BV ZIP and its path.");
            Check(!text.Contains("导出未完成") && !text.Contains("未生成完成状态的模型包"), "A failed/cancelled conversion was presented as a lost BV export.");
            Check(text.Contains(cancelled ? "SCV 转换已取消" : "SCV memory preflight exceeds budget."), "Partial result lost the conversion cause.");
            Check(!text.Contains("Diagnostic detail remains"), "Partial UI exposed the full multiline exception instead of its diagnostic summary.");
            Check((string)CancelButton((DependencyObject)window.Content).Content == "关闭", "Partial terminal result did not allow Close.");
            now += 100000; progress.Refresh();
            Check(Texts((DependencyObject)window.Content).Contains("00:37:45"), "Partial result elapsed time continued growing.");
            Layout(window, 440, 340, Path.Combine(root, cancelled ? "progress-partial-cancelled.png" : "progress-partial-failed.png"));
            window.Close(); telemetry.Dispose();
        }
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ThrowFixtureFailure()
    { throw new IOException("Disk write failed with the actual reason.\nAdditional detail retained in the diagnostic log."); }
    private static void IndependentTimer(string root)
    {
        long now = 1000;
        var telemetry = Telemetry(root, "timer", delegate { return Interlocked.Read(ref now); });
        telemetry.ReportSnapshot(new ExportProgressSnapshot("geometry", 123));
        var progress = new ExportProgressWindow(telemetry); Thread thread = StartHiddenLoop(progress);
        try
        {
            Wait(delegate { return (long)Field(progress, "refreshCount") >= 4; }, "Independent STA timer did not advance without producer reports.");
            Interlocked.Exchange(ref now, 23000);
            Wait(delegate { return (long)Field(progress, "refreshCount") >= 6; }, "Independent timer stopped while producer remained idle.");
            OnSta(progress, delegate(Window window)
            {
                string text = Texts((DependencyObject)window.Content);
                Check(text.Contains("00:00:23") && text.Contains("22 秒前") && text.Contains("123"), "Timer did not expose elapsed time and stale source independently.");
                Check(!window.IsVisible && !window.IsLoaded, "Timer fixture unexpectedly displayed a window.");
                window.Close(); Check(!(bool)Field(progress, "closed"), "Running Close exited the STA.");
            });
            telemetry.Complete(); progress.Finish(); progress.Release();
            OnSta(progress, delegate(Window window)
            {
                progress.Refresh();
                Check(!((DispatcherTimer)Field(progress, "timer")).IsEnabled, "Terminal timer was left running.");
                Check(Texts((DependencyObject)window.Content).Contains("导出完成"), "Complete state did not reach independent STA.");
            });
            long stoppedCount = (long)Field(progress, "refreshCount"); Thread.Sleep(550);
            Check((long)Field(progress, "refreshCount") == stoppedCount, "Terminal heartbeat continued after freeze.");
            OnSta(progress, delegate(Window window) { window.Close(); });
            Check(thread.Join(6000) && (int)Field(progress, "threadExited") == 1, "User terminal Close leaked the STA dispatcher.");
        }
        finally
        {
            telemetry.Cancel();
            if (thread.IsAlive) { progress.Finish(); OnSta(progress, delegate(Window window) { window.Close(); }); thread.Join(6000); }
        }
    }
    private static void FastFinish(string root)
    {
        var telemetry = Telemetry(root, "fast-finish", delegate { return 72; });
        telemetry.ReportSnapshot(new ExportProgressSnapshot("complete", 9, 8, 7, 6, 5, 4, 3)); telemetry.Complete();
        var progress = new ExportProgressWindow(telemetry); progress.Finish(); progress.Release(); progress.Dispose();
        Thread thread = StartHiddenLoop(progress);
        OnSta(progress, delegate(Window window)
        {
            Check(Texts((DependencyObject)window.Content).Contains("导出完成") && (string)CancelButton((DependencyObject)window.Content).Content == "关闭", "Fast completion before STA startup lost terminal UI.");
            Check(Texts((DependencyObject)window.Content).Contains("保存位置：output.zip"), "Completed result omitted its saved output path.");
            progress.RequestCancellation(); Check(!progress.CancellationRequested, "Terminal result accepted a new cancellation request.");
            Check(!((DispatcherTimer)Field(progress, "timer")).IsEnabled, "Fast-finished timer was started."); window.Close();
        });
        Check(thread.Join(6000), "Fast-finished terminal close did not end dispatcher."); progress.Finish(); progress.Release();
        Check(progress.WindowError == null, "Fast-finished STA reported an error.");
    }
    private static void StartupFailure(string root)
    {
        bool failClock = false;
        var telemetry = Telemetry(root, "startup-error", delegate { if (failClock) throw new InvalidOperationException("Injected UI clock failure"); return 0; });
        failClock = true;
        var progress = new ExportProgressWindow(telemetry); Thread thread = StartHiddenLoop(progress);
        Check(thread.Join(6000) && (int)Field(progress, "threadExited") == 1, "UI startup exception left a dispatcher thread alive.");
        Check(progress.WindowError != null && progress.WindowError.Contains("Injected UI clock failure"), "UI startup error was not preserved for the caller.");
    }
    private static void NativeOwner(string root)
    {
        // Create a hidden same-process owner HWND, then deliberately block its
        // thread. This exercises ownership without displaying or controlling a
        // desktop window, and makes a blocking cross-thread send detectable.
        IntPtr owner = IntPtr.Zero; Exception ownerError = null;
        var ownerReady = new ManualResetEvent(false); var ownerRelease = new ManualResetEvent(false);
        Thread ownerThread = new Thread(delegate()
        {
            HwndSource source = null;
            try
            {
                var parameters = new HwndSourceParameters("BV hidden owner fixture") { WindowStyle = unchecked((int)0x80000000), Width = 1, Height = 1 };
                source = new HwndSource(parameters); owner = source.Handle; ownerReady.Set(); ownerRelease.WaitOne(15000);
            }
            catch (Exception error) { ownerError = error; ownerReady.Set(); }
            finally { if (source != null) source.Dispose(); }
        }) { IsBackground = true };
        ownerThread.SetApartmentState(ApartmentState.STA); ownerThread.Start();
        Check(ownerReady.WaitOne(6000) && owner != IntPtr.Zero && ownerError == null, "Hidden native owner could not be created.");
        var telemetry = Telemetry(root, "native-owner", delegate { return 100; });
        var progress = new ExportProgressWindow(telemetry, owner); Thread thread = StartHiddenLoop(progress);
        bool handleCreated = false; Exception handleError = null;
        try
        {
            Wait(delegate { return (long)Field(progress, "refreshCount") >= 2; }, "Owned progress STA could not build while owner thread was blocked.");
            var dispatcher = (Dispatcher)Field(progress, "dispatcher");
            dispatcher.BeginInvoke(new Action(delegate
            {
                try
                {
                    Window window = (Window)Field(progress, "window"); var interop = new WindowInteropHelper(window);
                    Check(interop.Owner == owner, "Owner HWND was not preserved across STA boundary.");
                    IntPtr handle = interop.EnsureHandle();
                    int style = (int)typeof(ExportProgressWindow).GetMethod("GetWindowLong", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { handle, -16 });
                    Check((style & 0x20000) == 0, "Native caption retained a minimize box.");
                    Check(!window.IsVisible, "Native owner fixture showed a progress window.");
                    handleCreated = true;
                }
                catch (Exception error) { handleError = error; handleCreated = true; }
            }));
            Wait(delegate { return handleCreated; }, "Creating hidden owned HWND blocked on the busy owner thread.");
            if (handleError != null) throw handleError;
            long before = (long)Field(progress, "refreshCount");
            Wait(delegate { return (long)Field(progress, "refreshCount") >= before + 2; }, "Owner blocked independent progress heartbeat.");
            Check(progress.WindowError == null, "Owner setup or native style failed: " + progress.WindowError);
        }
        finally
        {
            ownerRelease.Set(); ownerThread.Join(6000); telemetry.Complete(); progress.Finish(); progress.Release();
            if (thread.IsAlive) { OnSta(progress, delegate(Window window) { window.Close(); }); Check(thread.Join(6000), "Owned terminal window dispatcher did not exit."); }
            ownerReady.Dispose(); ownerRelease.Dispose();
        }
    }
    private static int Main(string[] args)
    {
        Exception failure = null;
        var thread = new Thread(delegate() { try { Run(args[0]); } catch (Exception error) { failure = error; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure != null) { Console.Error.WriteLine(failure); return 1; }
        Console.WriteLine("PASS: " + checks + " off-screen export progress assertions."); return 0;
    }
}
