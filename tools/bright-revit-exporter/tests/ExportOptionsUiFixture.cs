using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BrightVision.Export;
using BrightVision.Revit;
public static class Fixture {
 static int checks;
 static void Check(bool value,string message) { checks++; if(!value) throw new Exception(message); }
 static object Field(object value,string name) { return value.GetType().GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(value); }
 static void RefreshForecast(Window window,bool recount) { window.GetType().GetMethod("RefreshForecast",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(window,new object[]{recount}); }
 static void PumpForecastQueue(Window window) {
  var frame=new DispatcherFrame();window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(delegate{frame.Continue=false;}));Dispatcher.PushFrame(frame);
 }
 static string ForecastText(Window window) { return ((TextBlock)Field(window,"forecastTitle")).Text+"\n"+((TextBlock)Field(window,"forecastDetail")).Text; }
 static Window OptionsWindow(Type type,UIDocument document,List<View3D> views,List<Autodesk.Revit.DB.View> drawings,string historyPath) {
  return (Window)Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{document,views,drawings,historyPath},CultureInfo.InvariantCulture);
 }
 static IEnumerable<T> Find<T>(DependencyObject parent) where T:DependencyObject {
  T match=parent as T;if(match!=null)yield return match;
  foreach(object child in LogicalTreeHelper.GetChildren(parent)){var item=child as DependencyObject;if(item!=null)foreach(T found in Find<T>(item))yield return found;}
 }
 static ExportOptions ConfirmOffscreen(Window window) {
  var type=window.GetType();
  try{type.GetMethod("Confirm",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(window,new object[]{null,new RoutedEventArgs()});}
  catch(TargetInvocationException error){
   // The real Confirm handler assigns Options before DialogResult. WPF refuses
   // DialogResult on a never-shown window; no modal dialog is opened for QA.
   if(!(error.InnerException is InvalidOperationException)||type.GetProperty("Options",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(window,null)==null)throw;
  }
  return (ExportOptions)type.GetProperty("Options",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(window,null);
 }
 static void Render(Window window,string path,int width,int height,bool bottom) {
  var content=(FrameworkElement)window.Content;
  content.Measure(new Size(width,height));content.Arrange(new Rect(0,0,width,height));content.UpdateLayout();
  foreach(ScrollViewer scroll in Find<ScrollViewer>(content))if(scroll.Content is StackPanel){
   Check(!((Expander)Field(window,"advanced")).IsExpanded || scroll.ScrollableHeight>0,"long options use scrolling");
   if(bottom){scroll.ScrollToEnd();content.UpdateLayout();Check(Math.Abs(scroll.VerticalOffset-scroll.ScrollableHeight)<1,"options can scroll to final folder controls");}
   else{scroll.ScrollToTop();content.UpdateLayout();}
  }
  foreach(Button button in Find<Button>(content))if(Object.Equals(button.Content,"取消")||Object.Equals(button.Content,"开始导出")){
   Point position=button.TranslatePoint(new Point(0,0),content);Check(position.Y>=0&&position.Y+button.ActualHeight<=height,"footer actions remain visible");
  }
  var forecastTitle=(TextBlock)Field(window,"forecastTitle");var forecastDetail=(TextBlock)Field(window,"forecastDetail");
  foreach(TextBlock forecast in new[]{forecastTitle,forecastDetail}) {
   Point position=forecast.TranslatePoint(new Point(0,0),content);
   Check(forecast.Visibility==Visibility.Visible&&forecast.ActualHeight>0&&position.Y>=0&&position.Y+forecast.ActualHeight<=height,"forecast remains visible above scroll area");
   foreach(Button button in Find<Button>(content))if(Object.Equals(button.Content,"开始导出"))Check(position.Y+forecast.ActualHeight<button.TranslatePoint(new Point(0,0),content).Y,"forecast does not overlap export action");
  }
  var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(content);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var file=File.Create(path))encoder.Save(file);
 }
 [STAThread] public static void Main(string[] args) {
  string output=Path.GetDirectoryName(Path.GetFullPath(args[0]));
  string historyPath=Path.Combine(output,"forecast-history.json");
  RevitForecastProbeFixture.Run(Check);
  FilteredElementCollector.Enumerations=0;FilteredElementCollector.CountCalls=0;FilteredElementCollector.LinkEnumerations=0;FilteredElementCollector.CountedViews.Clear();
  var a=new View3D{Name="总体三维视图",Id=new ElementId(1),UniqueId="fixture-view-a",ViewType="ThreeD"};
  var b=new View3D{Name="机电协调视图",Id=new ElementId(2),UniqueId="fixture-view-b",ViewType="ThreeD"};
  var drawing=new View{Name="一层平面图",Id=new ElementId(3),ViewType="FloorPlan",CanBePrinted=true};
  var doc=new UIDocument{Document=new Document{Title="测试工程",PathName=""},ActiveView=b};
  doc.Document.Views.AddRange(new Autodesk.Revit.DB.View[]{a,b,drawing,
   new View{Name="图纸目录",Id=new ElementId(4),ViewType="Schedule",CanBePrinted=true},
   new View{Name="平面模板",Id=new ElementId(5),ViewType="FloorPlan",CanBePrinted=true,IsTemplate=true}});
  foreach(View view in doc.Document.Views)view.Document=doc.Document;
  doc.Document.ViewCandidateCounts.Add(1,1000);doc.Document.ViewCandidateCounts.Add(2,10000);
  var type=typeof(ExportOptionsDialog).GetNestedType("OptionsWindow",BindingFlags.NonPublic);
  var window=OptionsWindow(type,doc,new List<View3D>{a,b},new List<Autodesk.Revit.DB.View>{drawing},historyPath);
  Check(window.Title=="BV 导出","title");
  Check(window.Icon!=null,"icon");
  Check(((TextBox)Field(window,"modelName")).Text=="测试工程","model name");
  Check(((ComboBox)Field(window,"viewPicker")).SelectedIndex==1,"current 3D preselected");
  foreach(string name in new[]{"textures","systems","spaces","disciplines","cad"}) Check(((CheckBox)Field(window,name)).IsChecked==true,"default "+name);
  Check(((CheckBox)Field(window,"grids")).IsChecked==false,"grids optional");
  Check(((CheckBox)Field(window,"drawings")).IsChecked==false,"2D optional");
  Check(((ComboBox)Field(window,"format")).SelectedIndex==0,"SCV is opt in and BV remains default");
  Check(((CheckBox)Field(window,"fastCompression")).IsChecked==true,"fast compression default");
  var geometryOption=(CheckBox)Field(window,"binaryGeometry");
  Check(geometryOption.IsChecked==true&&geometryOption.IsEnabled,"default binary geometry can be switched off");
  Check(System.Linq.Enumerable.Any(Find<TextBlock>(geometryOption.Parent), note=>note.Text.Contains("旧查看器")&&note.Text.Contains("取消勾选")&&note.Text.Contains("JSON")),"the geometry option explains how to export for older viewers");
  foreach(string name in new[]{"optimizeMeshes","reuseInstances"}){
   Check(((CheckBox)Field(window,name)).IsChecked==(name=="optimizeMeshes"),"single-pass optimization default: "+name);
   Check(((CheckBox)Field(window,name)).IsEnabled,"optimization can be disabled: "+name);
  }
  Check(((ComboBox)Field(window,"capacityPicker")).SelectedIndex==0,"automatic capacity default");
  Check(((ComboBox)Field(window,"capacityPicker")).Items.Count==7,"automatic and explicit 4/8/16/32/64/128 GiB choices");
  Check(((ComboBox)Field(window,"tessellation")).SelectedIndex==0,"existing Revit tessellation preserved by default");
  Check(((ComboBox)Field(window,"tessellation")).Items.Count==3,"explicit standard and reduced subdivision choices");
  Check(!((Button)Field(window,"drawingSelect")).IsEnabled,"2D picker initially disabled");
  ((CheckBox)Field(window,"drawings")).IsChecked=true;
  Check(((Button)Field(window,"drawingSelect")).IsEnabled,"2D enable enables selection");
  ((CheckBox)Field(window,"drawings")).IsChecked=false;
  Check(!((Button)Field(window,"drawingSelect")).IsEnabled,"2D disable disables selection");
  RefreshForecast(window,false);
  Check(((TextBlock)Field(window,"forecastTitle")).Text.StartsWith("预计导出时间：")&&!ForecastText(window).Contains("暂时无法"),"pre-export estimate is present and available");
  Check(ForecastText(window).Contains("首次粗估"),"first export visibly labels an uncalibrated estimate");
  Check(FilteredElementCollector.CountCalls==1&&FilteredElementCollector.CountedViews[0]==b.Id.Value,"forecast counts the selected view");
  string baseForecast=((TextBlock)Field(window,"forecastTitle")).Text;
  ((ComboBox)Field(window,"format")).SelectedIndex=1;
  Check(((TextBlock)Field(window,"forecastTitle")).Text.Contains("正在估算"),"SCV selector schedules the forecast refresh without another user action");
  PumpForecastQueue(window);
  Check(((TextBlock)Field(window,"forecastTitle")).Text!=baseForecast&&ForecastText(window).Contains("含 SCV 转换"),"SCV changes the displayed time and scope");
  Check(FilteredElementCollector.CountCalls==1,"option changes reuse the same counted view");
  ((ComboBox)Field(window,"format")).SelectedIndex=0;
  ((List<ElementId>)Field(window,"selected2D")).Add(drawing.Id);((CheckBox)Field(window,"drawings")).IsChecked=true;RefreshForecast(window,false);
  Check(((TextBlock)Field(window,"forecastTitle")).Text!=baseForecast&&ForecastText(window).Contains("DWG 1 张"),"selected DWG adds to the displayed estimate");
  ((CheckBox)Field(window,"drawings")).IsChecked=false;RefreshForecast(window,false);
  Check(((TextBlock)Field(window,"forecastTitle")).Text==baseForecast&&ForecastText(window).Contains("DWG 0 张"),"disabling drawings removes their estimated cost despite retained selection");
  ((List<ElementId>)Field(window,"selected2D")).Clear();
  ((ComboBox)Field(window,"viewPicker")).SelectedIndex=0;PumpForecastQueue(window);
  Check(FilteredElementCollector.CountCalls==2&&FilteredElementCollector.CountedViews[1]==a.Id.Value,"changing to a new view counts that view");
  Check(((TextBlock)Field(window,"forecastTitle")).Text!=baseForecast,"view workload changes the visible estimate");
  RefreshForecast(window,false);Check(FilteredElementCollector.CountCalls==2,"refreshing unchanged settings avoids another Revit count");
  RefreshForecast(window,true);Check(FilteredElementCollector.CountCalls==3,"explicit recount refreshes Revit quantities");
  ((ComboBox)Field(window,"viewPicker")).SelectedIndex=1;RefreshForecast(window,false);
  Check(((TextBlock)Field(window,"forecastTitle")).Text==baseForecast,"returning to cached view restores its estimate");
  Check(!File.Exists(historyPath),"estimating does not manufacture history records");
  doc.Document.ThrowOnCount=true;RefreshForecast(window,true);
  Check(ForecastText(window).Contains("暂时无法估算"),"failed Revit count is explicitly unavailable rather than a made-up duration");
  doc.Document.ThrowOnCount=false;RefreshForecast(window,true);
  Check(((TextBlock)Field(window,"forecastTitle")).Text==baseForecast,"recount recovers after a transient Revit count error");
  var validate=typeof(ExportOptionsDialog).GetMethod("ValidFileName",BindingFlags.Static|BindingFlags.NonPublic);
  foreach(string name in new[]{"CON","aux.zip","LPT1","a/b","a.","","  "}) Check(!(bool)validate.Invoke(null,new object[]{name}),"reject "+name);
  Check((bool)validate.Invoke(null,new object[]{"体育馆_三维模型"}),"Chinese name");
  Check((bool)validate.Invoke(null,new object[]{"BV-model.2026"}),"dot in model name");
  var noDrawings=OptionsWindow(type,doc,new List<View3D>{a,b},new List<Autodesk.Revit.DB.View>(),historyPath);
  Check(!((CheckBox)Field(noDrawings,"drawings")).IsEnabled,"no drawings cannot enable 2D");
  ((TextBox)Field(window,"outputFolder")).Text=Path.GetDirectoryName(Path.GetFullPath(args[0]));
  ((TextBox)Field(window,"modelName")).Text="fixture-not-exported";
  var engineering=(CheckBox)Field(window,"fullEngineeringProperties");
  Check(engineering.IsEnabled&&engineering.IsChecked==false,"advanced engineering data is opt-in on a new dialog");
  ExportOptions defaults=ConfirmOffscreen(window);
  Check(!defaults.FullEngineeringProperties,"default dialog selects visible parameters");
  Check(new ExportOptions().FullEngineeringProperties,"existing non-dialog callers keep complete engineering data");
  engineering.IsChecked=true;
  ExportOptions full=ConfirmOffscreen(window);
  Check(full.FullEngineeringProperties,"advanced selection confirms complete parameters and quantity snapshots");
  Check(full.ForecastRequest.ProfileKey!=defaults.ForecastRequest.ProfileKey,"complete and visible scopes have separate forecast calibration");
  engineering.IsChecked=false;
  Check(!ConfirmOffscreen(window).FullEngineeringProperties,"clearing the advanced selection restores the visible scope");
  Check(defaults.ForecastRequest!=null&&defaults.ForecastEstimate!=null&&defaults.ForecastEstimate.IsAvailable,"confirmed options carry the displayed forecast inputs");
  Check(ExportForecastHistory.RecordSuccess(historyPath,defaults.ForecastRequest,defaults.ForecastEstimate.ExpectedSeconds*2),"fixture can save a successful sample to its isolated history path");
  var calibratedWindow=OptionsWindow(type,doc,new List<View3D>{a,b},new List<Autodesk.Revit.DB.View>{drawing},historyPath);RefreshForecast(calibratedWindow,false);
  Check(ForecastText(calibratedWindow).Contains("1 次成功导出校准")&&!ForecastText(calibratedWindow).Contains("首次粗估"),"saved matching history displays its calibration basis");
  Check(((TextBlock)Field(calibratedWindow,"forecastTitle")).Text!=baseForecast,"calibrated estimate reflects actual historical duration");
  Render(calibratedWindow,Path.Combine(output,"BV-export-options-forecast.png"),650,488,false);
  var calibratedEngineering=(CheckBox)Field(calibratedWindow,"fullEngineeringProperties");
  calibratedEngineering.IsChecked=true;PumpForecastQueue(calibratedWindow);
  Check(ForecastText(calibratedWindow).Contains("首次粗估"),"complete mode ignores visible-mode timings");
  calibratedEngineering.IsChecked=false;PumpForecastQueue(calibratedWindow);
  Check(ForecastText(calibratedWindow).Contains("1 次成功导出校准"),"returning to visible mode restores its timing history");
  ((ComboBox)Field(calibratedWindow,"format")).SelectedIndex=1;RefreshForecast(calibratedWindow,false);
  Check(ForecastText(calibratedWindow).Contains("首次粗估"),"different export options do not borrow a mismatched calibration");
  Check(defaults.OptimizeMeshes&&!defaults.ReuseInstances,"Default uses one pass and leaves full instance preanalysis opt-in");
  Check(defaults.BinaryGeometry,"Confirm uses binary geometry for the current viewers by default");
  Check(!new ExportOptions().BinaryGeometry,"non-dialog callers keep their JSON default");
  Check(!defaults.Include2DViews&&defaults.Views2D.Count==0,"default export does not request drawings");
  Check(!defaults.ExportScv,"default export does not request SCV");
  Check(ExportOptions.ScvMaximumOutputBytes==0xfffffffeL&&ExportOptions.ScvMemoryBytes==16L*1024*1024*1024,"SCV has independent output and memory budgets");
  ((ComboBox)Field(window,"format")).SelectedIndex=1;
  Check(((TextBlock)Field(window,"targetSummary")).Text.Contains("fixture-not-exported.zip")&&((TextBlock)Field(window,"targetSummary")).Text.Contains("fixture-not-exported.scv"),"SCV selection previews both retained BV and sidecar paths");
  ExportOptions withScv=ConfirmOffscreen(window);Check(withScv.ExportScv&&withScv.OutputPath.EndsWith(".zip"),"SCV maps to options while retaining the BV output");
  Check(!withScv.Include2DViews,"SCV does not enable optional drawing export");
  ((TextBox)Field(window,"modelName")).Text="fixture-extension.zip";
  Check(((TextBlock)Field(window,"targetSummary")).Text.Contains("fixture-extension.scv")&&!((TextBlock)Field(window,"targetSummary")).Text.Contains(".zip.scv"),"sidecar preview normalizes optional ZIP extension");
  ((TextBox)Field(window,"modelName")).Text="fixture-not-exported";
  ((ComboBox)Field(window,"format")).SelectedIndex=0;
  Check(!((TextBlock)Field(window,"targetSummary")).Text.Contains(".scv"),"disabling SCV removes sidecar preview");
  Check(defaults.FastCompression&&!defaults.TessellationLevel.HasValue&&!defaults.MaximumZipBytes.HasValue,"existing automatic options survive Confirm");
  ((CheckBox)Field(window,"optimizeMeshes")).IsChecked=false;((CheckBox)Field(window,"reuseInstances")).IsChecked=false;
  ((CheckBox)Field(window,"fastCompression")).IsChecked=false;((ComboBox)Field(window,"tessellation")).SelectedIndex=2;((ComboBox)Field(window,"capacityPicker")).SelectedIndex=4;
  geometryOption.IsChecked=false;
  ExportOptions disabled=ConfirmOffscreen(window);
  Check(!disabled.OptimizeMeshes&&!disabled.ReuseInstances,"Confirm carries both disabled optimizations");
  Check(!disabled.BinaryGeometry,"clearing the geometry option selects the legacy JSON writer");
  Check(!disabled.FastCompression&&disabled.TessellationLevel==4&&disabled.MaximumZipBytes==32L*1024*1024*1024,"explicit compression tessellation and capacity preserved");
  Check(disabled.View==b&&disabled.IncludeTextures&&disabled.IncludeSystemTree&&disabled.IncludeCadLinks&&!disabled.Include2DViews,"other selected export contents preserved");
  ((CheckBox)Field(window,"optimizeMeshes")).IsChecked=true;
  ExportOptions onlyMeshes=ConfirmOffscreen(window);Check(onlyMeshes.OptimizeMeshes&&!onlyMeshes.ReuseInstances,"mesh option is independent of instance reuse");
  ((CheckBox)Field(window,"optimizeMeshes")).IsChecked=false;((CheckBox)Field(window,"reuseInstances")).IsChecked=true;
  ExportOptions onlyInstances=ConfirmOffscreen(window);Check(!onlyInstances.OptimizeMeshes&&onlyInstances.ReuseInstances,"instance reuse is independent of mesh option");
  var lazyWindow=OptionsWindow(type,doc,new List<View3D>{a,b},null,historyPath);
  Check(FilteredElementCollector.Enumerations==0,"opening options does not scan 2D views");
  Check(((CheckBox)Field(lazyWindow,"drawings")).IsChecked==false,"lazy drawing list defaults off");
  type.GetMethod("SelectDrawings",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(lazyWindow,new object[]{null,new RoutedEventArgs()});
  Check(FilteredElementCollector.Enumerations==0,"disabled drawing picker does not scan");
  ((CheckBox)Field(lazyWindow,"drawings")).IsChecked=true;
  Check(FilteredElementCollector.Enumerations==0,"enabling drawings waits for explicit selection before scanning");
  type.GetMethod("LoadDrawingViews",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(lazyWindow,null);
  var discovered=(List<Autodesk.Revit.DB.View>)Field(lazyWindow,"available2D");
  Check(FilteredElementCollector.Enumerations==1&&discovered.Count==1&&discovered[0]==drawing,"drawing picker scans once and excludes 3D schedules and templates");
  type.GetMethod("LoadDrawingViews",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(lazyWindow,null);
  Check(FilteredElementCollector.Enumerations==1,"drawing selection reuses the candidate list");
  ((List<ElementId>)Field(lazyWindow,"selected2D")).Add(drawing.Id);
  ((TextBox)Field(lazyWindow,"outputFolder")).Text=Path.GetDirectoryName(Path.GetFullPath(args[0]));
  ((TextBox)Field(lazyWindow,"modelName")).Text="fixture-drawings-not-exported";
  ExportOptions selectedDrawings=ConfirmOffscreen(lazyWindow);
  Check(selectedDrawings.Include2DViews&&selectedDrawings.Views2D.Count==1&&selectedDrawings.Views2D[0].Equals(drawing.Id),"enabled drawings carry only the selected view");
  ((CheckBox)Field(lazyWindow,"drawings")).IsChecked=false;
  ExportOptions disabledDrawings=ConfirmOffscreen(lazyWindow);
  Check(!disabledDrawings.Include2DViews,"turning drawings off disables export despite retained selection");
  Check(FilteredElementCollector.Enumerations==1,"confirming settings does not repeat the drawing scan");
  ((CheckBox)Field(window,"optimizeMeshes")).IsChecked=true;((CheckBox)Field(window,"fastCompression")).IsChecked=true;
  ((CheckBox)Field(window,"reuseInstances")).IsChecked=false;
  geometryOption.IsChecked=true;
  ((ComboBox)Field(window,"tessellation")).SelectedIndex=0;((ComboBox)Field(window,"capacityPicker")).SelectedIndex=0;
  RefreshForecast(window,false);
  var format=(ComboBox)Field(window,"format");
  var adv=(Expander)Field(window,"advanced");
  Check(format.Items.Count==3 && !adv.IsExpanded,"three destinations and collapsed advanced controls");
  Check(!((ComboBox)Field(window,"scvLimit")).IsEnabled,"no conversion options for ZIP");
  format.SelectedIndex=2;
  ((TextBox)Field(window,"modelName")).Text="standalone.scv";
  ((TextBox)Field(window,"outputFolder")).Text=output;
  string target=Path.Combine(output,"standalone.scv");
  string sibling=Path.ChangeExtension(target,".zip");
  File.WriteAllText(sibling,"keep me");
  Check(((TextBlock)Field(window,"targetSummary")).Text=="SCV："+target,"only SCV preview");
  Check(!((CheckBox)Field(window,"drawings")).IsEnabled,"drawings excluded");
  ((CheckBox)Field(window,"storeTemporary")).IsChecked=true;
  ((ComboBox)Field(window,"scvLimit")).SelectedIndex=3;
  ((ComboBox)Field(window,"scvMemory")).SelectedIndex=2;
  var standalone=ConfirmOffscreen(window);
  Check(standalone.ScvOnly && standalone.ExportScv && standalone.OutputPath==target && standalone.StoreTemporaryPackage,"SCV only request");
  Check(!standalone.IncludeSystemTree && !standalone.IncludeSpaceTree && !standalone.IncludeDisciplineTree && !standalone.IncludeGrids,"no BV-only trees or grids in SCV staging");
  Check(!standalone.Include2DViews && standalone.Views2D.Count==0,"DWG attachment list excluded");
  Check(standalone.ScvOutputLimit==2147483648L && standalone.ScvMemoryLimit==4294967296L,"manual conversion caps");
  string stage=standalone.CreatePackagePath();
  Check(stage!=sibling && stage!=standalone.CreatePackagePath() && Path.GetExtension(stage)==".zip" && File.ReadAllText(sibling)=="keep me","isolated staging destination");
  Check(Path.GetFileName(stage)=="standalone.zip" && Path.GetDirectoryName(stage)!=output,"stage uses model name in an isolated folder");
  string folder=Path.GetDirectoryName(stage);
  ExportOptions.PrepareStage(stage);File.WriteAllText(stage,"temporary");
  Check(ExportOptions.ClearStage(ref stage,true)=="" && !Directory.Exists(folder) && File.ReadAllText(sibling)=="keep me","successful conversion cleans only owned ZIP");
  stage=ExportOptions.PrepareStage(standalone.CreatePackagePath());
  folder=Path.GetDirectoryName(stage);
  Check(ExportOptions.ClearStage(ref stage,false)=="" && !Directory.Exists(folder),"cancelled export removes the empty folder");
  stage=ExportOptions.PrepareStage(standalone.CreatePackagePath());
  var unrelated=Path.Combine(Path.GetDirectoryName(stage),"other.txt");File.WriteAllText(unrelated,"untouched");File.WriteAllText(stage,"ours");
  Check(ExportOptions.ClearStage(ref stage,true).Length>0 && File.ReadAllText(unrelated)=="untouched","cleanup reports non-empty folder without removing unrelated files");
  var preset=type.GetMethod("ApplyPreset",BindingFlags.NonPublic|BindingFlags.Instance);
  preset.Invoke(window,new object[]{1});
  var fine=ConfirmOffscreen(window);
  Check(!fine.OptimizeMeshes && fine.FullEngineeringProperties && fine.IncludeTextures && fine.BinaryGeometry && fine.ScvOnly && !fine.TessellationLevel.HasValue,"fine preset");
  preset.Invoke(window,new object[]{2});
  var preview=ConfirmOffscreen(window);
  Check(!preview.IncludeTextures && preview.TessellationLevel==4 && !preview.FullEngineeringProperties && preview.ScvOnly,"explicit preview preset");
  preset.Invoke(window,new object[]{0});
  Check(ConfirmOffscreen(window).IncludeTextures,"balanced presets restore textures");
  ((ComboBox)Field(window,"scvLimit")).SelectedIndex=0;
  ((ComboBox)Field(window,"scvMemory")).SelectedIndex=0;
  RefreshForecast(window,false);
  Render(window,Path.Combine(output,"SCV-only.png"),770,790,false);
  adv.IsExpanded=true;Render(window,Path.Combine(output,"SCV-advanced.png"),770,790,true);
  format.SelectedIndex=0;
  ((TextBox)Field(window,"modelName")).Text="fixture-not-exported";
  Check(!ConfirmOffscreen(window).StoreTemporaryPackage,"ZIP never stores uncompressed by preset");
  RefreshForecast(window,false);
  Render(window,args[0],770,790,false);
  Render(window,Path.Combine(output,"BV-export-options-compact.png"),650,488,false);
  Render(window,Path.Combine(output,"BV-export-options-compact-bottom.png"),650,488,true);
  File.WriteAllText(Path.Combine(output,"report.json"),"{\"result\":\"PASS\",\"checks\":"+checks+",\"uiShown\":false,\"revitStarted\":false,\"zipWritten\":false,\"confirmHandlerTested\":true,\"productionForecastEngineTested\":true,\"productionForecastProbeTested\":true,\"historyIsolatedToFixtureOutput\":true}");
  Console.WriteLine("Passed "+checks+" UI/validation assertions; rendered without showing a window.");
 }
}
