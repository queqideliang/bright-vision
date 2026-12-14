using System;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BrightVision.Export;

[assembly: AssemblyTitle("BV Revit Exporter")]
[assembly: AssemblyProduct("BRIGHT VISION")]
[assembly: AssemblyCompany("BRIGHT VISION")]
[assembly: AssemblyCopyright("Copyright 2026 BRIGHT VISION")]
[assembly: AssemblyVersion("1.17.0.0")]
[assembly: AssemblyFileVersion("1.17.0.0")]
#if BRIGHT_NET10
[assembly: TargetFramework(".NETCoreApp,Version=v10.0")]
#elif BRIGHT_NET8
[assembly: TargetFramework(".NETCoreApp,Version=v8.0")]
#elif BRIGHT_NET48
[assembly: TargetFramework(".NETFramework,Version=v4.8")]
#else
[assembly: TargetFramework(".NETFramework,Version=v4.5")]
#endif

namespace BrightVision.Revit
{
    public sealed class App : IExternalApplication
    {
        private PluginStartupDiagnostics diagnostics;

        public Result OnStartup(UIControlledApplication application)
        {
            diagnostics = PluginStartupDiagnostics.Begin(application);
            try
            {
                // Keep command and image type resolution inside a separately
                // called method so a failure there still reaches this logger.
                Initialize(application, diagnostics);
                diagnostics.Event("complete", "ok", null);
                if (diagnostics.EntryLocation == "AddIns")
                    Notify("Revit 自定义页签数量已达到上限。\nBV 功能已放在“附加模块 / Add-Ins”页签的 BRIGHT VISION 面板。", diagnostics);
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                string failedStage = diagnostics.Stage;
                diagnostics.Failure(error);
                SafeDetach(application, diagnostics);
                Notify("无法创建插件入口：\n" + error.Message + "\n失败阶段：" + failedStage + "\n" + diagnostics.LogDescription, diagnostics);
                return Result.Failed;
            }
        }

        private static void Initialize(UIControlledApplication application, PluginStartupDiagnostics diagnostics)
        {
                diagnostics.StartStage("attach");
                RevitCivilQuantityReader.Attach(application);
                diagnostics.CompleteStage();
                diagnostics.StartStage("ribbon-tab");
                bool useAddIns = false;
                try { application.CreateRibbonTab("BV"); }
                catch (Autodesk.Revit.Exceptions.ArgumentException)
                {
                    // Both names are fixed and nonempty; the documented
                    // ArgumentException here means the BV tab already exists.
                    diagnostics.Event("ribbon-tab", "ok", "existing-tab");
                }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException error)
                {
                    // Revit documents this exception for the 20-custom-tab
                    // limit. The single-argument API uses the built-in AddIns
                    // tab without depending on a localized tab name.
                    useAddIns = true;
                    diagnostics.EntryLocation = "AddIns";
                    diagnostics.Warning("ribbon-tab", "custom-tab-limit", error);
                }
                diagnostics.CompleteStage();
                diagnostics.StartStage("ribbon-panel");
                RibbonPanel panel = useAddIns ? application.CreateRibbonPanel("BRIGHT VISION") : application.CreateRibbonPanel("BV", "BRIGHT VISION");
                diagnostics.EntryLocation = useAddIns ? "AddIns" : "BV";
                diagnostics.CompleteStage();
                diagnostics.StartStage("button:BrightVision.CivilQuantities");
                PushButtonData quantities = new PushButtonData("BrightVision.CivilQuantities", "基础数量\n墙梁板柱", Assembly.GetExecutingAssembly().Location, typeof(CivilQuantityCommand).FullName);
                quantities.ToolTip = "读取墙、梁、板、柱的原生数量，查看四类总览、按楼层或类型汇总，定位问题并一次导出完整基础数量报告包。尚不包含地区规则或计价。";
                quantities.AvailabilityClassName = typeof(ProjectAvailability).FullName;
                TrySetIcons(quantities, diagnostics, "BrightVision.CivilQuantities");
                panel.AddItem(quantities);
                diagnostics.CompleteStage();
                PushButtonData native = new PushButtonData("BrightVision.NativeTakeoff", "工程量统计\n土建与机电", Assembly.GetExecutingAssembly().Location, typeof(NativeTakeoffCommand).FullName);
                native.ToolTip = "读取 Revit 原生构件工程量，查看汇总、双击定位构件，导出中文或英文 PDF。";
                native.AvailabilityClassName = typeof(ProjectAvailability).FullName;
                TrySetIcons(native, diagnostics, "BrightVision.CivilQuantities");
                panel.AddItem(native);
                diagnostics.StartStage("button:BrightVision.CivilWallJoins");
                PushButtonData joins = new PushButtonData("BrightVision.CivilWallJoins", "墙体交接\n体积核算", Assembly.GetExecutingAssembly().Location, typeof(CivilWallJoinCommand).FullName);
                joins.ToolTip = "完整读取请求墙及范围外邻墙，按明确确认的优先顺序分配重叠体积，逐条扣减并核对组件并集守恒。当前为部分普通直墙的项目约定；未支持形状不出量。";
                joins.AvailabilityClassName = typeof(ProjectAvailability).FullName; TrySetIcons(joins, diagnostics, "BrightVision.CivilWallJoins"); panel.AddItem(joins);
                diagnostics.CompleteStage();
                diagnostics.StartStage("button:BrightVision.CivilWallTrial");
                PushButtonData wall = new PushButtonData("BrightVision.CivilWallTrial", "墙体试算\n与台账", Assembly.GetExecutingAssembly().Location, typeof(CivilWallCommand).FullName);
                wall.ToolTip = "BRIGHT VISION：部分普通直墙的单侧轴向投影面积、体积、洞口并集台账，按计量层／施工段汇总并导出。实体校验通过才出量；不是模板、抹灰或地区清单／定额量。";
                wall.AvailabilityClassName = typeof(ProjectAvailability).FullName; TrySetIcons(wall, diagnostics, "BrightVision.CivilWallTrial"); panel.AddItem(wall);
                diagnostics.CompleteStage();
                diagnostics.StartStage("button:BrightVision.Export");
                PushButtonData button = new PushButtonData("BrightVision.Export", "模型导出\nZIP / SCV", Assembly.GetExecutingAssembly().Location, typeof(ExportCommand).FullName);
                button.ToolTip = "选择三维视图和导出格式，可生成 BV ZIP、双文件或仅 SCV。高级设置可调整网格、属性、贴图、压缩和容量。";
                button.AvailabilityClassName = typeof(ProjectAvailability).FullName;
                TrySetIcons(button, diagnostics, "BrightVision.Export");
                panel.AddItem(button);
                diagnostics.CompleteStage();
                diagnostics.StartStage("button:BrightVision.CheckUpdates");
                PushButtonData updates = new PushButtonData("BrightVision.CheckUpdates", "检查\n更新", Assembly.GetExecutingAssembly().Location, typeof(PluginUpdateCommand).FullName);
                updates.ToolTip = "检查BRIGHT VISION官方插件版本，下载并校验更新。安装时需先保存工程并退出 Revit；不上传模型数据。"; updates.AvailabilityClassName = typeof(PluginSupportAvailability).FullName; TrySetIcons(updates, diagnostics, "BrightVision.CheckUpdates"); panel.AddItem(updates);
                diagnostics.CompleteStage();
                diagnostics.StartStage("button:BrightVision.Help");
                PushButtonData help = new PushButtonData("BrightVision.Help", "功能介绍\n使用指南", Assembly.GetExecutingAssembly().Location, typeof(PluginHelpCommand).FullName);
                help.ToolTip = "离线查看各功能用途、操作顺序、结果口径与入门步骤。"; help.AvailabilityClassName = typeof(PluginSupportAvailability).FullName; TrySetIcons(help, diagnostics, "BrightVision.Help"); panel.AddItem(help);
                diagnostics.CompleteStage();
                diagnostics.StartStage("button:BrightVision.About");
                PushButtonData about = new PushButtonData("BrightVision.About", "关于\nBV", Assembly.GetExecutingAssembly().Location, typeof(AboutCommand).FullName);
                about.ToolTip = "BRIGHT VISION 社区版；版权与 Apache-2.0 开源许可。"; TrySetIcons(about, diagnostics, "BrightVision.About"); panel.AddItem(about);
                diagnostics.CompleteStage();
        }

        private static void TrySetIcons(PushButtonData button, PluginStartupDiagnostics diagnostics, string id)
        {
            try { button.Image = Branding.CommandIcon(id, 16); button.LargeImage = Branding.CommandIcon(id, 32); }
            catch (Exception error) { diagnostics.Warning("icon:" + id, "optional-icon", error); }
        }

        private static bool SafeDetach(UIControlledApplication application, PluginStartupDiagnostics diagnostics)
        {
            diagnostics.StartStage("detach");
            try { RevitCivilQuantityReader.Detach(application); diagnostics.CompleteStage(); return true; }
            catch (Exception error) { diagnostics.Failure(error); return false; }
        }

        private static void Notify(string message, PluginStartupDiagnostics diagnostics)
        {
            try { TaskDialog.Show("BV · BRIGHT VISION", message); }
            catch (Exception error) { diagnostics.Warning("notification", "task-dialog-failed", error); }
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            if (diagnostics == null) diagnostics = PluginStartupDiagnostics.Begin(application);
            diagnostics.StartStage("shutdown");
            bool detached = SafeDetach(application, diagnostics);
            diagnostics.Event("shutdown", detached ? "ok" : "failed", null);
            return detached ? Result.Succeeded : Result.Failed;
        }
    }

    // Revit rejects an empty same-name user manifest. An installer-owned mask
    // can register this inert application to supersede an old machine manifest
    // without loading its exporter or creating another ribbon entry.
    public sealed class LegacyMaskApp : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication application) { return Result.Succeeded; }
        public Result OnShutdown(UIControlledApplication application) { return Result.Succeeded; }
    }

    public sealed class ProjectAvailability : IExternalCommandAvailability
    {
        public bool IsCommandAvailable(UIApplication application, CategorySet categories)
        {
            if (application.ActiveUIDocument == null) return false;
            return !application.ActiveUIDocument.Document.IsFamilyDocument;
        }
    }

    [Transaction(TransactionMode.ReadOnly)]
    public sealed class AboutCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            TaskDialog.Show("BRIGHT VISION", "BV 1.17.0 社区版开发预览\nCopyright 2026 BRIGHT VISION\n\n自有社区源码采用 Apache License 2.0；保留版权、NOTICE 及第三方许可。品牌不代表分支版本获得官方背书。\n\n包含模型导出、原生量核对、工程归属设置和部分普通墙的面积／体积试算、分组与台账。功能介绍和检查更新可直接从 BV 页签打开；尚不是完整地区清单／定额算量产品。\n\n已安装许可文件：" + Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location));
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class ExportCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            IntPtr ownerHandle = CaptureOwner(commandData.Application);
            UIDocument ui = commandData.Application.ActiveUIDocument;
            Document document = ui == null ? null : ui.Document;
            if (document == null || !document.IsValidObject || document.IsFamilyDocument)
            { TaskDialog.Show("BV · BRIGHT VISION", "请打开一个工程模型，再执行导出。"); return Result.Cancelled; }
            string output = null;
            ExportContext context = null;
            ExportTelemetry telemetry = null;
            ExportProgressWindow progress = null;
            ExportCompletionData completion = null;
            bool scvRequested = false;
            bool packageCommitted = false, scvOnly = false;
            string scratchZip = null;
            string scvOutput = null;
            try
            {
                ExportOptions options = ExportOptionsDialog.Show(ui, ownerHandle);
                if (options == null) return Result.Cancelled;
                scvOnly = options.ScvOnly;
                scvRequested = options.ExportScv;
                scvOutput = Path.ChangeExtension(options.OutputPath, ".scv");
                output = options.CreatePackagePath();

                if (scvRequested)
                {
                    // Check installation and output conflicts before the expensive Revit traversal.
                    // The converter repeats output checks at publication to protect against races.
                    ScvConversionRunner.ValidateAvailability();
                    if (File.Exists(scvOutput) || Directory.Exists(scvOutput)) throw new IOException("SCV 目标已存在，请更改模型名称或导出文件夹：" + scvOutput);
                }
                View3D view = SelectedViewResolver.Resolve(document, options.View);
                options.View = view;
                Stopwatch elapsed = Stopwatch.StartNew();
                telemetry = ExportTelemetry.Start(options.OutputPath, options.ModelName,
                    DiagnosticValue(delegate { return view.Name; }), DiagnosticValue(delegate { return document.Application.VersionNumber; }));
                ExportForecastEstimate forecast = options.ForecastEstimate;
                bool forecastAvailable = forecast != null && forecast.IsAvailable;
                telemetry.SetForecast(forecastAvailable, ExportForecast.ProgressText(forecast),
                    forecast == null ? "尚未取得预估数据。" : forecast.BasisText,
                    options.ForecastRequest != null && options.ForecastRequest.CandidateElements >= 0 ? (long?)options.ForecastRequest.CandidateElements : null,
                    forecastAvailable ? (double?)forecast.MinimumSeconds : null,
                    forecastAvailable ? (double?)forecast.MaximumSeconds : null);
                progress = ExportProgressWindow.Start(telemetry, ownerHandle, forecast);
                if (scvOnly) scratchZip = ExportOptions.PrepareStage(output);
                using (PackageWriter package = new PackageWriter(output, options.FastCompression,
                    ExportCapacityPolicy.Create(options.MaximumZipBytes, options.MaximumUncompressedBytes), options.BinaryGeometry, scvOnly && options.StoreTemporaryPackage))
                {
                    context = new ExportContext(document, view, package, options, telemetry, progress);
                    package.ProgressChanged = delegate(string currentStage) { context.ReportProgress(currentStage, true); };
                    context.PrepareInstances();
                    context.ReportProgress("geometry", true);
                    ExportContextGuard guarded = new ExportContextGuard(context);
                    try
                    {
                      using (CustomExporter exporter = new CustomExporter(document, guarded))
                      {
#if !REVIT_2015
                        exporter.IncludeGeometricObjects = options.OptimizeMeshes;
#endif
                        exporter.ShouldStopOnError = true;
#if REVIT_2020_OR_GREATER
                        exporter.Export((View)view);
#else
                        exporter.Export(view);
#endif
                      }
                    }
                    catch { guarded.ThrowIfFailed(); throw; }
                    guarded.ThrowIfFailed();
                    if (!String.IsNullOrEmpty(package.FailureReason)) throw new InvalidDataException(package.FailureReason);
                    if (context.Cancelled) throw new OperationCanceledException();
                    context.WriteAttachments();
                    if (context.IsCanceled()) throw new OperationCanceledException();
                    SourceModelSize sourceSize = ReadSourceSize(document);
                    bool modified = document.IsModified;
                    context.ReportProgress("packaging", true);
                    Dictionary<string, object> manifest = context.Manifest();
                    manifest["exportStatistics"] = ExportStatistics.SourceManifest(sourceSize, modified);
                    package.Complete(manifest);
                    packageCommitted = true;
                    long? zipBytes = ExportStatistics.ReadFileSize(output);
                    completion = new ExportCompletionData { OutputPath = options.OutputPath, ScvOnly = scvOnly, Duration = elapsed.Elapsed, Source = sourceSize, SourceModified = modified, ZipBytes = zipBytes,
                        ScvRequested = scvRequested,
                        Counts = "构件记录：" + package.ComponentCount + "   几何：" + package.GeometryCount + "   三角面（含放置）：" + package.TriangleCount,
                        Details = (scvOnly ? "仅导出 SCV，未交付二维附件或 BV 量算快照。" : context.ContentSummary() + "\n\n" + ExportStatistics.Summary(sourceSize, modified, zipBytes, package.ModelJsonBytes, package.AssetBytes, package.BinaryGeometryBytes))
                            + "\n输入小网格：" + context.InputPolymeshes + "，合并后节点：" + package.NodeCount + "\n" + telemetry.LogDescription
                            + "\n网格顶点：" + context.InputGeometryVertices + " → " + context.OutputGeometryVertices + "（三角形与角点属性保留）"
                            + (package.Warnings.Count > 0 ? "\n导出提示：" + String.Join("；", package.Warnings.ToArray()) : "") };
                }
                // Release ZIP handles before a separate process reads the completed package.
                // Conversion and its progress callbacks use paths and detached values only.
                if (scvRequested)
                {
                    try
                    {
                        TimeSpan stagingTime = elapsed.Elapsed;
                        ReportConversionProgress(telemetry, scvOnly ? "临时数据已就绪，正在转换 SCV" : "准备 SCV 转换（将检查容量）；BV ZIP 已保存");
                        ScvConversionResult converted = ScvConversionRunner.Convert(output, scvOutput,
                            options.ScvOutputLimit, options.ScvMemoryLimit,
                            delegate { return progress.CancellationRequested; },
                            delegate(string stage) { ReportConversionProgress(telemetry, stage); }, options.FastCompression);
                        if (converted == null || String.IsNullOrWhiteSpace(converted.OutputPath) || converted.Bytes <= 0)
                            throw new InvalidDataException("SCV 转换器未返回已保存文件的有效结果。");
                        completion.ScvOutputPath = converted.OutputPath; completion.ScvBytes = converted.Bytes;
                        if (converted.Warnings != null && converted.Warnings.Length > 0)
                            completion.Details += "\n\nSCV 转换提示：" + String.Join("；", converted.Warnings);
                        completion.StageTiming = String.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "模型与打包 {0:0.0} 秒  ·  SCV 转换 {1:0.0} 秒", stagingTime.TotalSeconds, (elapsed.Elapsed - stagingTime).TotalSeconds);
                        if (scvOnly)
                        {
                            string cleanupNote = ExportOptions.ClearStage(ref scratchZip, true);
                            if (cleanupNote != "") completion.StageTiming += cleanupNote;
                        }
                        ReportConversionProgress(telemetry, scvOnly ? "SCV 已保存" : "BV ZIP 与 SCV 均已保存");
                        telemetry.Complete(scvOnly ? "SCV 已保存。" : "BV ZIP 与 SCV 均已保存。");
                    }
                    catch (OperationCanceledException)
                    {
                        if (scvOnly) throw;
                        completion.ScvCancelled = true;
                        telemetry.Partial(null, "SCV 转换已取消。BV ZIP 已保存，可正常打开：" + output + "；已有 SCV 文件保持不变。");
                    }
                    catch (Exception error)
                    {
                        if (scvOnly) throw;
                        completion.ScvError = error.Message;
                        telemetry.Partial(error, "BV ZIP 已保存，可正常打开：" + output + "；SCV 转换未完成，已有 SCV 文件保持不变。");
                    }
                }
                else { context.ReportProgress("complete", true); telemetry.Complete(); }
                elapsed.Stop(); completion.Duration = elapsed.Elapsed; progress.Finish();
                if (telemetry.Latest.Status == "completed" && options.ForecastRequest != null)
                    ExportForecastHistory.RecordSuccess(ExportForecastHistory.DefaultPath, options.ForecastRequest, elapsed.Elapsed.TotalSeconds);
                // UI failure cannot undo either completed file.
                try { ExportCompletionWindow.ShowResult(completion, ownerHandle); }
                catch (Exception error) { TaskDialog.Show("BV · BRIGHT VISION", completion.Headline + (scvOnly ? "" : "\nBV ZIP：" + output)
                    + (completion.ScvSucceeded ? "\nSCV：" + completion.ScvOutputPath : "") + (completion.ScvRequested ? "\n" + completion.ScvStatusText : "")
                    + "\n导出耗时：" + completion.DurationText + "\n完成窗口未能打开。\n" + error.Message); }
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                if (context != null) context.CapturePerformanceForLog();
                if (scvOnly)
                {
                    string cleanup = ExportOptions.ClearStage(ref scratchZip, packageCommitted);
                    if (completion != null && completion.ScvSucceeded)
                    {
                        if (progress != null) progress.Finish();
                        TaskDialog.Show("BV · BRIGHT VISION", "SCV 已保存：" + scvOutput + "\n后续步骤异常：" + error.Message + cleanup);
                        return Result.Succeeded;
                    }
                    bool cancelled = error is OperationCanceledException || (context != null && context.Cancelled);
                    string hint = (cancelled ? "仅 SCV 导出已取消。" : "仅 SCV 导出失败。") + "未交付 BV ZIP，已有目标文件保持不变。" + cleanup;
                    if (telemetry != null) { if (cancelled) telemetry.Cancel(hint); else telemetry.Fail(error, hint); }
                    if (progress != null) progress.Finish();
                    if (!cancelled || cleanup.Length > 0)
                        TaskDialog.Show("BV · BRIGHT VISION", hint + "\n" + error.Message + (telemetry == null ? "" : "\n" + telemetry.LogDescription));
                    if (cancelled) return Result.Cancelled;
                    message = error.Message;
                    return Result.Failed;
                }
                if (packageCommitted)
                {
                    if (telemetry != null) telemetry.Partial(error, "BV ZIP 已保存，可正常打开：" + output + "；后续步骤未正常完成。");
                    if (progress != null) progress.Finish();
                    TaskDialog.Show("BV · BRIGHT VISION", "模型 ZIP 已保存：\n" + output
                        + (scvRequested ? completion != null && completion.ScvSucceeded ? "\nSCV 已保存：" + completion.ScvOutputPath : "\nSCV 未确认完成；已有 SCV 文件保持不变。" : "")
                        + "\n后续步骤未正常完成：" + error.Message);
                    return Result.Succeeded;
                }
                if (error is OperationCanceledException || (context != null && context.Cancelled))
                { if (telemetry != null) telemetry.Cancel("用户取消；已有目标 ZIP 保持不变。"); if (progress != null) progress.Finish(); return Result.Cancelled; }
                if (telemetry != null) telemetry.Fail(error);
                if (progress != null) progress.Finish();
                message = error.Message;
                TaskDialog.Show("BV · BRIGHT VISION", "导出未完成，未替换原有模型包。\n" + error.Message
                    + (telemetry == null ? "" : "\n\n" + telemetry.LogDescription));
                return Result.Failed;
            }
            finally
            {
                if (scratchZip != null) ExportOptions.ClearStage(ref scratchZip, packageCommitted);
                if (telemetry != null) { try { telemetry.Dispose(); } catch (Exception) { } }
                if (progress != null) { try { progress.Release(); } catch (Exception) { } }
            }
        }

        private static void ReportConversionProgress(ExportTelemetry telemetry, string stage)
        {
            ExportProgressSnapshot previous = telemetry.Latest.Progress;
            telemetry.ReportSnapshot(new ExportProgressSnapshot(stage, previous.Components, previous.Nodes, previous.Meshes, previous.Triangles,
                previous.ModelJsonBytes, previous.AssetBytes, previous.ZipBytes, binaryGeometryBytes: previous.BinaryGeometryBytes));
        }

        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr handle);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
        private static IntPtr CaptureOwner(UIApplication application)
        {
            // Capture on the Revit thread before our own windows exist. Only the
            // native handle crosses into the progress STA; no Revit API object does.
            IntPtr handle = IntPtr.Zero;
            try
            {
                PropertyInfo property = typeof(UIApplication).GetProperty("MainWindowHandle", BindingFlags.Public | BindingFlags.Instance);
                if (property != null) handle = (IntPtr)property.GetValue(application, null);
            }
            catch (Exception) { }
            if (handle == IntPtr.Zero) { try { using (Process process = Process.GetCurrentProcess()) handle = process.MainWindowHandle; } catch (Exception) { } }
            try
            {
                uint processId;
                if (handle != IntPtr.Zero && IsWindow(handle) && GetWindowThreadProcessId(handle, out processId) != 0 && processId == (uint)Process.GetCurrentProcess().Id) return handle;
            }
            catch (Exception) { }
            return IntPtr.Zero;
        }

        private static string DiagnosticValue(Func<string> read)
        { try { return read(); } catch (Exception) { return null; } }

        private static SourceModelSize ReadSourceSize(Document document)
        {
            try
            {
                // The 2015 base API metadata lacks this property despite later
                // XML docs labelling it "since 2015". Probe it when available;
                // URI/non-filesystem PathName values are also rejected below.
                PropertyInfo cloud = typeof(Document).GetProperty("IsModelInCloud", BindingFlags.Public | BindingFlags.Instance);
                bool isCloud = cloud != null && (bool)cloud.GetValue(document, null);
                return ExportStatistics.ReadSavedRvt(document.PathName, isCloud);
            }
            catch { return new SourceModelSize("unavailable", null); }
        }

    }

    internal sealed class ExportContext : IExportContext
    {
        private const double Metres = 0.3048;
        private readonly Document root;
        private readonly View3D view;
        private readonly PackageWriter writer;
        private readonly ExportOptions options;
        private readonly ExportAttachments attachments;
        private readonly ExportTelemetry telemetry;
        private readonly ExportProgressWindow progress;
        private long nextProgressTick;
        private string stage = "starting";
        private readonly GeometryBatchBuffer geometryBatch;
        private readonly RevitMeshStream meshStream;
        private readonly InstanceGeometryCache instanceGeometry = new InstanceGeometryCache();
        private InstanceReusePlan instancePlan;
        private long preparationMilliseconds, replayedTriangles, replayedNodes, instanceVerificationFailures;
        private long preparedTriangles = -1, preparedRawTriangles, preparedElements, preparedPolymeshes;
        private readonly Stack<InstanceFrame> instanceFrames = new Stack<InstanceFrame>();
        private Transform instanceRelative = Transform.Identity;
        private readonly HashSet<DocumentCacheKey> capturedPlacements = new HashSet<DocumentCacheKey>();
        private readonly HashSet<string> texturedMaterials = new HashSet<string>(StringComparer.Ordinal);
        private readonly MaterialCache materialCache = new MaterialCache();
        private readonly RevitParameterDisplayCache parameterDisplays = new RevitParameterDisplayCache();
        private readonly ParameterSharedDictionary parameterDictionary = new ParameterSharedDictionary();
        private readonly uint hostProcessId;
        private ElementFrame geometryOwner;
        private long inputPolymeshes;
        private Document document;
        private Transform transform = Transform.Identity;
        private Transform matrixSource;
        private double[] matrixValues;
        private long matrixRequests, matrixConversions;
        // A Level belongs to its document, independent of family geometry.
        private Transform documentTransform = Transform.Identity;
        private string linkScope = "root";
        private readonly Stack<Transform> transforms = new Stack<Transform>();
        private readonly Stack<LinkFrame> links = new Stack<LinkFrame>();
        private readonly Stack<ElementFrame> elements = new Stack<ElementFrame>();
        private readonly Dictionary<DocumentCacheKey, string> propertyCache = new Dictionary<DocumentCacheKey, string>();
        // 旧缓存保留每个构件的名称/值 Dictionary；现在仅保留引用全局字典的紧凑 int 行。
        private readonly Dictionary<DocumentCacheKey, int[]> instanceSnapshots = new Dictionary<DocumentCacheKey, int[]>();
        private readonly Queue<KeyValuePair<DocumentCacheKey, int>> snapshotOrder = new Queue<KeyValuePair<DocumentCacheKey, int>>();
        private int snapshotBytes;
        private long snapshotReads;
        private long parameterCaptureCalls, parameterCaptureTicks, parameterSharedIndexTicks, supplementedParameterValues, supplementedMepOffsets, stabilizedParameterValues, cancellationPollCalls, cancellationSampleCalls, cancellationSampleTicks;
        private long materialResolveCalls, materialResolveTicks;
        private long quantityCapturedMetrics, quantityFallbackMetrics;
        private readonly RevitQuantityReader.Diagnostics quantityDiagnostics = new RevitQuantityReader.Diagnostics();
        // NOTE: A1 性能第二步诊断。顶层回调互不嵌套，可求和得到托管回调总耗时；
        // 子阶段位于对应顶层回调内部，仅在各自父区间内分解，不与父区间重复相加。
        private long cbElementBeginCalls, cbElementBeginTicks, cbElementEndCalls, cbElementEndTicks;
        private long cbInstanceBeginCalls, cbInstanceBeginTicks, cbInstanceEndCalls, cbInstanceEndTicks;
        private long cbLinkBeginCalls, cbLinkBeginTicks, cbLinkEndCalls, cbLinkEndTicks;
        private long cbFaceBeginCalls, cbFaceBeginTicks, cbFaceEndCalls, cbFaceEndTicks;
        private long cbMaterialCalls, cbMaterialTicks, cbPolymeshCalls, cbPolymeshTicks, cbFinishTicks;
        private long cbStartCalls, cbStartTicks, cbFinishCalls, cbViewBeginCalls, cbViewBeginTicks, cbViewEndCalls, cbViewEndTicks;
        private long cbLightCalls, cbLightTicks, cbRpcCalls, cbRpcTicks;
        private long elemBeginFlushTicks, elemMetaTicks, elemInstanceParamTicks, elemSharedTypeFamilyTicks;
        private long elemEndFlushTicks, elemQuantityTicks, elemAddComponentTicks, elemRecordAttachmentTicks;
        private long appendNativeCalls, appendNativeTicks, appendNativeArraysNormalsTicks, appendNativeCornerBatchTicks;
        private long appendNativeArrayReadTicks, appendNativeSetupTicks, appendNativeNormalTicks;
        private long appendMeshCalls, appendMeshTicks, writeBatchCalls, writeBatchTicks;
        private Dictionary<string, object> preparationMeshPerformance;
        private readonly Dictionary<DocumentCacheKey, TypeRecord> typeCache = new Dictionary<DocumentCacheKey, TypeRecord>();
        private readonly Dictionary<DocumentCacheKey, Level> levelCache = new Dictionary<DocumentCacheKey, Level>();
        private readonly Dictionary<string, int> occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly DocumentIdentityRegistry documentIdentities = new DocumentIdentityRegistry();
        private string material = "default";
        private bool completeLinks = true;
        private bool rpcSkipped;
        internal bool Cancelled { get; private set; }
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        internal ExportContext(Document document, View3D view, PackageWriter writer, ExportOptions options,
            ExportTelemetry telemetry = null, ExportProgressWindow progress = null)
        {
            RevitParameterReader.Timings.Reset();
            root = this.document = document; this.view = view; this.writer = writer; this.options = options;
            using (Process hostProcess = Process.GetCurrentProcess()) hostProcessId = (uint)hostProcess.Id;
            this.telemetry = telemetry; this.progress = progress;
            geometryBatch = new GeometryBatchBuffer(20000, Metres, WriteGeometryBatch);
            meshStream = new RevitMeshStream(options.OptimizeMeshes, options.TessellationLevel,
                delegate { return material; }, delegate(string id) { return texturedMaterials.Contains(id); }, AppendMesh,
                delegate(PolymeshTopology mesh) { InvalidateInstanceCapture(); AppendNativeMesh(mesh); }, FaceCacheIdentity, !options.ReuseInstances);
            attachments = new ExportAttachments(writer, options, IsCanceled);
            CaptureDocumentOnce(document, linkScope, documentTransform);
            foreach (Element element in new FilteredElementCollector(document).OfClass(typeof(RevitLinkInstance)))
                if (((RevitLinkInstance)element).GetLinkDocument() == null) completeLinks = false;
            if (!completeLinks) writer.Warnings.Add("存在未加载的链接模型，未包含其几何");
        }

        private string FaceCacheIdentity(Face face)
        { return FaceCacheIdentity(document, face); }
        private string FaceCacheIdentity(Document owner, Face face)
        {
            if (owner == null || face == null) return null;
            Reference reference = face.Reference;
            if (reference == null) return null;
            string stable = reference.ConvertToStableRepresentation(owner);
            if (String.IsNullOrEmpty(stable)) return null;
            // Full reference: do not remove instance prefixes or substitute a
            // FamilySymbol/TypeId. DocumentScope disambiguates opened documents.
            return DocumentScope(owner) + "|" + view.UniqueId + "|" + stable;
        }

        private void CaptureDocumentOnce(Document doc, string placement, Transform placementTransform)
        {
            if (capturedPlacements.Add(new DocumentCacheKey(doc, placement)))
                attachments.CaptureDocument(doc, DocumentScope(doc), placement, placementTransform);
        }
        internal void PrepareInstances()
        {
            if (!options.ReuseInstances) return;
            Stopwatch watch = Stopwatch.StartNew();
            using (RevitInstancePlanner planner = new RevitInstancePlanner(root, view, options, ResolveMaterial,
                delegate(string id) { return texturedMaterials.Contains(id); }, CaptureDocumentOnce, IsCanceled,
                delegate(RevitInstancePlanner scan)
                {
                    ReportProgress("分析重复实例：构件 " + scan.ElementsSeen + "，网格 " + scan.PolymeshesSeen, true);
                }, FaceCacheIdentity))
            {
                ExportContextGuard guarded = new ExportContextGuard(planner);
                try
                {
                    using (CustomExporter exporter = new CustomExporter(root, guarded))
                    {
#if !REVIT_2015
                        exporter.IncludeGeometricObjects = options.OptimizeMeshes;
#endif
                        exporter.ShouldStopOnError = true;
#if REVIT_2020_OR_GREATER
                        exporter.Export((View)view);
#else
                        exporter.Export(view);
#endif
                    }
                }
                catch { guarded.ThrowIfFailed(); throw; }
                finally { try { preparationMeshPerformance = planner.MeshPerformanceFields(); } catch (Exception) { } }
                guarded.ThrowIfFailed();
                if (IsCanceled()) throw new OperationCanceledException();
                instancePlan = planner.Plan;
                preparedTriangles = planner.OutputTriangles; preparedRawTriangles = planner.RawTriangles;
                preparedElements = planner.ElementsSeen; preparedPolymeshes = planner.PolymeshesSeen;
            }
            watch.Stop(); preparationMilliseconds = watch.ElapsedMilliseconds;
        }

        internal Dictionary<string, object> Manifest()
        {
            Dictionary<string, object> performance = PerformanceFields();
            if (telemetry != null) telemetry.SetPerformanceTimings(performance);
            var manifest = PackageWriter.Fields("schema", "Bright.Vision.Model/1", "product", "BRIGHT VISION", "publisher", "BRIGHT VISION", "exporterVersion", "1.17.0",
                "revitVersion", root.Application.VersionNumber, "revitBuild", root.Application.VersionBuild,
                "modelName", options.ModelName, "sourceDocument", root.Title, "documentScope", DocumentScope(root), "viewUniqueId", view.UniqueId,
                "documentIdentity", documentIdentities.ToManifest(),
                "viewName", view.Name, "scope", "visible-selected-3d-view", "linkedModels", completeLinks,
                "rpcGeometry", !rpcSkipped, "matrixLayout", "column-major", "coordinates", "Revit internal axes; metres; node local-anchor transforms",
                "exportMethod", "CustomExporter/IExportContext", "independentExporter", true,
                "exportOptions", attachments.OptionManifest(), "exportContent", attachments.CountManifest(),
                "propertyProfile", options.FullEngineeringProperties ? "full" : "visible",
                "instanceParameterReads", snapshotReads, "cachedInstanceSnapshots", instanceSnapshots.Count,
                "snapshotCacheEstimatedBytes", snapshotBytes,
                "parameterEncoding", ParameterSharedDictionary.Encoding, "parameterDictionary", parameterDictionary.Statistics(),
                "materialCache", PackageWriter.Fields("scope", "final-rgb-exact-opacity-and-resolved-texture-paths", "hits", materialCache.Hits,
                    "misses", materialCache.Misses, "entries", materialCache.Count, "budgetRejections", 0),
                "performanceTimings", performance,
                "meshOptimization", PackageWriter.Fields("enabled", options.OptimizeMeshes,
                    "method", "single-pass Revit Face.Triangulate with bounded native-face result cache; textured or unsupported faces retain original polymesh",
                    "rawTrianglesVisitedInWritingPass", meshStream.RawTriangles, "outputTrianglesInWritingPass", meshStream.OutputTriangles,
                    "optimizedFacesInWritingPass", meshStream.OptimizedFaces, "fallbackFacesInWritingPass", meshStream.FallbackFaces,
                    "maximumBufferedRawFaceBytes", meshStream.MaxBufferedBytes, "nativeQuantityParametersChanged", false),
                "instanceReuse", PackageWriter.Fields("enabled", options.ReuseInstances,
                    "method", "Actual mesh/material/normal/UV/nested-transform signature preparation, first-writer verification, then instance Skip",
                    "preparationMilliseconds", preparationMilliseconds, "preparedElements", preparedElements,
                    "preparedPolymeshes", preparedPolymeshes, "preparedRawTriangles", preparedRawTriangles,
                    "preparedOutputTriangles", preparedTriangles < 0 ? null : (object)preparedTriangles,
                    "planEntries", instancePlan == null ? 0 : instancePlan.Count, "planRetainedBytes", instancePlan == null ? 0L : instancePlan.RetainedBytes,
                    "planBudgetRejections", instancePlan == null ? 0L : instancePlan.RejectedBudget,
                    "planAmbiguityRejections", instancePlan == null ? 0L : instancePlan.RejectedAmbiguous,
                    "cacheHits", instanceGeometry.Hits, "cacheMisses", instanceGeometry.Misses,
                    "cacheRetainedBytes", instanceGeometry.RetainedBytes, "cacheEvictions", instanceGeometry.Evictions,
                    "cacheRejectedEntries", instanceGeometry.RejectedEntries, "verificationFailures", instanceVerificationFailures,
                    "replayedNodes", replayedNodes, "replayedTriangles", replayedTriangles),
                "geometryBatching", PackageWriter.Fields("inputPolymeshes", InputPolymeshes, "emittedBatches", GeometryBatches,
                    "acceptedTriangles", BatchedTriangles, "maximumPendingBytes", GeometryBufferBytes, "maxTrianglesPerBatch", 20000,
                    "computedBatches", geometryBatch.EmittedBatches, "computedTriangles", geometryBatch.AcceptedTriangles,
                    "replayedBatches", replayedNodes, "replayedTriangles", replayedTriangles,
                    "inputCornerVertices", InputGeometryVertices, "storedBatchVertices", OutputGeometryVertices,
                    "vertexWeldMilliseconds", VertexWeldMilliseconds, "bitExactVertexWelding", true),
                "tessellationLevel", options.TessellationLevel.HasValue ? (object)options.TessellationLevel.Value : "revit-default");
            if (options.FullEngineeringProperties)
                manifest.Add("quantitySnapshot", PackageWriter.Fields("schemaVersion", 1, "source", "revit-parameters", "scope", "exported-components", "units", "SI"));
            return manifest;
        }

        private static double TickMs(long ticks) { return ticks * 1000.0 / Stopwatch.Frequency; }
        private Dictionary<string, object> PerformanceFields()
        {
            double sampledMilliseconds = cancellationSampleTicks * 1000.0 / Stopwatch.Frequency;
            long totalCallbackTicks = cbElementBeginTicks + cbElementEndTicks + cbInstanceBeginTicks + cbInstanceEndTicks
                + cbLinkBeginTicks + cbLinkEndTicks + cbFaceBeginTicks + cbFaceEndTicks + cbMaterialTicks + cbPolymeshTicks + cbFinishTicks
                + cbStartTicks + cbViewBeginTicks + cbViewEndTicks + cbLightTicks + cbRpcTicks;
            return PackageWriter.Fields("schemaVersion", 1,
                "placementMatrix", PackageWriter.Fields("requests", matrixRequests, "nativeConversions", matrixConversions,
                    "reuseHits", matrixRequests - matrixConversions, "scope", "Current placement only; native transform is replaced at instance/link boundaries"),
                "writingMesh", meshStream.PerformanceFields(), "preparationMesh", preparationMeshPerformance,
                "parameterCapture", PackageWriter.Fields("calls", parameterCaptureCalls,
                    "milliseconds", parameterCaptureTicks * 1000.0 / Stopwatch.Frequency,
                    "sharedIndexAllocationMilliseconds", TickMs(parameterSharedIndexTicks),
                    "readerBreakdown", RevitParameterReader.Timings.Fields(),
                    "supplementedBuiltInValues", supplementedParameterValues, "supplementedMepOffsets", supplementedMepOffsets,
                    "recoveredAfterEnumeration", stabilizedParameterValues,
                    "scope", "ExportContext CaptureRecords plus shared-index allocation: instance and shared family/type snapshots; excludes independent attachment parameter reads"),
                "parameterDisplayCache", PackageWriter.Fields("hits", parameterDisplays.Hits, "misses", parameterDisplays.Misses,
                    "bypasses", parameterDisplays.Bypasses, "formatCalls", parameterDisplays.FormatCalls,
                    "entries", parameterDisplays.EntryCount, "retainedBytes", parameterDisplays.RetainedBytes,
                    "rejectedEntries", parameterDisplays.RejectedEntries, "evictions", parameterDisplays.Evictions,
                    "admissionPolicy", "bounded LRU; assignment and per-element override guards on every lookup",
                    "overrideQueries", parameterDisplays.FormatOptionQueries,
                    "overrideQueryFailures", parameterDisplays.FormatOptionQueryFailures,
                    "hasValueMilliseconds", parameterDisplays.HasValueMilliseconds,
                    "overrideQueryMilliseconds", parameterDisplays.OverrideQueryMilliseconds,
                    "formatCallMilliseconds", parameterDisplays.FormatCallMilliseconds,
                    "scope", "Per-export default document-unit double formatting; actual document/type/parameter/name/raw bits; element formatting overrides always bypass"),
                "materialResolve", PackageWriter.Fields("calls", materialResolveCalls,
                    "milliseconds", materialResolveTicks * 1000.0 / Stopwatch.Frequency,
                    "scope", "ResolveMaterial across preparation and writing: native values, format/JSON/hash, optional texture handling and writer material registration"),
                "callbackBreakdown", PackageWriter.Fields(
                    "totalManagedCallbacksMilliseconds", TickMs(totalCallbackTicks),
                    "startCalls", cbStartCalls, "startMilliseconds", TickMs(cbStartTicks),
                    "onViewBeginCalls", cbViewBeginCalls, "onViewBeginMilliseconds", TickMs(cbViewBeginTicks),
                    "onViewEndCalls", cbViewEndCalls, "onViewEndMilliseconds", TickMs(cbViewEndTicks),
                    "onElementBeginCalls", cbElementBeginCalls, "onElementBeginMilliseconds", TickMs(cbElementBeginTicks),
                    "onElementEndCalls", cbElementEndCalls, "onElementEndMilliseconds", TickMs(cbElementEndTicks),
                    "onInstanceBeginCalls", cbInstanceBeginCalls, "onInstanceBeginMilliseconds", TickMs(cbInstanceBeginTicks),
                    "onInstanceEndCalls", cbInstanceEndCalls, "onInstanceEndMilliseconds", TickMs(cbInstanceEndTicks),
                    "onLinkBeginCalls", cbLinkBeginCalls, "onLinkBeginMilliseconds", TickMs(cbLinkBeginTicks),
                    "onLinkEndCalls", cbLinkEndCalls, "onLinkEndMilliseconds", TickMs(cbLinkEndTicks),
                    "onFaceBeginCalls", cbFaceBeginCalls, "onFaceBeginMilliseconds", TickMs(cbFaceBeginTicks),
                    "onFaceEndCalls", cbFaceEndCalls, "onFaceEndMilliseconds", TickMs(cbFaceEndTicks),
                    "onMaterialCalls", cbMaterialCalls, "onMaterialMilliseconds", TickMs(cbMaterialTicks),
                    "onPolymeshCalls", cbPolymeshCalls, "onPolymeshMilliseconds", TickMs(cbPolymeshTicks),
                    "onLightCalls", cbLightCalls, "onLightMilliseconds", TickMs(cbLightTicks),
                    "onRpcCalls", cbRpcCalls, "onRpcMilliseconds", TickMs(cbRpcTicks),
                    "finishCalls", cbFinishCalls, "finishMilliseconds", TickMs(cbFinishTicks),
                    "elementSubsets", PackageWriter.Fields(
                        "beginFlushMilliseconds", TickMs(elemBeginFlushTicks),
                        "lookupAndMetadataMilliseconds", TickMs(elemMetaTicks),
                        "instanceParametersAndRecordMilliseconds", TickMs(elemInstanceParamTicks),
                        "sharedTypeFamilyAndLevelMilliseconds", TickMs(elemSharedTypeFamilyTicks),
                        "endFlushMilliseconds", TickMs(elemEndFlushTicks),
                        "quantitySnapshotMilliseconds", TickMs(elemQuantityTicks),
                        "addComponentMilliseconds", TickMs(elemAddComponentTicks),
                        "recordAttachmentMilliseconds", TickMs(elemRecordAttachmentTicks)),
                    "geometrySubsets", PackageWriter.Fields(
                        "appendNativeMeshCalls", appendNativeCalls, "appendNativeMeshMilliseconds", TickMs(appendNativeTicks),
                        "appendNativeArraysAndNormalsMilliseconds", TickMs(appendNativeArraysNormalsTicks),
                        "appendNativeArrayReadMilliseconds", TickMs(appendNativeArrayReadTicks),
                        "appendNativeSetupMilliseconds", TickMs(appendNativeSetupTicks),
                        "appendNativeNormalPreparationMilliseconds", TickMs(appendNativeNormalTicks),
                        "appendNativeCornerAndBatchMilliseconds", TickMs(appendNativeCornerBatchTicks),
                        "appendMeshCalls", appendMeshCalls, "appendMeshMilliseconds", TickMs(appendMeshTicks),
                        "writeGeometryBatchCalls", writeBatchCalls, "writeGeometryBatchMilliseconds", TickMs(writeBatchTicks)),
                    "scope", "Top-level callback bodies are mutually exclusive in writingPass. IsCanceled is sampled separately and can run inside these bodies; do not add it. Element/geometry subsets and parameter/material/mesh/writer timings are nested; do not add them to callback totals. Unmeasured writingPass time includes host work, guard/polling outside callback bodies and instrumentation; it is not a measurement of native tessellation alone."),
                "quantitySnapshotReuse", PackageWriter.Fields("reusedMetrics", quantityCapturedMetrics, "nativeFallbackMetrics", quantityFallbackMetrics,
                    "scope", "Same live element only; unique parameter ID confirmed by InternalDefinition.BuiltInParameter, raw double and assignment state already observed by the formatter. Aliases/unconfirmed/unknown states use original native reads; no enumeration or formatting calls removed."),
                "quantitySnapshotDiagnostics", quantityDiagnostics.Statistics(),
                "cancellationPolling", PackageWriter.Fields("calls", cancellationPollCalls, "sampleEveryCalls", 256,
                    "sampledCalls", cancellationSampleCalls, "sampledMilliseconds", sampledMilliseconds,
                    "estimatedTotalMilliseconds", cancellationSampleCalls == 0 ? null : (object)(sampledMilliseconds * cancellationPollCalls / cancellationSampleCalls),
                    "scope", "Every 256th full IsCanceled call, including foreground/key lookup and progress reporting. Estimate is periodic sampling, not an exact total or confidence bound; no sampling result changes cancellation behavior."),
                "timingScope", "Overlapping wall-clock subsets; not additive to export/preparation totals. GetTimestamp instrumentation overhead is included; no per-face telemetry object or file write.");
        }
        internal void CapturePerformanceForLog()
        {
            if (telemetry == null) return;
            try { telemetry.SetPerformanceTimings(PerformanceFields()); } catch (Exception) { }
        }

        internal void WriteAttachments()
        {
            ReportProgress("attachments", true); attachments.Write(root);
            // 全部 Element/类型/族属性分配完索引后，只写一次共享定义和值表。
            parameterDictionary.Write(writer, delegate
            {
                if (IsCanceled()) throw new OperationCanceledException();
                ReportProgress("packaging-metadata", true);
            });
        }
        internal string ContentSummary() { return attachments.Summary(); }

        internal void ReportProgress(string currentStage, bool force)
        {
            stage = currentStage;
            if (telemetry == null) return;
            long now = Stopwatch.GetTimestamp();
            if (!force && now < nextProgressTick) return;
            nextProgressTick = now + Stopwatch.Frequency;
            try
            {
                ElementFrame frame = elements.Count == 0 ? null : elements.Peek();
                Element element = frame == null ? null : frame.Element;
                string elementId = null, uniqueId = null, name = null;
                // These fields serve diagnostics only. A stale native handle or
                // an unavailable display name must not invalidate model export.
                if (element != null)
                {
                    try { elementId = IdString(element.Id); } catch (Exception) { }
                    try { uniqueId = element.UniqueId; } catch (Exception) { }
                    try { name = element.Name; } catch (Exception) { }
                }
                telemetry.ReportSnapshot(new ExportProgressSnapshot(stage, writer.ComponentCount, writer.NodeCount, writer.GeometryCount,
                    BatchedTriangles, writer.WrittenJsonBytes, writer.AssetBytes, writer.CurrentZipBytes,
                    frame == null ? null : frame.Scope, linkScope, elementId, uniqueId, name, frame == null ? null : frame.Category, writer.BinaryGeometryBytes));
            }
            catch (Exception) { } // Logging is observational, never a model write dependency.
        }

        public bool Start()
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbStartCalls++;
            try { return true; }
            finally { cbStartTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }
        public void Finish()
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbFinishCalls++;
            try
            {
                if (!Cancelled && String.IsNullOrEmpty(writer.FailureReason))
                {
                    meshStream.Flush(); FlushGeometry();
                    if (elements.Count != 0 || links.Count != 0 || transforms.Count != 0 || instanceFrames.Count != 0)
                        throw new InvalidDataException("Unbalanced export callbacks at completion.");
                    if (preparedTriangles >= 0 && preparedTriangles != writer.TriangleCount)
                        throw new InvalidDataException("实例分析与最终写出的三角形总数不一致；已拒绝提交不完整模型包。");
                }
            }
            finally { cbFinishTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }
        public bool IsCanceled()
        {
            bool sampled = (++cancellationPollCalls & 255) == 0;
            long started = sampled ? Stopwatch.GetTimestamp() : 0;
            try
            {
                bool escape = false;
                try { uint foreground; GetWindowThreadProcessId(GetForegroundWindow(), out foreground); escape = foreground == hostProcessId && (GetAsyncKeyState(0x1b) & 0x8000) != 0; }
                catch (Exception) { }
                Cancelled |= (progress != null && progress.CancellationRequested) || escape;
                ReportProgress(stage, false);
                return Cancelled;
            }
            finally { if (sampled) { cancellationSampleCalls++; cancellationSampleTicks += Stopwatch.GetTimestamp() - started; } }
        }
        public RenderNodeAction OnViewBegin(ViewNode node)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbViewBeginCalls++;
            try
            {
                if (options.TessellationLevel.HasValue) node.LevelOfDetail = options.TessellationLevel.Value;
                return RenderNodeAction.Proceed;
            }
            finally { cbViewBeginTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }
        public void OnViewEnd(ElementId id)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbViewEndCalls++;
            try { }
            finally { cbViewEndTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }
        public RenderNodeAction OnFaceBegin(FaceNode node)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbFaceBeginCalls++;
            try { EnsureNotReplayed(); meshStream.OnFaceBegin(node); return RenderNodeAction.Proceed; }
            finally { cbFaceBeginTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }
        public void OnFaceEnd(FaceNode node)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbFaceEndCalls++;
            try { EnsureNotReplayed(); meshStream.OnFaceEnd(node); }
            finally { cbFaceEndTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }
        public void OnLight(LightNode node)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbLightCalls++;
            try { EnsureNotReplayed(); InvalidateInstanceCapture(); }
            finally { cbLightTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }
#if REVIT_2015 || REVIT_2016
        public void OnDaylightPortal(DaylightPortalNode node) { }
#endif
        public void OnRPC(RPCNode node)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbRpcCalls++;
            try
            {
                InvalidateInstanceCapture();
                if (elements.Count > 0 && elements.Peek().Skipped) return;
                if (!rpcSkipped) writer.Warnings.Add("RPC 内容未转为三角网格");
                rpcSkipped = true;
            }
            finally { cbRpcTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }

        public RenderNodeAction OnElementBegin(ElementId id)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbElementBeginCalls++;
            try
            {
                long step = Stopwatch.GetTimestamp();
                // A nested element must not retain a second mesh accumulator or
                // attach a parent's pending faces to the child.
                meshStream.Flush(); InvalidateInstanceCapture(); FlushGeometry();
                elemBeginFlushTicks += Stopwatch.GetTimestamp() - step;
                step = Stopwatch.GetTimestamp();
                Element element = document == null ? null : document.GetElement(id);
                bool parentSkipped = elements.Count > 0 && elements.Peek().Skipped;
                ElementFrame frame = new ElementFrame { Skipped = parentSkipped }; elements.Push(frame);
                if (element == null) { elemMetaTicks += Stopwatch.GetTimestamp() - step; return RenderNodeAction.Proceed; }
                // Keep begin/end pairing even on hosts whose Skip handling differs.
                // Omit all records and nested geometry in an unchecked CAD branch.
                if (parentSkipped || (element is ImportInstance && !options.IncludeCadLinks)) { frame.Skipped = true; elemMetaTicks += Stopwatch.GetTimestamp() - step; return RenderNodeAction.Proceed; }
                frame.Element = element;
                frame.Document = document;
                string scope = DocumentScope(document);
                string seed = "e-" + PackageWriter.Hash(scope + "|" + linkScope + "|" + element.UniqueId).Substring(0, 32);
                int count; occurrences.TryGetValue(seed, out count); occurrences[seed] = count + 1;
                frame.Id = count == 0 ? seed : seed + "-" + count;
                frame.SourceOccurrence = count;
                frame.Scope = scope;
                frame.LinkScope = linkScope;
                frame.Category = element.Category == null ? "未分类" : element.Category.Name;
                frame.Nodes = new List<object>();
                ReportProgress("geometry", false);
                DocumentCacheKey typeKey = new DocumentCacheKey(document, IdString(element.GetTypeId()));
                TypeRecord typeRecord;
                if (!typeCache.TryGetValue(typeKey, out typeRecord))
                {
                    Element type = document.GetElement(element.GetTypeId());
                    FamilySymbol symbol = type as FamilySymbol;
                    typeRecord = new TypeRecord { Element = type, Family = symbol == null ? null : symbol.Family,
                        Name = type == null ? "" : type.Name, FamilyName = symbol != null && symbol.Family != null ? symbol.Family.Name : StringProperty(type, "FamilyName") };
                    typeCache.Add(typeKey, typeRecord);
                }
                frame.TypeName = typeRecord.Name;
                frame.FamilyName = typeRecord.FamilyName;
                frame.InstanceProperties = "p-" + frame.Id;
                elemMetaTicks += Stopwatch.GetTimestamp() - step;

                step = Stopwatch.GetTimestamp();
                DocumentCacheKey snapshotKey = new DocumentCacheKey(document, element.UniqueId);
                int[] snapshot;
                if (!instanceSnapshots.TryGetValue(snapshotKey, out snapshot))
                {
                    if (options.FullEngineeringProperties)
                        frame.QuantityValues = new RevitQuantityReader.CapturedValues(element);
                    snapshot = Parameters(element, frame.QuantityValues); snapshotReads++;
                    int cost = checked(snapshot.Length * sizeof(int) + 32);
                    // 缓存只保存索引数组。按实际数组字节估计限制保留量，不持有 Parameter/Element 包装对象。
                    if (cost <= 65536)
                    {
                        while (snapshotOrder.Count > 0 && (instanceSnapshots.Count >= 256 || snapshotBytes + cost > 4 * 1024 * 1024))
                        {
                            KeyValuePair<DocumentCacheKey, int> old = snapshotOrder.Dequeue();
                            instanceSnapshots.Remove(old.Key); snapshotBytes -= old.Value;
                        }
                        instanceSnapshots.Add(snapshotKey, snapshot); snapshotOrder.Enqueue(new KeyValuePair<DocumentCacheKey, int>(snapshotKey, cost)); snapshotBytes += cost;
                    }
                }
                // 来源字段同样进入字符串共享表；同一链接文档多次放置仅改变来源索引，不复制参数文本。
                writer.AddProperties(frame.InstanceProperties,
                    parameterDictionary.Record(snapshot, element.UniqueId, IdString(element.Id), scope, linkScope));
                elemInstanceParamTicks += Stopwatch.GetTimestamp() - step;

                step = Stopwatch.GetTimestamp();
                frame.TypeProperties = SharedProperties(document, typeRecord.Element, scope, "type");
                frame.FamilyProperties = SharedProperties(document, typeRecord.Family, scope, "family");
                DocumentCacheKey levelKey = new DocumentCacheKey(document, IdString(element.LevelId));
                Level level;
                if (!levelCache.TryGetValue(levelKey, out level)) { level = document.GetElement(element.LevelId) as Level; levelCache.Add(levelKey, level); }
                frame.Level = level == null ? "未指定楼层" : level.Name;
                if (!document.Equals(root)) frame.Level = document.Title + " · " + frame.Level;
                frame.Elevation = level == null ? (double?)null : PackageWriter.HorizontalLevelElevation(Matrix(documentTransform), level.Elevation * Metres);
                elemSharedTypeFamilyTicks += Stopwatch.GetTimestamp() - step;
                return RenderNodeAction.Proceed;
            }
            finally { cbElementBeginTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }

        public void OnElementEnd(ElementId id)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbElementEndCalls++;
            try
            {
                EnsureNotReplayed();
                if (elements.Count == 0) throw new InvalidDataException("Unbalanced element callbacks.");
                long step = Stopwatch.GetTimestamp();
                meshStream.Flush(); FlushGeometry();
                elemEndFlushTicks += Stopwatch.GetTimestamp() - step;
                ElementFrame frame = elements.Pop();
                if (frame.Element == null || frame.Skipped) return;
                Dictionary<string, object> quantitySnapshot = null;
                if (options.FullEngineeringProperties)
                {
                    step = Stopwatch.GetTimestamp();
                    quantitySnapshot = RevitQuantityReader.Capture(frame.Element, IdString(frame.Element.Id), frame.Scope, frame.LinkScope, frame.QuantityValues, quantityDiagnostics);
                    int reusedMetrics = frame.QuantityValues == null ? 0 : frame.QuantityValues.ReusedMetrics;
                    quantityCapturedMetrics += reusedMetrics; quantityFallbackMetrics += 3 - reusedMetrics;
                    elemQuantityTicks += Stopwatch.GetTimestamp() - step;
                }
                step = Stopwatch.GetTimestamp();
                var component = PackageWriter.Fields("Id", frame.Id, "name", frame.Element.Name, "type", frame.Category,
                    "BuildInCategory", frame.Element.Category == null ? "" : IdString(frame.Element.Category.Id),
                    "familyName", frame.FamilyName, "familySymbol", frame.TypeName, "matrix", PackageWriter.Identity(), "Nodes", frame.Nodes,
                    "Property", frame.InstanceProperties, "SymbolProperty", frame.TypeProperties, "FamilyProperty", frame.FamilyProperties);
                if (quantitySnapshot != null) component.Add("QuantitySnapshot", quantitySnapshot);
                writer.AddComponent(component, frame.Level, frame.Elevation, frame.Category);
                elemAddComponentTicks += Stopwatch.GetTimestamp() - step;
                step = Stopwatch.GetTimestamp();
                attachments.RecordElement(frame.Document, frame.Element, frame.Id, frame.Scope, frame.LinkScope);
                elemRecordAttachmentTicks += Stopwatch.GetTimestamp() - step;
            }
            finally { cbElementEndTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }

        public RenderNodeAction OnInstanceBegin(InstanceNode node)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbInstanceBeginCalls++;
            try
            {
                EnsureNotReplayed();
                meshStream.Flush(); FlushGeometry();
                ElementFrame owner = elements.Count == 0 ? null : elements.Peek();
                bool isRoot = true;
                foreach (InstanceFrame parent in instanceFrames) if (Object.ReferenceEquals(parent.Owner, owner)) { isRoot = false; break; }
                InstanceFrame frame = new InstanceFrame { Owner = owner, IsRoot = isRoot, PreviousRelative = instanceRelative };
                transforms.Push(transform); transform = transform.Multiply(node.GetTransform());
                instanceRelative = isRoot ? Transform.Identity : instanceRelative.Multiply(node.GetTransform());
                instanceFrames.Push(frame);
                if (!isRoot || owner == null || owner.Element == null || owner.Skipped) return RenderNodeAction.Proceed;
                int ordinal = ++owner.RootInstanceOrdinal;
                InstancePlanEntry entry;
                if (instancePlan == null || !instancePlan.TryGet(owner.Document, owner.Element.UniqueId, owner.LinkScope, owner.SourceOccurrence, ordinal, out entry))
                    return RenderNodeAction.Proceed;
                if (entry.StartingMaterial != material || entry.Symbol != RevitInstancePlanner.Symbol(node))
                { instanceVerificationFailures++; return RenderNodeAction.Proceed; }
                double[] worldMatrix = CurrentMatrix(), inverse;
                if (!AffineMatrix16.TryInvert(worldMatrix, out inverse)) return RenderNodeAction.Proceed;
                frame.Entry = entry; frame.InverseWorld = inverse;
                InstanceGeometryTemplate cached;
                DocumentCacheKey key = new DocumentCacheKey(owner.Document, entry.Signature);
                if (instanceGeometry.TryGet(key, out cached) && cached.TriangleCount == entry.Triangles)
                {
                    var matrices = new List<double[]>(); bool valid = true;
                    foreach (InstanceNodeTemplate part in cached.Nodes)
                    {
                        double[] matrix;
                        if (!AffineMatrix16.TryMultiply(worldMatrix, part.RelativeMatrix, out matrix)) { valid = false; break; }
                        matrices.Add(matrix);
                    }
                    // Validate every transform before writing the first replay node.
                    if (valid)
                    {
                        for (int i = 0; i < cached.Nodes.Count; i++)
                        {
                            InstanceNodeTemplate part = cached.Nodes[i];
                            owner.Nodes.Add(writer.AddNode(part.GeometryId, part.MaterialId, matrices[i], part.Triangles));
                        }
                        replayedNodes = checked(replayedNodes + cached.NodeCount);
                        replayedTriangles = checked(replayedTriangles + cached.TriangleCount);
                        material = cached.FinalMaterialId; frame.Reused = true;
                        ReportProgress("geometry", false);
                        return RenderNodeAction.Skip;
                    }
                }
                frame.Hash = new InstanceMeshFingerprint(entry.Symbol, entry.StartingMaterial);
                frame.Nodes = new List<InstanceNodeTemplate>();
                return RenderNodeAction.Proceed;
            }
            finally { cbInstanceBeginTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }
        public void OnInstanceEnd(InstanceNode node)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbInstanceEndCalls++;
            try
            {
                if (transforms.Count == 0 || instanceFrames.Count == 0) throw new InvalidDataException("Unbalanced instance callbacks.");
                meshStream.Flush(); FlushGeometry();
                InstanceFrame frame = instanceFrames.Pop();
                if (frame.Owner != null && (elements.Count == 0 || !Object.ReferenceEquals(frame.Owner, elements.Peek())))
                    throw new InvalidDataException("Instance owner callback stack changed before End.");
                if (frame.Reused && frame.Entry.Symbol != RevitInstancePlanner.Symbol(node))
                    throw new InvalidDataException("Skipped instance End refers to a different symbol.");
                if (frame.Hash != null)
                {
                    string observed = frame.Hash.Finish(material);
                    if (!frame.Invalid && observed == frame.Entry.Signature && frame.Hash.Triangles == frame.Entry.Triangles)
                        instanceGeometry.TryAdd(new DocumentCacheKey(frame.Owner.Document, observed), frame.Nodes, material);
                    else instanceVerificationFailures++;
                    frame.Hash.Dispose();
                }
                transform = transforms.Pop(); instanceRelative = frame.PreviousRelative;
            }
            finally { cbInstanceEndTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }

        public RenderNodeAction OnLinkBegin(LinkNode node)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbLinkBeginCalls++;
            try
            {
                meshStream.Flush(); InvalidateInstanceCapture(); FlushGeometry();
                Document linked = node.GetDocument();
                links.Push(new LinkFrame { Document = document, Transform = transform, DocumentTransform = documentTransform, Scope = linkScope, Material = material });
                string instance = elements.Count > 0 && elements.Peek().Element != null ? elements.Peek().Element.UniqueId : node.NodeName + "|" + Json.Encode(Matrix(node.GetTransform()));
                linkScope = PackageWriter.Hash(linkScope + "|" + instance).Substring(0, 32);
                // Always Proceed so every pushed frame has a matching End callback.
                // A missing document creates an empty frame; geometry cannot bind
                // accidentally to elements in the parent document.
                if (linked == null) completeLinks = false;
                document = linked;
                documentTransform = documentTransform.Multiply(node.GetTransform());
                transform = transform.Multiply(node.GetTransform()); material = "default";
                if (linked != null) CaptureDocumentOnce(linked, linkScope, documentTransform);
                return RenderNodeAction.Proceed;
            }
            finally { cbLinkBeginTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }
        public void OnLinkEnd(LinkNode node)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbLinkEndCalls++;
            try
            {
                EnsureNotReplayed();
                if (links.Count == 0) throw new InvalidDataException("Unbalanced link callbacks.");
                meshStream.Flush(); FlushGeometry();
                LinkFrame old = links.Pop(); document = old.Document; transform = old.Transform; documentTransform = old.DocumentTransform; linkScope = old.Scope; material = old.Material;
            }
            finally { cbLinkEndTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }

        public void OnMaterial(MaterialNode node)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbMaterialCalls++;
            try
            {
                EnsureNotReplayed();
                if (elements.Count > 0 && elements.Peek().Skipped) return;
                material = ResolveMaterial(document, node);
            }
            finally { cbMaterialTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }
        private string ResolveMaterial(Document owner, MaterialNode node)
        {
            long started = Stopwatch.GetTimestamp(); materialResolveCalls++;
            try
            {
                Color color = node.Color;
                byte red = color.Red, green = color.Green, blue = color.Blue;
                double opacity = Math.Max(0, Math.Min(1, 1 - node.Transparency));
                // 先取得真正输出的贴图绑定，再按完整外观查缓存。不能只用 RGB 或
                // MaterialId：链接文档可重用相同 ID，覆盖外观也可能使用不同贴图。
                // 纹理解析内部保留普通材质的文档级绑定缓存，覆盖外观仍单独读取。
                string map = owner != null && options.IncludeTextures ? attachments.ResolveTextureMap(owner, node) : null;
                string cached;
                if (materialCache.TryGet(red, green, blue, opacity, map, null, out cached)) return cached;
                // 只有首次出现的完整外观才分配材质字典、序列化并散列；保持旧 ID 算法
                // 和字段语义，带贴图材质不会因启用缓存而退化成纯色材质。
                string rgb = String.Format(CultureInfo.InvariantCulture, "#{0:x2}{1:x2}{2:x2}", red, green, blue);
                Dictionary<string, object> data = PackageWriter.Fields("color", rgb, "opacity", opacity);
                if (map != null) data["map"] = map;
                string id = "m-" + PackageWriter.Hash(Json.Encode(data)).Substring(0, 32);
                writer.AddMaterial(id, data);
                if (data.ContainsKey("map") || data.ContainsKey("bumpMap")) texturedMaterials.Add(id);
                materialCache.Remember(red, green, blue, opacity, map, null, id);
                return id;
            }
            finally { materialResolveTicks += Stopwatch.GetTimestamp() - started; }
        }

        public void OnPolymesh(PolymeshTopology mesh)
        {
            long cbStarted = Stopwatch.GetTimestamp(); cbPolymeshCalls++;
            try
            {
                EnsureNotReplayed();
                if (elements.Count == 0 || elements.Peek().Element == null || elements.Peek().Skipped) return;
                if (mesh.NumberOfFacets != 0) inputPolymeshes++;
                meshStream.OnPolymesh(mesh);
            }
            finally { cbPolymeshTicks += Stopwatch.GetTimestamp() - cbStarted; }
        }
        private void AppendNativeMesh(PolymeshTopology mesh)
        {
            if (elements.Count == 0 || elements.Peek().Element == null || elements.Peek().Skipped) return;
            long totalStarted = Stopwatch.GetTimestamp(); appendNativeCalls++;
            try
            {
                long step = Stopwatch.GetTimestamp();
                IList<XYZ> points = mesh.GetPoints(); IList<XYZ> normals = mesh.GetNormals(); IList<UV> uv = mesh.GetUVs();
                IList<PolymeshFacet> facets = mesh.GetFacets();
                long arraysRead = Stopwatch.GetTimestamp();
                appendNativeArrayReadTicks += arraysRead - step;
                if (facets.Count == 0) { appendNativeArraysNormalsTicks += Stopwatch.GetTimestamp() - step; return; }
                ElementFrame owner = elements.Peek();
                if (!Object.ReferenceEquals(geometryOwner, owner)) { FlushGeometry(); geometryOwner = owner; }
                geometryBatch.Begin(material, CurrentMatrix());
                DistributionOfNormals distribution = mesh.DistributionOfNormals;
                long normalsStarted = Stopwatch.GetTimestamp();
                appendNativeSetupTicks += normalsStarted - arraysRead;
                // Revit supplies one normal per point/facet/face. Normalize each
                // supplied value once, and only calculate a triangle normal when a
                // missing or zero normal actually needs a fallback.
                double[] normalized = new double[normals.Count * 3];
                bool[] validNormal = new bool[normals.Count];
                for (int i = 0; i < normals.Count; i++)
                {
                    XYZ normal = normals[i];
                    double length = Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z);
                    if (length <= 1e-12) continue;
                    validNormal[i] = true;
                    normalized[i * 3] = normal.X / length; normalized[i * 3 + 1] = normal.Y / length; normalized[i * 3 + 2] = normal.Z / length;
                }
                appendNativeNormalTicks += Stopwatch.GetTimestamp() - normalsStarted;
                appendNativeArraysNormalsTicks += Stopwatch.GetTimestamp() - step;
                step = Stopwatch.GetTimestamp();
                for (int at = 0; at < facets.Count; at++)
                {
                    if (at % 20000 == 0 && IsCanceled()) throw new OperationCanceledException();
                    PolymeshFacet facet = facets[at];
                    double fallbackX = 0, fallbackY = 0, fallbackZ = 1;
                    bool fallbackReady = false;
                    GeometryVertex first = new GeometryVertex(), second = new GeometryVertex(), third = new GeometryVertex();
                    for (int corner = 0; corner < 3; corner++)
                    {
                        int vertex = corner == 0 ? facet.V1 : corner == 1 ? facet.V2 : facet.V3;
                        XYZ point = points[vertex];
                        int normalIndex = distribution == DistributionOfNormals.AtEachPoint ? vertex : distribution == DistributionOfNormals.OnEachFacet ? at : 0;
                        double nx, ny, nz;
                        if (normalIndex >= 0 && normalIndex < normals.Count && validNormal[normalIndex])
                        {
                            nx = normalized[normalIndex * 3]; ny = normalized[normalIndex * 3 + 1]; nz = normalized[normalIndex * 3 + 2];
                        }
                        else
                        {
                            if (!fallbackReady)
                            {
                                XYZ a = points[facet.V1], b = points[facet.V2], c = points[facet.V3];
                                double ax = b.X - a.X, ay = b.Y - a.Y, az = b.Z - a.Z, bx = c.X - a.X, by = c.Y - a.Y, bz = c.Z - a.Z;
                                double x = ay * bz - az * by, y = az * bx - ax * bz, z = ax*by - ay*bx;
                                double length = Math.Sqrt(x * x + y * y + z * z);
                                if (length > 1e-12) { fallbackX = x / length; fallbackY = y / length; fallbackZ = z / length; }
                                fallbackReady = true;
                            }
                            nx = fallbackX; ny = fallbackY; nz = fallbackZ;
                        }
                        GeometryVertex output = new GeometryVertex(point.X, point.Y, point.Z, nx, ny, nz,
                            uv.Count == points.Count ? uv[vertex].U : 0, uv.Count == points.Count ? uv[vertex].V : 0);
                        if (corner == 0) first = output; else if (corner == 1) second = output; else third = output;
                    }
                    geometryBatch.AddTriangle(first, second, third);
                }
                appendNativeCornerBatchTicks += Stopwatch.GetTimestamp() - step;
            }
            finally { appendNativeTicks += Stopwatch.GetTimestamp() - totalStarted; }
        }

        private InstanceFrame ActiveCapture()
        {
            ElementFrame owner = elements.Count == 0 ? null : elements.Peek();
            foreach (InstanceFrame frame in instanceFrames)
                if (frame.IsRoot && frame.Hash != null && !frame.Invalid && Object.ReferenceEquals(frame.Owner, owner)) return frame;
            return null;
        }
        private void InvalidateInstanceCapture()
        {
            foreach (InstanceFrame frame in instanceFrames)
            {
                if (frame.Reused) throw new InvalidDataException("Revit emitted child records after an instance was skipped.");
                if (frame.Hash != null) { frame.Hash.Dispose(); frame.Hash = null; }
                frame.Invalid = true; frame.Nodes = null;
            }
        }
        private void EnsureNotReplayed()
        {
            foreach (InstanceFrame frame in instanceFrames)
                if (frame.Reused) throw new InvalidDataException("Revit emitted geometry inside an instance marked Skip.");
        }
        private void AppendMesh(ExportMeshData mesh, string capturedMaterial)
        {
            if (elements.Count == 0 || elements.Peek().Element == null || elements.Peek().Skipped) return;
            long started = Stopwatch.GetTimestamp(); appendMeshCalls++;
            try
            {
                InstanceFrame capture = ActiveCapture();
                if (capture != null) capture.Hash.Add(mesh, capturedMaterial, Matrix(instanceRelative));
                ElementFrame owner = elements.Peek();
                if (!Object.ReferenceEquals(geometryOwner, owner)) { FlushGeometry(); geometryOwner = owner; }
                geometryBatch.Begin(capturedMaterial, CurrentMatrix());
                double[] p = mesh.Positions, n = mesh.Normals, uv = mesh.Uv;
                int points = p.Length / 3, normals = n.Length / 3;
                if (p.Length % 3 != 0 || n.Length % 3 != 0 || uv.Length % 2 != 0 || mesh.Indices.Length % 3 != 0)
                    throw new InvalidDataException("Invalid flat mesh layout.");
                double[] normalized = new double[n.Length]; bool[] valid = new bool[normals];
                for (int i = 0; i < normals; i++)
                {
                    double x = n[i*3], y = n[i*3+1], z = n[i*3+2], length = Math.Sqrt(x*x+y*y+z*z);
                    if (length <= 1e-12) continue;
                    normalized[i*3]=x/length; normalized[i*3+1]=y/length; normalized[i*3+2]=z/length; valid[i]=true;
                }
                for (int at = 0; at < mesh.TriangleCount; at++)
                {
                    if (at % 20000 == 0 && IsCanceled()) throw new OperationCanceledException();
                    GeometryVertex a = new GeometryVertex(), b = new GeometryVertex(), c = new GeometryVertex();
                    bool fallbackReady = false; double fx=0, fy=0, fz=1;
                    for (int corner=0; corner<3; corner++)
                    {
                        int vertex=mesh.Indices[at*3+corner];
                        if (vertex < 0 || vertex >= points) throw new InvalidDataException("Mesh vertex reference is out of range.");
                        int ni = mesh.NormalDistribution == DistributionOfNormals.AtEachPoint ? vertex : mesh.NormalDistribution == DistributionOfNormals.OnEachFacet ? at : 0;
                        double nx,ny,nz;
                        if (ni>=0 && ni<normals && valid[ni]) { nx=normalized[ni*3]; ny=normalized[ni*3+1]; nz=normalized[ni*3+2]; }
                        else
                        {
                            if (!fallbackReady)
                            {
                                int ia=mesh.Indices[at*3],ib=mesh.Indices[at*3+1],ic=mesh.Indices[at*3+2];
                                if (ia<0||ia>=points||ib<0||ib>=points||ic<0||ic>=points) throw new InvalidDataException("Mesh vertex reference is out of range.");
                                double ax=p[ib*3]-p[ia*3],ay=p[ib*3+1]-p[ia*3+1],az=p[ib*3+2]-p[ia*3+2];
                                double bx=p[ic*3]-p[ia*3],by=p[ic*3+1]-p[ia*3+1],bz=p[ic*3+2]-p[ia*3+2];
                                double x=ay*bz-az*by,y=az*bx-ax*bz,z=ax*by-ay*bx,length=Math.Sqrt(x*x+y*y+z*z);
                                if(length>1e-12){fx=x/length;fy=y/length;fz=z/length;} fallbackReady=true;
                            }
                            nx=fx;ny=fy;nz=fz;
                        }
                        GeometryVertex value=new GeometryVertex(p[vertex*3],p[vertex*3+1],p[vertex*3+2],nx,ny,nz,
                            uv.Length==points*2?uv[vertex*2]:0,uv.Length==points*2?uv[vertex*2+1]:0);
                        if(corner==0)a=value;else if(corner==1)b=value;else c=value;
                    }
                    geometryBatch.AddTriangle(a,b,c);
                }
            }
            finally { appendMeshTicks += Stopwatch.GetTimestamp() - started; }
        }

        internal long InputPolymeshes { get { return inputPolymeshes; } }
        internal long BatchedTriangles { get { return checked(geometryBatch.AcceptedTriangles + replayedTriangles); } }
        internal long GeometryBatches { get { return checked(geometryBatch.EmittedBatches + replayedNodes); } }
        internal int PendingGeometryTriangles { get { return geometryBatch.PendingTriangles; } }
        internal long GeometryBufferBytes { get { return geometryBatch.RetainedArrayBytes; } }
        internal long InputGeometryVertices { get { return geometryBatch.InputVertices; } }
        internal long OutputGeometryVertices { get { return geometryBatch.OutputVertices; } }
        internal double VertexWeldMilliseconds { get { return geometryBatch.VertexWeldMilliseconds; } }
        private void FlushGeometry() { geometryBatch.Flush(); }
        private void WriteGeometryBatch(GeometryBatch batch)
        {
            long started = Stopwatch.GetTimestamp(); writeBatchCalls++;
            try
            {
                if (geometryOwner == null || geometryOwner.Element == null || geometryOwner.Skipped)
                    throw new InvalidDataException("Geometry batch has no source element.");
                string geometry = writer.AddGeometry(batch.Positions, batch.Indices, batch.Normals, batch.Uv);
                geometryOwner.Nodes.Add(writer.AddNode(geometry, batch.Material, batch.Matrix, batch.TriangleCount));
                InstanceFrame capture = ActiveCapture();
                if (capture != null && Object.ReferenceEquals(capture.Owner, geometryOwner))
                {
                    double[] relative;
                    if (capture.Nodes.Count >= 4096 || !AffineMatrix16.TryMultiply(capture.InverseWorld, batch.Matrix, out relative))
                    { capture.Invalid = true; capture.Hash.Dispose(); capture.Hash = null; capture.Nodes = null; }
                    else capture.Nodes.Add(new InstanceNodeTemplate(geometry,batch.Material,relative,batch.TriangleCount));
                }
            }
            finally { writeBatchTicks += Stopwatch.GetTimestamp() - started; }
        }

        private double[] CurrentMatrix()
        {
            // The context replaces transform only at instance/link boundaries.
            // Re-reading native Basis/Origin for every small face is needless.
            matrixRequests++;
            if (!Object.ReferenceEquals(matrixSource, transform))
            { matrixValues = Matrix(transform); matrixSource = transform; matrixConversions++; }
            return matrixValues;
        }
        private static double[] Matrix(Transform value)
        {
            XYZ x = value.BasisX, y = value.BasisY, z = value.BasisZ, origin = value.Origin;
            return new double[] { x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0,
                z.X, z.Y, z.Z, 0, origin.X * Metres, origin.Y * Metres, origin.Z * Metres, 1 };
        }
        private static string IdString(ElementId id)
        {
#if REVIT_2024_OR_GREATER
            return id.Value.ToString(CultureInfo.InvariantCulture);
#else
            return id.IntegerValue.ToString(CultureInfo.InvariantCulture);
#endif
        }
        private string DocumentScope(Document doc)
        { return DocumentIdentity(doc).Scope; }
        private DocumentIdentityRecord DocumentIdentity(Document doc)
        {
            DocumentIdentityRecord existing;
            if (documentIdentities.TryGet(doc, out existing)) return existing;
            string unique = doc.ProjectInformation == null ? null : doc.ProjectInformation.UniqueId;
            // DocumentVersion is revision-sensitive. No stable fingerprint API
            // is assumed; saved locator + project UID is only a package candidate.
            return documentIdentities.GetOrAdd(doc, doc.PathName, unique, doc.Title);
        }
        private static string StringProperty(object value, string name)
        {
            if (value == null) return "";
            PropertyInfo property = value.GetType().GetProperty(name);
            return property == null ? "" : Convert.ToString(property.GetValue(value, null), CultureInfo.InvariantCulture);
        }
        private string SharedProperties(Document ownerDocument, Element element, string scope, string kind)
        {
            if (element == null) return "";
            DocumentCacheKey key = new DocumentCacheKey(ownerDocument, kind + "|" + element.UniqueId);
            string id;
            if (!propertyCache.TryGetValue(key, out id))
            { id = "p-" + PackageWriter.Hash(scope + "|" + kind + "|" + element.UniqueId); propertyCache.Add(key, id); writer.AddProperties(id, parameterDictionary.Record(Parameters(element))); }
            return id;
        }
        private int[] Parameters(Element element, RevitQuantityReader.CapturedValues quantityValues = null)
        {
            long started = Stopwatch.GetTimestamp(); parameterCaptureCalls++;
            try
            {
                RevitParameterReader.ParameterRecord[] records = options.FullEngineeringProperties
                    ? RevitParameterReader.CaptureRecords(element, parameterDisplays)
                    : RevitParameterReader.CaptureVisibleRecords(element, parameterDisplays);
                long indexStarted = Stopwatch.GetTimestamp();
                int[] rows = new int[checked(records.Length * 4)];
                for (int i = 0; i < records.Length; i++)
                {
                    RevitParameterReader.ParameterRecord record = records[i];
                    if (quantityValues != null) quantityValues.Observe(record.ParameterId, record.QuantityBuiltInConfirmed, record.Raw, record.ObservedAssignment);
                    if (record.Supplemented) { supplementedParameterValues++; if (record.ParameterId == (long)BuiltInParameter.RBS_OFFSET_PARAM) supplementedMepOffsets++; }
                    if (record.RecoveredAfterEnumeration) stabilizedParameterValues++;
                    parameterDictionary.Add(rows, i * 4, record.Name, record.SourceName, record.Group, record.Unit,
                        record.ParameterId, (int)record.StorageType, record.Value, record.Raw);
                }
                parameterSharedIndexTicks += Stopwatch.GetTimestamp() - indexStarted;
                return rows;
            }
            finally { parameterCaptureTicks += Stopwatch.GetTimestamp() - started; }
        }
        private sealed class LinkFrame { internal Document Document; internal Transform Transform, DocumentTransform; internal string Scope; internal string Material; }
        private sealed class TypeRecord { internal Element Element, Family; internal string Name, FamilyName; }
        private sealed class ElementFrame
        {
            internal bool Skipped;
            internal int RootInstanceOrdinal, SourceOccurrence;
            internal Document Document; internal Element Element; internal string Id, Scope, LinkScope, Category, FamilyName, TypeName, InstanceProperties, TypeProperties, FamilyProperties, Level;
            internal RevitQuantityReader.CapturedValues QuantityValues;
            internal List<object> Nodes; internal double? Elevation;
        }
        private sealed class InstanceFrame
        {
            internal ElementFrame Owner; internal bool IsRoot, Reused, Invalid;
            internal Transform PreviousRelative; internal double[] InverseWorld;
            internal InstancePlanEntry Entry; internal InstanceMeshFingerprint Hash;
            internal List<InstanceNodeTemplate> Nodes;
        }
    }
}
