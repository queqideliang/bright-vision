using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BrightVision.Export;
using BrightVision.Revit;
internal static class ExportCompletionFixture
{
    private static int checks;
    private static void Check(bool value, string name) { checks++; if (!value) throw new Exception(name); }
    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
    {
        T match = parent as T; if (match != null) yield return match;
        foreach (object child in LogicalTreeHelper.GetChildren(parent))
        { DependencyObject item = child as DependencyObject; if (item != null) foreach (T found in Find<T>(item)) yield return found; }
    }
    private static void Render(Window window, string file, int width, int height)
    {
        FrameworkElement content = (FrameworkElement)window.Content;
        content.Measure(new Size(width, height)); content.Arrange(new Rect(0,0,width,height)); content.UpdateLayout();
        RenderTargetBitmap bitmap = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32); bitmap.Render(content);
        PngBitmapEncoder encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using (FileStream stream=File.Create(file)) encoder.Save(stream);
        foreach (Button button in Find<Button>(content)) {
            Check(button.ActualHeight >= 30, "action height");
            Point position=button.TranslatePoint(new Point(0,0),content);
            Check(position.Y>=0 && position.Y+button.ActualHeight<=height, "actions remain within viewport");
        }
    }
    internal static int Main(string[] args)
    {
        string output = args[0];
        ExportCompletionData data = new ExportCompletionData { OutputPath = Path.Combine(output, "模型 空格 & test.zip"), Duration = TimeSpan.FromSeconds(103.4), Source = new SourceModelSize("available", 64600000), ZipBytes = 24400000, Counts = "构件记录：414   几何：307   三角面（含放置）：9,857", Details = "空间树：已导出\n导出提示：存在未加载链接\n源 RVT 为磁盘最后保存版本。" };
        Check(data.DurationText == "00:01:43", "elapsed duration"); Check(data.RatioText == "38%", "output ratio"); Check(data.ComparisonText.StartsWith("体积缩减"), "reduced");
        data.Duration=TimeSpan.FromHours(27)+TimeSpan.FromMinutes(2); Check(data.DurationText=="27:02:00", "duration does not wrap after a day"); data.Duration=TimeSpan.FromSeconds(103.4);
        int folders=0, opens=0;
        ExportCompletionWindow window=new ExportCompletionWindow(data, delegate { folders++; if (folders > 1) throw new IOException("测试文件夹打开失败"); }, delegate { opens++; if (opens > 1) throw new IOException("测试查看器打开失败"); });
        Render(window,Path.Combine(output,"completion-ready.png"),840,700);
        int actions=0;
        foreach (Button button in Find<Button>(window)) { actions++; Check((string)button.Content!="本地打开","ribbon-style local-open label stays absent"); if ((string)button.Content=="打开文件夹") { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Check(folders==1,"folder action invoked once"); button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); } if ((string)button.Content=="打开模型") { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Check(opens==1,"model action invoked once"); button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); } }
        Check(actions==3,"model, folder and done actions remain"); Check(opens==2 && folders==2,"each callback is invoked only by its own action"); bool saved=false; foreach(TextBlock text in Find<TextBlock>(window)) if(text.Text.Contains("模型 ZIP 已保存，但未能")) saved=true; Check(saved,"model launch failure preserves export status");
        Render(window,Path.Combine(output,"completion-normal.png"),840,700); Render(window,Path.Combine(output,"completion-compact.png"),700,480);
        data.Source=new SourceModelSize("unsaved",null); Check(data.SizeRatio==null && data.RatioText=="—","unavailable not zero"); Render(new ExportCompletionWindow(data,delegate{},delegate{}),Path.Combine(output,"completion-unavailable.png"),840,700);
        data.Source=new SourceModelSize("available",100); data.ZipBytes=180; Check(data.RatioText=="180%" && data.ComparisonText.StartsWith("体积增加"),"larger output"); Render(new ExportCompletionWindow(data,delegate{},delegate{}),Path.Combine(output,"completion-larger.png"),840,700);
        data.Source=new SourceModelSize("available",0); Check(data.SizeRatio==null,"zero source cannot form a ratio");
        data.ScvRequested=true;
        Check(!data.ScvSucceeded&&data.Headline.Contains("SCV 未完成"),"requested SCV is never successful without a committed result");
        data.ScvOutputPath=Path.Combine(output,"converted.scv");data.ScvBytes=123456;
        Check(data.ScvSucceeded&&data.Headline=="BV ZIP 与 SCV 已导出","both committed formats reported");
        var scvReady=new ExportCompletionWindow(data,delegate{},delegate{});
        bool scvPath=false;foreach(TextBox text in Find<TextBox>(scvReady))if(text.Text==data.ScvOutputPath)scvPath=true;
        Check(scvPath&&scvReady.Title=="BV · 模型导出完成","successful SCV path is visible");
        Render(scvReady,Path.Combine(output,"completion-scv-ready.png"),840,700);
        data.ScvOnly=true;
        data.StageTiming="模型与打包 4.0 秒  ·  SCV 转换 2.2 秒";
        var only=new ExportCompletionWindow(data,delegate{},delegate{});
        Check(data.Headline=="SCV 已导出" && data.DeliveredBytes==data.ScvBytes && !data.ScvStatusText.Contains("ZIP 已保存"),"SCV only metrics and headline");
        foreach(Button button in Find<Button>(only)) Check((string)button.Content!="打开模型","no viewer action on temporary ZIP");
        foreach(TextBox path in Find<TextBox>(only)) Check(path.Text!=data.OutputPath,"temporary ZIP not shown");
        Render(only,Path.Combine(output,"completion-only-scv.png"),840,700);
        data.ScvOnly=false;
        data.ScvError="测试：转换内存不足";
        Check(!data.ScvSucceeded&&data.ScvStatusText.Contains("BV ZIP 已保存")&&data.ScvStatusText.Contains(data.ScvError),"failure preserves BV and explains conversion error");
        int partialOpens=0;
        var scvFailed=new ExportCompletionWindow(data,delegate{},delegate{partialOpens++;});scvPath=false;
        foreach(TextBox text in Find<TextBox>(scvFailed))if(text.Text==data.ScvOutputPath)scvPath=true;
        Check(!scvPath&&scvFailed.Title=="BV · 导出部分完成","failure cannot expose a stale SCV path as success");
        Check(data.ScvStatusText.Contains("可点击“打开模型”使用"),"partial completion explains how to use the committed BV ZIP");
        foreach(Button button in Find<Button>(scvFailed))if((string)button.Content=="打开模型"){Check(button.IsEnabled,"partial result keeps BV open available");button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
        Check(partialOpens==1,"partial result opens its successful BV ZIP through the normal handoff");
        Render(scvFailed,Path.Combine(output,"completion-scv-failed.png"),700,480);
        data.ScvError=null;data.ScvCancelled=true;
        Check(!data.ScvSucceeded&&data.ScvStatusText.Contains("转换已取消")&&data.ScvStatusText.Contains("已有 SCV 文件保持不变"),"cancellation clearly preserves previous outputs");
        Render(new ExportCompletionWindow(data,delegate{},delegate{}),Path.Combine(output,"completion-scv-cancelled.png"),700,480);
        data.ScvRequested=false;data.ScvCancelled=false;
        string viewer=Path.Combine(output,"viewer with spaces"); Directory.CreateDirectory(Path.Combine(viewer,"resources")); string executable=Path.Combine(viewer,LocalViewerLauncher.ExecutableName); File.WriteAllText(executable,"");
        Check(!LocalViewerLauncher.IsCompatible(executable),"old viewer refused"); File.WriteAllText(Path.Combine(viewer,"resources","viewer-open.protocol"),LocalViewerLauncher.Protocol); Check(LocalViewerLauncher.IsCompatible(executable),"protocol marker");
        File.WriteAllText(data.OutputPath,"ZIP test"); var start=LocalViewerLauncher.StartInfo(executable,data.OutputPath); Check(start.Arguments=="--open-model \""+data.OutputPath+"\"","single quoted path argument"); Check(!start.UseShellExecute && !start.EnvironmentVariables.ContainsKey("ELECTRON_RUN_AS_NODE"),"direct viewer launch");
        try { LocalViewerLauncher.StartInfo(executable,Path.Combine(output,"missing.zip")); throw new Exception("missing ZIP accepted"); } catch(FileNotFoundException) { checks++; }
        File.WriteAllText(Path.Combine(viewer,"resources","viewer-open.protocol"),"Unknown/1"); Check(!LocalViewerLauncher.IsCompatible(executable),"unknown protocol refused");
        File.WriteAllText(Path.Combine(output,"report.json"),"{\"result\":\"PASS\",\"assertions\":"+checks+",\"uiShown\":false,\"viewerLaunched\":false}");
        Console.WriteLine("PASS: "+checks+" assertions; four offscreen layouts; no Revit, viewer or desktop input."); return 0;
    }
}
