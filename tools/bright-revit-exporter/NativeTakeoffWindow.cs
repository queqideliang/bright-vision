using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Binding = System.Windows.Data.Binding;
using System.Windows.Interop;
using System.Windows.Input;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BrightVision.Civil;
using Microsoft.Win32;
using Panel = System.Windows.Controls.Panel;
using Combo = System.Windows.Controls.ComboBox;
using Button = System.Windows.Controls.Button;

namespace BrightVision.Revit
{
    [Transaction(TransactionMode.ReadOnly)]
    public sealed class NativeTakeoffCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var ui = data.Application.ActiveUIDocument;
            if (ui == null || ui.Document.IsFamilyDocument) return Result.Cancelled;
            try {
                var window = new NativeTakeoffWindow(ui);
                var handle = Process.GetCurrentProcess().MainWindowHandle;
                if (handle != IntPtr.Zero) new WindowInteropHelper(window).Owner=handle;
                window.ShowDialog();
                if (window.FocusItems != null) {
                    var ids=CivilQuantityCommand.ResolveFocus(ui.Document,window.FocusItems);
                    ui.Selection.SetElementIds(ids);
                    try { ui.ShowElements(ids); }
                    catch (Autodesk.Revit.Exceptions.InvalidOperationException) { TaskDialog.Show("BRIGHT VISION","已选中构件。请在可显示它们的模型视图中查看。"); }
                }
                return Result.Succeeded;
            } catch (Exception ex) { message=ex.Message; return Result.Failed; }
        }
    }
    internal sealed class NativeTakeoffWindow : Window
    {
        private readonly UIDocument ui;
        private readonly Combo discipline=new Combo(), scope=new Combo(), levels=new Combo(), categories=new Combo(), grouping=new Combo(), language=new Combo();
        private readonly DataGrid details=Table(), totals=Table();
        private readonly TextBlock status=new TextBlock { Margin=new Thickness(5), TextWrapping=TextWrapping.Wrap };
        private readonly Button export=new Button(), json=new Button();
        private NativeTakeoff snapshot;
        internal List<CivilElementRecord> FocusItems;
        private sealed class GridRow
        {
            public string[] Cells { get; set; }
            internal List<TakeoffItem> Items;
        }
        internal NativeTakeoffWindow(UIDocument document)
        {
            ui=document; Title="BRIGHT VISION · Revit 原生工程量"; Width=1180; Height=740; MinWidth=760; MinHeight=480; WindowStartupLocation=WindowStartupLocation.CenterOwner;
            var root=new DockPanel {Margin=new Thickness(14)}; Content=root;
            var filters=new WrapPanel(); DockPanel.SetDock(filters,Dock.Top); root.Children.Add(filters);
            Choice(filters,"专业",discipline,new object[]{"土建","机电"},85);
            Choice(filters,"范围",scope,new object[]{"整个模型","当前选择"},105);
            using (var collector=new FilteredElementCollector(ui.Document).OfClass(typeof(Level))) {
                Choice(filters,"楼层",levels,new object[]{"全部楼层"}.Concat(collector.Cast<Level>().OrderBy(l=>l.ProjectElevation).Select(l=>(object)new CivilChoice { Id=l.UniqueId,Label=l.Name })).ToArray(),140);
            }
            Choice(filters,"类别",categories,new object[0],150); FillCategories();
            var calculate=new Button{Content="计算工程量",Margin=new Thickness(8,18,3,2),Padding=new Thickness(10,4,10,4)};
            filters.Children.Add(calculate); calculate.Click+=delegate { Guard(Read); };
            var actions=new WrapPanel(); DockPanel.SetDock(actions,Dock.Top); root.Children.Add(actions);
            Choice(actions,"汇总依据",grouping,TakeoffTables.GroupZh.Cast<object>().ToArray(),110); grouping.SelectedIndex=1;
            Choice(actions,"PDF 语言",language,new object[]{"中文","English"},105);
            ActionButton(actions,export,"导出 PDF",delegate{ Save(true); }); ActionButton(actions,json,"导出工程量 JSON",delegate{ Save(false); });
            DockPanel.SetDock(status,Dock.Bottom); root.Children.Add(status);
            var tabs=new TabControl(); root.Children.Add(tabs);
            tabs.Items.Add(new TabItem{Header="工程量汇总",Content=totals}); tabs.Items.Add(new TabItem{Header="构件明细",Content=details});
            details.MouseDoubleClick+=FocusRow; totals.MouseDoubleClick+=FocusRow;
            discipline.SelectionChanged+=delegate{ FillCategories(); InvalidateResult(); };
            scope.SelectionChanged+=delegate{ InvalidateResult(); }; categories.SelectionChanged+=delegate{ InvalidateResult(); }; levels.SelectionChanged+=delegate{ InvalidateResult(); };
            grouping.SelectionChanged+=delegate{ if(snapshot!=null) ShowSummary(); };
            InvalidateResult();
        }
        private void FillCategories()
        {
            categories.ItemsSource=new object[]{"全部类别"}.Concat(NativeTakeoff.Categories.Where(c=>c.Mep==(discipline.SelectedIndex==1)).Cast<object>()).ToList();
            categories.SelectedIndex=0;
        }
        private void InvalidateResult()
        {
            snapshot=null; totals.ItemsSource=null; details.ItemsSource=null; export.IsEnabled=json.IsEnabled=false;
            status.Text="确认范围后点击“计算工程量”。双击明细或汇总行可选中并定位来源构件。";
        }
        private static DataGrid Table()
        { return new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,EnableRowVirtualization=true,EnableColumnVirtualization=true,SelectionMode=DataGridSelectionMode.Single,HeadersVisibility=DataGridHeadersVisibility.Column}; }
        private static void Choice(Panel row,string label,Combo control,object[] choices,int width)
        {
            var stack=new StackPanel{Margin=new Thickness(4)}; row.Children.Add(stack); stack.Children.Add(new TextBlock{Text=label}); stack.Children.Add(control);
            control.Width=width; control.ItemsSource=choices; if(choices.Length!=0) control.SelectedIndex=0;
        }
        private void ActionButton(Panel row,Button btn,string label,Action action)
        { btn.Content=label; btn.Padding=new Thickness(10,4,10,4); btn.Margin=new Thickness(6,18,2,3); row.Children.Add(btn); btn.Click+=delegate{Guard(action);}; }
        private void Guard(Action action)
        {
            try{ Mouse.OverrideCursor=Cursors.Wait; action(); }
            catch(Exception ex){ System.Windows.MessageBox.Show(this,ex.Message,Title,MessageBoxButton.OK,MessageBoxImage.Warning); }
            finally{Mouse.OverrideCursor=null;}
        }
        private void Read()
        {
            InvalidateResult();
            var level=levels.SelectedItem as CivilChoice;
            snapshot=NativeTakeoff.Read(ui.Document,discipline.SelectedIndex==1,scope.SelectedIndex==1?ui.Selection.GetElementIds():null,
                level==null?null:ui.Document.GetElement(level.Id) as Level,categories.SelectedItem as TakeoffCategory);
            Bind(details,TakeoffTables.DetailHeaders(false),snapshot.Items.Select(i=>new GridRow{Cells=TakeoffTables.Detail(i,false),Items=new List<TakeoffItem>{i}}));
            ShowSummary(); export.IsEnabled=json.IsEnabled=true;
            status.Text=TakeoffTables.Scope(snapshot,false)+" · "+snapshot.Items.Count+" 个构件。— 表示无可用值。双击行定位。";
        }
        private void ShowSummary()
        {
            Bind(totals,TakeoffTables.SummaryHeaders(false),TakeoffTables.Summaries(snapshot,grouping.SelectedIndex,false).Select(s=>new GridRow{Cells=s.Cells,Items=s.Items}));
        }
        private static void Bind(DataGrid grid,string[] headers,IEnumerable<GridRow> rows)
        {
            grid.Columns.Clear();
            for(int n=0;n<headers.Length;n++) grid.Columns.Add(new DataGridTextColumn {Header=headers[n],Binding=new Binding("Cells["+n+"]"),Width=DataGridLength.Auto});
            grid.ItemsSource=rows.ToList();
        }
        private void FocusRow(object sender,MouseButtonEventArgs args)
        {
            var grid=(DataGrid)sender;
            if (ItemsControl.ContainerFromElement(grid,args.OriginalSource as DependencyObject) as DataGridRow == null) return;
            var row=grid.SelectedItem as GridRow; if(row==null) return;
            if(row.Items.Count>5000){status.Text="一次最多定位 5,000 个构件，请使用明细表或缩小范围。";return;}
            FocusItems=row.Items.Select(i=>i.Element).ToList(); Close();
        }
        private void Save(bool pdf)
        {
            if(snapshot==null) return;
            var picker=new SaveFileDialog{FileName=pdf?"工程量报告":"原生工程量",DefaultExt=pdf?".pdf":".json",Filter=pdf?"PDF (*.pdf)|*.pdf":"JSON (*.json)|*.json"};
            if(picker.ShowDialog(this)!=true) return;
            if(pdf) TakeoffTables.Pdf(snapshot,grouping.SelectedIndex,language.SelectedIndex==1,picker.FileName);
            else TakeoffTables.WriteData(snapshot,picker.FileName);
            status.Text="已保存 "+picker.FileName;
        }
    }
}
