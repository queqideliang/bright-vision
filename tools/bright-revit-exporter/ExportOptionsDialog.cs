using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BrightVision.Export;
using Autodesk.Revit.DB;
using Forms = System.Windows.Forms;
using RevitView = Autodesk.Revit.DB.View;
using Grid = System.Windows.Controls.Grid;
using Panel = System.Windows.Controls.Panel;
using UIDocument = Autodesk.Revit.UI.UIDocument;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace BrightVision.Revit
{
    internal static class ExportOptionsDialog
    {
        internal static ExportOptions Show(UIDocument document, IntPtr ownerHandle)
        {
            List<View3D> views = new List<View3D>();
            foreach (View3D view in new FilteredElementCollector(document.Document).OfClass(typeof(View3D)))
            {
                if (view.IsTemplate) continue;
                views.Add(view);
            }
            views.Sort(delegate(View3D a, View3D b) { return StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name); });
            if (views.Count == 0)
            {
                TaskDialog.Show("BV 导出", "工程中没有可导出的非模板三维视图。请先创建三维视图。");
                return null;
            }
            OptionsWindow window = new OptionsWindow(document, views, null);
            try
            {
                if (ownerHandle != IntPtr.Zero) new WindowInteropHelper(window).Owner = ownerHandle;
            }
            catch (InvalidOperationException) { }
            return window.ShowDialog() == true ? window.Options : null;
        }

        private static bool CanExport2D(RevitView view)
        {
            if (!view.CanBePrinted) return false;
            // Explicitly limit this list to model/drafting views accepted by
            // the DWG workflow. Sheets/schedules/templates are not selected
            // implicitly, and adding a new view type requires an export check.
            string type = view.ViewType.ToString();
            return type == "FloorPlan" || type == "CeilingPlan" || type == "Elevation" || type == "Section"
                || type == "Detail" || type == "EngineeringPlan" || type == "AreaPlan" || type == "DraftingView";
        }

        private sealed class OptionsWindow : Window
        {
            private readonly TextBox modelName = new TextBox();
            private readonly TextBox outputFolder = new TextBox();
            private readonly ComboBox viewPicker = new ComboBox();
            private readonly CheckBox fullEngineeringProperties = new CheckBox();
            private readonly ComboBox format = new ComboBox();
            private readonly ComboBox scvMemory = new ComboBox();
            private readonly ComboBox scvLimit = new ComboBox();
            private readonly CheckBox storeTemporary = new CheckBox();
            private readonly TextBlock scvScope = new TextBlock();
            private readonly TextBlock footerNote = new TextBlock();
            private readonly Expander advanced = new Expander();
            private bool ScvOnly { get { return format.SelectedIndex == 2; } }
            private bool ExportScv { get { return format.SelectedIndex > 0; } }
            private readonly CheckBox textures = new CheckBox();
            private readonly CheckBox systems = new CheckBox();
            private readonly CheckBox spaces = new CheckBox();
            private readonly CheckBox disciplines = new CheckBox();
            private readonly CheckBox cad = new CheckBox();
            private readonly CheckBox grids = new CheckBox();
            private readonly CheckBox drawings = new CheckBox();
            private readonly CheckBox fastCompression = new CheckBox();
            private readonly CheckBox optimizeMeshes = new CheckBox();
            private readonly CheckBox reuseInstances = new CheckBox();
            private readonly CheckBox binaryGeometry = new CheckBox();
            private readonly ComboBox tessellation = new ComboBox();
            private readonly ComboBox capacityPicker = new ComboBox();
            private static readonly long[] CapacityGiB = { 4, 8, 16, 32, 64, 128 };
            private readonly TextBlock drawingSummary = new TextBlock();
            private readonly TextBlock targetSummary = new TextBlock();
            private readonly TextBlock forecastTitle = new TextBlock();
            private readonly TextBlock forecastDetail = new TextBlock();
            private readonly Dictionary<string, RevitForecastProbe> forecastProbes = new Dictionary<string, RevitForecastProbe>();
            private readonly IList<ExportForecastSample> forecastHistory;
            private bool forecastInitialized, forecastClosed, forecastRecount;
            private int forecastRevision;
            private readonly Button drawingSelect = new Button();
            private List<RevitView> available2D;
            private readonly Document sourceDocument;
            private readonly List<ElementId> selected2D = new List<ElementId>();
            private readonly List<View3D> available3D;
            internal ExportOptions Options { get; private set; }

            internal OptionsWindow(UIDocument document, List<View3D> views, List<RevitView> views2D)
                : this(document, views, views2D, ExportForecastHistory.DefaultPath) { }

            internal OptionsWindow(UIDocument document, List<View3D> views, List<RevitView> views2D, string historyPath)
            {
                available3D = views; available2D = views2D; sourceDocument = document.Document;
                forecastHistory = ExportForecastHistory.Load(historyPath);
                Title = "BV 导出"; Icon = Branding.Icon(32);
                Width = 770; Height = 830; MinWidth = 650; MinHeight = 530;
                MaxHeight = Math.Max(530, SystemParameters.WorkArea.Height - 24);
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
                Background = Brushes.White;
                Foreground = ColorBrush(32, 47, 67);
                FontFamily = new FontFamily("Microsoft YaHei UI"); FontSize = 12;
                ShowInTaskbar = true;

                Grid layout = new Grid { Background = Brushes.White };
                layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(76) });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.RowDefinitions.Add(new RowDefinition());
                layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(66) });
                Content = layout;

                Border header = new Border { Background = ColorBrush(17, 35, 55), Padding = new Thickness(22, 12, 22, 12) };
                StackPanel headerRow = new StackPanel { Orientation = Orientation.Horizontal };
                headerRow.Children.Add(new System.Windows.Controls.Image { Source = Branding.Icon(32), Width = 38, Height = 38, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
                StackPanel headerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                headerText.Children.Add(new TextBlock { Text = "BV · 模型导出", Foreground = Brushes.White, FontSize = 19, FontWeight = FontWeights.SemiBold });
                headerText.Children.Add(new TextBlock { Text = "BRIGHT VISION", Foreground = ColorBrush(77, 221, 190), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
                headerRow.Children.Add(headerText); header.Child = headerRow; layout.Children.Add(header);

                Border forecastPanel = new Border { Background = ColorBrush(237, 247, 244), Padding = new Thickness(22, 10, 22, 10) };
                DockPanel forecastRow = new DockPanel(); forecastPanel.Child = forecastRow;
                Button refreshForecast = new Button { Content = "重新估算", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
                refreshForecast.Click += delegate { QueueForecast(true); };
                DockPanel.SetDock(refreshForecast, Dock.Right); forecastRow.Children.Add(refreshForecast);
                StackPanel forecastText = new StackPanel(); forecastRow.Children.Add(forecastText);
                forecastTitle.Text = "预计导出时间：正在统计所选视图…"; forecastTitle.FontSize = 15;
                forecastTitle.FontWeight = FontWeights.SemiBold; forecastTitle.TextWrapping = TextWrapping.Wrap;
                forecastDetail.Text = "按候选构件、图纸和格式估算；实际耗时受构件复杂度与磁盘速度影响。";
                forecastDetail.TextWrapping = TextWrapping.Wrap; forecastDetail.FontSize = 11; forecastDetail.Margin = new Thickness(0, 4, 0, 0);
                forecastDetail.Foreground = ColorBrush(82, 103, 114);
                forecastText.Children.Add(forecastTitle); forecastText.Children.Add(forecastDetail);
                Grid.SetRow(forecastPanel, 1); layout.Children.Add(forecastPanel);

                StackPanel body = new StackPanel { Margin = new Thickness(22, 16, 22, 16) };
                ScrollViewer scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
                Grid.SetRow(scroll, 2); layout.Children.Add(scroll);

                body.Children.Add(Label("模型名称"));
                modelName.Text = SafeInitialName(document.Document.Title);
                StyleInput(modelName); body.Children.Add(modelName);
                body.Children.Add(Label("三维视图", 14));
                viewPicker.MinHeight = 30;
                int selected = 0;
                for (int i = 0; i < views.Count; i++)
                {
                    viewPicker.Items.Add(views[i].Name);
                    if (views[i].Id.Equals(document.ActiveView.Id)) selected = i;
                }
                viewPicker.SelectedIndex = selected;
                body.Children.Add(viewPicker);
                body.Children.Add(new TextBlock { Text = "按所选视图的可见范围导出，不修改当前视图。", Foreground = ColorBrush(102, 117, 134), Margin = new Thickness(0, 5, 0, 0) });
                body.Children.Add(Label("导出格式", 12));
                format.Items.Add("BV ZIP    ·    查看、算量与归档");
                format.Items.Add("BV ZIP + SCV    ·    同名双文件");
                format.Items.Add("仅 SCV    ·    三维与属性，不保留中间 ZIP");
                format.SelectedIndex = 0; format.MinHeight = 31; body.Children.Add(format);
                scvScope.TextWrapping = TextWrapping.Wrap; scvScope.Foreground = ColorBrush(71, 96, 119);
                scvScope.Margin = new Thickness(0, 4, 0, 0); body.Children.Add(scvScope);
                body.Children.Add(Label("常用设置", 12));
                var presets = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
                foreach (string label in new[] { "大模型均衡", "精细交付", "快速预览" })
                {
                    var button = new Button { Content = label, Height = 30, Margin = new Thickness(0, 0, 6, 0) };
                    int index = presets.Children.Count;
                    button.Click += delegate { ApplyPreset(index); };
                    presets.Children.Add(button);
                }
                body.Children.Add(presets);
                body.Children.Add(new TextBlock { Text = "均衡保留视图可见属性；精细读取工程量并保留原网格；预览降低曲面细分且不带贴图。切换不改变导出格式。",
                    TextWrapping = TextWrapping.Wrap, Foreground = ColorBrush(94, 110, 127), Margin = new Thickness(0, 5, 0, 4) });
                fullEngineeringProperties.Content = "完整工程属性与工程量（BV 量算快照仅保存在 ZIP）";
                fullEngineeringProperties.IsChecked = ExportOptions.DefaultDialogFullEngineeringProperties;
                body.Children.Add(fullEngineeringProperties);
                var tuning = new StackPanel { Margin = new Thickness(3, 4, 3, 8) };
                advanced.Header = "高级设置    ·    网格、贴图、工程树、二维图纸、压缩和容量";
                advanced.FontSize = 13; advanced.Content = tuning; advanced.Margin = new Thickness(0, 12, 0, 0);
                body.Children.Add(advanced);
                tuning.Children.Add(Label("导出速度与网格", 4));
                tessellation.Items.Add("跟随 Revit（保留当前细分方式）");
                tessellation.Items.Add("标准细分（8）");
                tessellation.Items.Add("快速细分（4，曲面可能更粗）");
                tessellation.SelectedIndex = 0; tessellation.MinHeight = 30; tuning.Children.Add(tessellation);
                Border optimizationBorder = new Border { BorderBrush = ColorBrush(216, 224, 232), BorderThickness = new Thickness(1), Margin = new Thickness(0, 8, 0, 0) };
                StackPanel optimizationRows = new StackPanel(); optimizationBorder.Child = optimizationRows; tuning.Children.Add(optimizationBorder);
                AddOption(optimizationRows, optimizeMeshes, "优化曲面网格", "按 Revit 显示三角化减少曲面细分，贴图面保留原网格。", true, true);
                AddOption(optimizationRows, reuseInstances, "预分析重复实例（实验）", "额外扫描一遍模型，再跳过可复用实例；可能增加总耗时，默认关闭。", false, true);
                AddOption(optimizationRows, binaryGeometry, "二进制几何", "适用于当前 BV 网页版和桌面版。交付旧查看器时请取消勾选，导出兼容的 JSON 几何。", true, true);
                fastCompression.Content = "快速压缩（缩短 ZIP 与 SCV 压缩时间，文件可能更大）";
                fastCompression.IsChecked = true; fastCompression.Margin = new Thickness(0, 8, 0, 0); tuning.Children.Add(fastCompression);
                tuning.Children.Add(Label("单个 ZIP 容量上限（含转换暂存）", 12));
                ExportCapacityPolicy automaticCapacity = ExportCapacityPolicy.Create();
                capacityPicker.Items.Add("自动（本机 " + ExportCapacityPolicy.DisplayBytes(automaticCapacity.MaximumZipBytes) + (automaticCapacity.HardwareFallback ? "，未能读取内存" : "") + "）");
                foreach (long gib in CapacityGiB) capacityPicker.Items.Add(gib + " GiB");
                capacityPicker.SelectedIndex = 0; capacityPicker.MinHeight = 30; tuning.Children.Add(capacityPicker);
                tuning.Children.Add(new TextBlock { Text = "自动按物理内存选择；可手动提高。导出时持续检查磁盘空间并保留 1 GiB 余量。", TextWrapping = TextWrapping.Wrap, Foreground = ColorBrush(102, 117, 134), Margin = new Thickness(0, 5, 0, 0) });
                tuning.Children.Add(new TextBlock { Text = "关闭曲面优化时保留所选细分方式的原网格；开启时减少可优化面的显示网格细分，原生工程量不变。小网格仍会合并并精确复用重复顶点。大模型可取消快速压缩，以减小 ZIP；特大合模仍可分视图导出。", TextWrapping = TextWrapping.Wrap, Foreground = ColorBrush(102, 117, 134), Margin = new Thickness(0, 5, 0, 0) });
                tuning.Children.Add(Label("导出内容", 18));
                Border optionBorder = new Border { BorderBrush = ColorBrush(216, 224, 232), BorderThickness = new Thickness(1) };
                StackPanel rows = new StackPanel(); optionBorder.Child = rows; tuning.Children.Add(optionBorder);
                AddOption(rows, new CheckBox(), "几何信息", "所选视图中可见构件的三角网格", true, false);
                AddOption(rows, new CheckBox(), "构件信息", "构件标识、类别与楼层关系", true, false);
                AddOption(rows, textures, "贴图纹理", "本地漫反射贴图；缺失贴图会列入导出提示", true, true);
                AddOption(rows, systems, "系统树", "按 Revit 机电系统及其构件成员组织", true, true);
                AddOption(rows, spaces, "空间树", "房间 / 空间及 Revit 已提供的构件归属", true, true);
                AddOption(rows, disciplines, "专业树", "根据构件类别整理专业分组", true, true);
                AddOption(rows, cad, "CAD 几何", "所选视图中可见的 CAD 网格；不打包原 DWG", true, true);
                AddOption(rows, grids, "轴网", "轴线名称与曲线数据", false, true);
                AddOption(rows, drawings, "同时导出二维图纸（DWG）", "勾选后生成所选二维视图的 DWG 附件，可解压后在 CAD 软件中打开。", false, views2D == null || views2D.Count > 0);
                DockPanel drawingRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
                drawingSelect.Content = "选择二维图纸…"; drawingSelect.Padding = new Thickness(12, 5, 12, 5); drawingSelect.IsEnabled = false;
                drawingSelect.Click += SelectDrawings;
                DockPanel.SetDock(drawingSelect, Dock.Right); drawingRow.Children.Add(drawingSelect);
                drawingSummary.Text = views2D != null && views2D.Count == 0 ? "当前工程没有可导出的二维视图。" : "图纸导出已关闭";
                drawingSummary.VerticalAlignment = VerticalAlignment.Center; drawingSummary.Foreground = ColorBrush(102, 117, 134);
                drawingRow.Children.Add(drawingSummary); tuning.Children.Add(drawingRow);
                drawings.Checked += delegate { drawingSelect.IsEnabled = true; UpdateDrawingSummary(); };
                drawings.Unchecked += delegate { drawingSelect.IsEnabled = false; UpdateDrawingSummary(); };

                tuning.Children.Add(Label("SCV 转换预算", 14));
                foreach (string label in new[] { "内存自动（最多 16 GiB，按系统可用内存下调）", "内存最多 2 GiB", "内存最多 4 GiB", "内存最多 8 GiB" }) scvMemory.Items.Add(label);
                foreach (string label in new[] { "输出上限按 ZIP32 格式（小于 4 GiB）", "输出最多 512 MiB", "输出最多 1 GiB", "输出最多 2 GiB" }) scvLimit.Items.Add(label);
                foreach (ComboBox control in new[] { scvMemory, scvLimit })
                { control.SelectedIndex = 0; control.MinHeight = 30; control.Margin = new Thickness(0, 3, 0, 5); tuning.Children.Add(control); }
                storeTemporary.Content = "仅 SCV 加速暂存（跳过中间压缩，建议使用空间充足的本地 SSD）";
                tuning.Children.Add(storeTemporary);
                tuning.Children.Add(new TextBlock { Text = "SCV 与单个未压缩条目受格式限制；内存不足时请分视图导出。不会为满足容量限制自动减少几何或属性。",
                    TextWrapping = TextWrapping.Wrap, Foreground = ColorBrush(84, 104, 121), Margin = new Thickness(0, 6, 0, 0) });
                body.Children.Add(Label("导出文件夹", 14));
                Grid folderRow = new Grid(); folderRow.ColumnDefinitions.Add(new ColumnDefinition()); folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                outputFolder.Text = InitialDirectory(document.Document.PathName);
                StyleInput(outputFolder); folderRow.Children.Add(outputFolder);
                Button browse = new Button { Content = "浏览…", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 0, 0, 0) };
                browse.Click += BrowseFolder; Grid.SetColumn(browse, 1); folderRow.Children.Add(browse); body.Children.Add(folderRow);
                targetSummary.TextWrapping = TextWrapping.Wrap; targetSummary.Foreground = ColorBrush(102, 117, 134); targetSummary.Margin = new Thickness(0, 7, 0, 0);
                body.Children.Add(targetSummary);
                modelName.TextChanged += delegate { UpdateTarget(); }; outputFolder.TextChanged += delegate { UpdateTarget(); };
                format.SelectionChanged += delegate { UpdateFormat(); };
                UpdateFormat();

                Border footer = new Border { Background = ColorBrush(245, 247, 250), BorderBrush = ColorBrush(225, 231, 237), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(22, 13, 22, 13) };
                DockPanel footerRow = new DockPanel(); footer.Child = footerRow; Grid.SetRow(footer, 3); layout.Children.Add(footer);
                StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal };
                Button cancel = new Button { Content = "取消", Width = 82, Height = 32, IsCancel = true, Margin = new Thickness(0, 0, 10, 0) };
                Button export = new Button { Content = "开始导出", Width = 100, Height = 32, IsDefault = true, Background = ColorBrush(36, 104, 184), Foreground = Brushes.White, BorderBrush = ColorBrush(36, 104, 184) };
                export.Click += Confirm; buttons.Children.Add(cancel); buttons.Children.Add(export); DockPanel.SetDock(buttons, Dock.Right); footerRow.Children.Add(buttons);
                footerNote.VerticalAlignment = VerticalAlignment.Center; footerNote.Foreground = ColorBrush(80, 101, 122); footerRow.Children.Add(footerNote);
                foreach (CheckBox option in new[] { fullEngineeringProperties, storeTemporary, textures, systems, spaces, disciplines, cad, grids, drawings, fastCompression, optimizeMeshes, reuseInstances, binaryGeometry })
                { option.Checked += delegate { UpdateTarget(); QueueForecast(false); }; option.Unchecked += delegate { UpdateTarget(); QueueForecast(false); }; }
                viewPicker.SelectionChanged += delegate { QueueForecast(false); };
                tessellation.SelectionChanged += delegate { UpdateTarget(); QueueForecast(false); };
                capacityPicker.SelectionChanged += delegate { QueueForecast(false); };
                forecastInitialized = true;
                Loaded += delegate { QueueForecast(false); };
                Closed += delegate { forecastClosed = true; forecastRevision++; };
            }

            private void ApplyPreset(int preset)
            {
                bool preview = preset == 2;
                // No silent scope changes: CAD, drawings, trees, grids and format stay as selected.
                fullEngineeringProperties.IsChecked = preset == 1;
                textures.IsChecked = !preview;
                tessellation.SelectedIndex = preview ? 2 : 0;
                optimizeMeshes.IsChecked = preset != 1;
                binaryGeometry.IsChecked = true;
                fastCompression.IsChecked = true;
                reuseInstances.IsChecked = false;
                UpdateTarget();
            }

            private void UpdateFormat()
            {
                foreach (CheckBox option in new[] { systems, spaces, disciplines, grids }) option.IsEnabled = !ScvOnly;
                drawings.IsEnabled = !ScvOnly && (available2D == null || available2D.Count > 0);
                drawingSelect.IsEnabled = !ScvOnly && drawings.IsChecked == true;
                scvMemory.IsEnabled = scvLimit.IsEnabled = ExportScv;
                storeTemporary.IsEnabled = ScvOnly;
                scvScope.Text = ScvOnly ? "仅交付三维与属性明细。需要二维附件、工程树或计量快照请选双文件。转换时暂存 ZIP，结束后清理。同名 ZIP 不受影响。"
                    : ExportScv ? "二维 DWG、工程树与计量快照保留在 ZIP。转换取消或失败时仍可使用 ZIP。"
                    : "按当前视图输出 BV 模型包。需要 SCV 时请在上方选择双文件或仅 SCV。";
                UpdateDrawingSummary();
                UpdateTarget();
            }

            private void Confirm(object sender, RoutedEventArgs e)
            {
                string name = modelName.Text.Trim();
                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".scv", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
                if (!ValidFileName(name)) { ShowError("请输入有效的模型名称，不要包含路径或文件名保留字符。"); return; }
                string directory;
                if (!Path.IsPathRooted(outputFolder.Text.Trim())) { ShowError("请输入完整的导出文件夹路径，或点击浏览选择文件夹。"); return; }
                try { directory = Path.GetFullPath(outputFolder.Text.Trim()); }
                catch (Exception error) { if (!(error is ArgumentException) && !(error is NotSupportedException) && !(error is PathTooLongException)) throw; ShowError("导出文件夹路径无效。"); return; }
                if (!Directory.Exists(directory)) { ShowError("导出文件夹不存在，请选择或创建一个文件夹。"); return; }
                if (viewPicker.SelectedIndex < 0 || viewPicker.SelectedIndex >= available3D.Count) { ShowError("请选择要导出的三维视图。"); return; }
                if (!ScvOnly && drawings.IsChecked == true && selected2D.Count == 0) { ShowError("已勾选二维视图，请先选择要打包的视图。"); return; }
                string output = Path.Combine(directory, name + ".zip");
                string scvOutput = Path.ChangeExtension(output, ".scv");
                if (ExportScv && (File.Exists(scvOutput) || Directory.Exists(scvOutput)))
                { ShowError("SCV 目标已存在，请更改模型名称或导出文件夹。已有 SCV 不会被覆盖：\n" + scvOutput); return; }
                if (!ScvOnly && File.Exists(output) && MessageBox.Show(this, "目标文件已存在，导出成功后将替换：\n" + output, "BV 导出", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                Options = ReadOptions(name, ScvOnly ? scvOutput : output);
                AttachForecast(Options, false);
                DialogResult = true;
            }

            private ExportOptions ReadOptions(string name, string output)
            {
                return new ExportOptions { ModelName = name, OutputPath = output, View = available3D[viewPicker.SelectedIndex],
                    FullEngineeringProperties = fullEngineeringProperties.IsChecked == true,
                    ExportScv = ExportScv, ScvOnly = ScvOnly, StoreTemporaryPackage = ScvOnly && storeTemporary.IsChecked == true,
                    ScvOutputLimit = scvLimit.SelectedIndex <= 0 ? ExportOptions.ScvMaximumOutputBytes : (512L << (scvLimit.SelectedIndex-1)) * 1024 * 1024,
                    ScvMemoryLimit = scvMemory.SelectedIndex <= 0 ? ExportOptions.ScvMemoryBytes : (1L << scvMemory.SelectedIndex) * ExportCapacityPolicy.GiB,
                    IncludeTextures = textures.IsChecked == true, IncludeSystemTree = !ScvOnly && systems.IsChecked == true,
                    IncludeSpaceTree = !ScvOnly && spaces.IsChecked == true, IncludeDisciplineTree = !ScvOnly && disciplines.IsChecked == true,
                    IncludeCadLinks = cad.IsChecked == true, IncludeGrids = !ScvOnly && grids.IsChecked == true, Include2DViews = !ScvOnly && drawings.IsChecked == true,
                    FastCompression = fastCompression.IsChecked == true, TessellationLevel = tessellation.SelectedIndex == 1 ? (int?)8 : tessellation.SelectedIndex == 2 ? (int?)4 : null,
                    OptimizeMeshes = optimizeMeshes.IsChecked == true, ReuseInstances = reuseInstances.IsChecked == true,
                    BinaryGeometry = binaryGeometry.IsChecked == true,
                    MaximumZipBytes = capacityPicker.SelectedIndex <= 0 ? (long?)null : CapacityGiB[capacityPicker.SelectedIndex - 1] * ExportCapacityPolicy.GiB,
                    Views2D = ScvOnly ? new List<ElementId>() : new List<ElementId>(selected2D) };
            }

            private void QueueForecast(bool recount)
            {
                if (!forecastInitialized || forecastClosed) return;
                forecastRecount |= recount;
                int revision = ++forecastRevision;
                forecastTitle.Text = "预计导出时间：正在估算…";
                // This dispatcher belongs to the modal Revit command thread.
                // Revit objects never enter the independent progress-window STA.
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate {
                    if (forecastClosed || revision != forecastRevision) return;
                    bool refresh = forecastRecount; forecastRecount = false;
                    RefreshForecast(refresh);
                }));
            }

            private RevitForecastProbe AttachForecast(ExportOptions options, bool recount)
            {
                try
                {
                    string key = options.View.Id.ToString();
                    RevitForecastProbe probe;
                    if (recount || !forecastProbes.TryGetValue(key, out probe))
                    { probe = RevitExportForecast.Capture(sourceDocument, options.View); forecastProbes[key] = probe; }
                    options.ForecastRequest = RevitExportForecast.CreateRequest(sourceDocument, options, probe);
                    options.ForecastEstimate = ExportForecast.Calculate(options.ForecastRequest, forecastHistory);
                    return probe;
                }
                catch (Exception error)
                {
                    options.ForecastEstimate = ExportForecast.Unavailable("预估读取失败（" + error.GetType().Name + "）："
                        + error.Message + " 可重新估算。");
                    return null;
                }
            }

            private void RefreshForecast(bool recount)
            {
                if (forecastClosed || viewPicker.SelectedIndex < 0 || viewPicker.SelectedIndex >= available3D.Count) return;
                ExportOptions options = ReadOptions(null, null);
                RevitForecastProbe probe = AttachForecast(options, recount);
                ExportForecastEstimate estimate = options.ForecastEstimate;
                forecastTitle.Text = estimate != null && estimate.IsAvailable ? "预计导出时间：" + estimate.RangeText : "预计导出时间：暂时无法估算";
                forecastDetail.Text = (probe == null ? "无法读取预估信息，仍可继续导出。" : probe.Summary)
                    + " · DWG " + (options.Include2DViews ? options.Views2D.Count : 0) + " 张"
                    + (options.ScvOnly ? " · 仅 SCV" : options.ExportScv ? " · 含 SCV 转换" : " · BV ZIP")
                    + "\n" + (estimate == null ? "可点击“重新估算”重试。" : estimate.BasisText);
            }

            private void ShowError(string message) { MessageBox.Show(this, message, "BV 导出", MessageBoxButton.OK, MessageBoxImage.Information); }
            private void BrowseFolder(object sender, RoutedEventArgs e)
            {
                using (Forms.FolderBrowserDialog dialog = new Forms.FolderBrowserDialog())
                {
                    dialog.Description = "选择 BV 模型 ZIP 的保存文件夹";
                    if (Directory.Exists(outputFolder.Text)) dialog.SelectedPath = outputFolder.Text;
                    dialog.ShowNewFolderButton = true;
                    if (dialog.ShowDialog(new DialogOwner(new WindowInteropHelper(this).Handle)) == Forms.DialogResult.OK) outputFolder.Text = dialog.SelectedPath;
                }
            }
            private void UpdateTarget()
            {
                string name = modelName.Text.Trim();
                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".scv", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
                footerNote.Text = (fullEngineeringProperties.IsChecked == true ? "完整属性" : "可见属性")
                    + (textures.IsChecked == true ? "  ·  含贴图" : "  ·  无贴图")
                    + (tessellation.SelectedIndex == 2 ? "  ·  快速细分" : optimizeMeshes.IsChecked == true ? "  ·  网格优化" : "  ·  原始网格");
                string stem = outputFolder.Text.Trim().TrimEnd('\\', '/') + Path.DirectorySeparatorChar + name;
                targetSummary.Text = ScvOnly ? "SCV：" + stem + ".scv" : "BV ZIP：" + stem + ".zip" + (ExportScv ? "\nSCV：" + stem + ".scv" : "");
            }

            private void UpdateDrawingSummary()
            {
                drawingSummary.Text = ScvOnly ? "仅 SCV 不导出二维图纸" : drawings.IsChecked != true ? "图纸导出已关闭"
                    : selected2D.Count == 0 ? "请选择要生成的二维图纸" : "将生成 " + selected2D.Count + " 个二维视图的 DWG 附件";
                QueueForecast(false);
            }

            private void LoadDrawingViews()
            {
                if (available2D != null) return;
                List<RevitView> candidates = new List<RevitView>();
                foreach (RevitView view in new FilteredElementCollector(sourceDocument).OfClass(typeof(RevitView)))
                    if (!(view is View3D) && !view.IsTemplate && CanExport2D(view)) candidates.Add(view);
                candidates.Sort(delegate(RevitView a, RevitView b) { return StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name); });
                available2D = candidates;
            }

            private void SelectDrawings(object sender, RoutedEventArgs e)
            {
                if (drawings.IsChecked != true) return;
                try { LoadDrawingViews(); }
                catch (Exception error) { ShowError("无法读取二维视图：" + error.Message); return; }
                if (available2D.Count == 0)
                {
                    drawings.IsChecked = false; drawings.IsEnabled = false;
                    drawingSummary.Text = "当前工程没有可导出的二维视图。";
                    return;
                }
                Window picker = new Window { Title = "BV · 选择二维视图", Icon = Branding.Icon(32), Owner = this, Width = 530, Height = Math.Min(570, MaxHeight), MinHeight = 300,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontFamily = FontFamily, FontSize = 12, Background = Brushes.White };
                Grid grid = new Grid { Margin = new Thickness(16) };
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); grid.RowDefinitions.Add(new RowDefinition()); grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.Children.Add(new TextBlock { Text = "选择需要随 ZIP 打包的 DWG 视图", Margin = new Thickness(0, 0, 0, 10) });
                StackPanel list = new StackPanel(); List<CheckBox> checks = new List<CheckBox>();
                foreach (RevitView view in available2D)
                {
                    CheckBox check = new CheckBox { Content = view.Name + "  (" + view.ViewType + ")", IsChecked = selected2D.Contains(view.Id), Margin = new Thickness(4, 5, 4, 5) };
                    checks.Add(check); list.Children.Add(check);
                }
                ScrollViewer scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; Grid.SetRow(scroll, 1); grid.Children.Add(scroll);
                StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
                Button cancel = new Button { Content = "取消", Width = 80, Height = 30, IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
                Button accept = new Button { Content = "确定", Width = 80, Height = 30, IsDefault = true };
                accept.Click += delegate { picker.DialogResult = true; }; actions.Children.Add(cancel); actions.Children.Add(accept); Grid.SetRow(actions, 2); grid.Children.Add(actions); picker.Content = grid;
                if (picker.ShowDialog() == true)
                {
                    selected2D.Clear();
                    for (int i = 0; i < checks.Count; i++) if (checks[i].IsChecked == true) selected2D.Add(available2D[i].Id);
                    UpdateDrawingSummary();
                }
            }
        }

        private sealed class DialogOwner : Forms.IWin32Window
        {
            private readonly IntPtr handle;
            internal DialogOwner(IntPtr value) { handle = value; }
            public IntPtr Handle { get { return handle; } }
        }

        private static Brush ColorBrush(byte r, byte g, byte b) { return new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b)); }
        private static TextBlock Label(string text) { return Label(text, 0); }
        private static TextBlock Label(string text, int top) { return new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 7) }; }
        private static void StyleInput(TextBox input) { input.MinHeight = 30; input.Padding = new Thickness(6, 4, 6, 4); input.VerticalContentAlignment = VerticalAlignment.Center; }
        private static void AddOption(Panel rows, CheckBox check, string title, string description, bool enabledByDefault, bool editable)
        {
            Grid row = new Grid { Margin = new Thickness(10, 0, 10, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(174) }); row.ColumnDefinitions.Add(new ColumnDefinition());
            check.Content = title; check.IsChecked = enabledByDefault; check.IsEnabled = editable; check.VerticalAlignment = VerticalAlignment.Center; check.Margin = new Thickness(0, 8, 8, 8);
            row.Children.Add(check);
            TextBlock note = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Foreground = ColorBrush(102, 117, 134), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 6) };
            Grid.SetColumn(note, 1); row.Children.Add(note); rows.Children.Add(new Border { Child = row, BorderBrush = ColorBrush(232, 237, 242), BorderThickness = new Thickness(0, 0, 0, 1) });
        }
        private static string InitialDirectory(string path)
        {
            try { if (!String.IsNullOrWhiteSpace(path) && File.Exists(path)) { string folder = Path.GetDirectoryName(path); if (Directory.Exists(folder)) return folder; } }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }
        private static string SafeInitialName(string title)
        {
            string name = String.IsNullOrWhiteSpace(title) ? "模型" : title;
            foreach (char invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
            name = name.Trim().TrimEnd('.');
            return ValidFileName(name) ? name : "模型";
        }
        private static bool ValidFileName(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 128 || name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            string stem = name.Split('.')[0].ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL") return false;
            if (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] >= '0' && stem[3] <= '9') return false;
            return true;
        }
    }
}
