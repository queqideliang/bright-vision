using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BrightVision.Civil;
using BrightVision.Export;
using BrightVision.Reports;

namespace BrightVision.Revit
{
    internal static class TakeoffTables
    {
        internal static readonly string[] GroupZh = {"楼层","类别","系统","类型","规格"};
        internal static readonly string[] GroupEn = {"Level","Category","System","Type","Specification"};
        internal static string N(double value) { return value>0 && value<0.0005 ? "<0.001" : value.ToString("0.###",CultureInfo.InvariantCulture); }
        private static string Cell(string text) { return String.IsNullOrWhiteSpace(text) ? "—" : text; }
        internal static string Value(CivilMetric metric) { return metric.Value.HasValue ? N(metric.Value.Value) : "—"; }
        internal static string Scope(NativeTakeoff r,bool en)
        {
            string domain = r.Mep ? (en ? "MEP" : "机电") : (en ? "Civil" : "土建");
            var cat = NativeTakeoff.Categories.FirstOrDefault(c => c.Id.ToString() == r.CategoryFilter);
            return String.Join(" · ", new[] {domain, r.Selection ? (en?"Selected elements":"选中构件") : (en?"Whole host model":"整个根模型"),
                String.IsNullOrEmpty(r.Level) ? null : (en?"Level ":"楼层 ")+r.Level,
                cat == null ? null : (en?cat.En:cat.Zh)}.Where(s => s != null));
        }
        private static Dictionary<string,object> Metric(CivilMetric m)
        { return PackageWriter.Fields("value",m.Value,"unit",m.Unit,"status",m.Status,"source",m.Source); }
        internal static void WriteData(NativeTakeoff r, string path)
        {
            var rows = r.Items.Select(i => { var e = i.Element;
                return PackageWriter.Fields("elementId",e.ElementId,"uniqueId",e.UniqueId,"category",i.Category.Id.ToString(),
                    "name",e.Name,"family",e.Family,"typeId",e.TypeId,"typeUniqueId",e.TypeUniqueId,"type",e.TypeName,
                    "levelId",e.LevelId,"levelUniqueId",e.LevelUniqueId,"level",e.LevelName,"levelSource",e.LevelSource,
                    "system",i.SystemName,"systemSource",i.SystemSource,"specification",i.Specification,"specificationSource",i.SpecificationSource,
                    "count",1,"countUnit","ea","length",Metric(e.Length),"area",Metric(e.Area),"volume",Metric(e.Volume)); });
            var stage=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)),".bv-"+Guid.NewGuid().ToString("N")+".json");
            try {
                using (var w = new StreamWriter(stage,false,new UTF8Encoding(false)))
                    Json.Write(w,PackageWriter.Fields("schema","BV.NativeTakeoff/1","documentScope",r.DocumentScope,"model",r.Model,
                        "project",r.Project,"projectNumber",r.ProjectNumber,"revit",r.RevitVersion,"capturedUtc",r.CapturedUtc,
                        "discipline",r.Mep?"mep":"civil","scope",r.Scope,"level",r.Level,"category",r.CategoryFilter,"excludedChildrenOrParents",r.SkippedSubcomponents,"elements",rows),0);
                if(File.Exists(path)) File.Replace(stage,path,null); else File.Move(stage,path);
            } finally { if(File.Exists(stage)) File.Delete(stage); }
        }
        internal sealed class Summary
        {
            internal List<TakeoffItem> Items;
            internal string Label;
            internal string[] Cells;
        }
        internal static IEnumerable<Summary> Summaries(NativeTakeoff r,int group,bool en)
        {
            foreach (var g in r.Items.GroupBy(i => i.GroupKey(group) ?? "",StringComparer.Ordinal).OrderBy(g => g.First().GroupLabel(group,en),StringComparer.Ordinal)) {
                var items = g.ToList();
                var cells = new List<string>{ Cell(items[0].GroupLabel(group,en)), items.Count.ToString(CultureInfo.InvariantCulture) };
                for (int dim=0;dim<3;dim++) {
                    int available=0; double sum=0, correction=0;
                    foreach (var i in items) {
                        var m = i.Metrics[dim]; if (!m.Value.HasValue) continue;
                        double delta=m.Value.Value-correction, next=sum+delta; correction=(next-sum)-delta; sum=next; available++;
                    }
                    cells.Add(available==0 ? "—" : N(sum)); cells.Add(available+"/"+items.Count);
                }
                yield return new Summary { Items=items,Label=cells[0],Cells=cells.ToArray() };
            }
        }
        internal static string[] SummaryHeaders(bool en)
        { return en ? new[]{"Group","Count (ea)","Length (m)","Coverage","Area (m²)","Coverage","Volume (m³)","Coverage"}
            : new[]{"分组","数量（个）","长度（m）","有值/总数","面积（m²）","有值/总数","体积（m³）","有值/总数"}; }
        internal static string[] DetailHeaders(bool en)
        { return en ? new[]{"Element ID","Category","Family / type","Level","System","Specification","Count (ea)","Length (m)","Area (m²)","Volume (m³)"}
            : new[]{"构件 ID","类别","族 / 类型","楼层","系统","规格","数量（个）","长度（m）","面积（m²）","体积（m³）"}; }
        internal static string[] Detail(TakeoffItem i,bool en)
        {
            var e=i.Element; return new[]{e.ElementId,en?i.Category.En:i.Category.Zh,Cell(i.GroupLabel(3,en)),Cell(e.LevelName),
                Cell(i.SystemName),Cell(i.Specification),"1",Value(e.Length),Value(e.Area),Value(e.Volume)};
        }
        internal static void Pdf(NativeTakeoff r,int group,bool en,string path)
        {
            var notes = new List<string>();
            notes.Add((en?"Project / number":"项目 / 编号")+"  "+Cell(r.Project)+" / "+Cell(r.ProjectNumber)+"     "+(en?"Model":"模型")+"  "+r.Model);
            notes.Add((en?"Scope":"统计范围")+"  "+Scope(r,en)+"    Revit "+r.RevitVersion+"    UTC "+r.CapturedUtc.Substring(0,19).Replace('T',' '));
            notes.Add((en?"Unique instances":"去重构件数")+"  "+r.Items.Count+"    "+(en?"Excluded nested instances or stacked wall parents":"排除的嵌套实例或叠层墙母件")+"  "+r.SkippedSubcomponents);
            notes.Add(en?"Host document only; all phases and design options in scope. Linked models are excluded. Count is one per native instance.":"仅统计根文档，范围内包含全部阶段及设计选项，不展开链接。每个原生实例计一个。");
            notes.Add(en?"Quantities come from Revit instance parameters in SI units. A dash means unavailable; totals include measured values only. Coverage is measured / total instances.":"工程量取自 Revit 实例参数并换算为公制。破折号表示无可用值；汇总仅累加有值构件，有值/总数显示覆盖率。");
            notes.Add(en?"Revit native quantity statistics. No bill-of-quantities, pricing or regional deduction rules have been validated.":"本报告属于 Revit 原生工程量统计。未验证清单、定额、计价或地区扣减规则。");
            notes.Add(en?"Size strings retain the model's native formatting; numeric size parameters are shown in mm. Unassigned levels, systems and sizes remain blank (—).":"规格文本保留模型原有格式，数值尺寸显示为 mm。缺少楼层、系统或规格时显示破折号。");
            var tables=new List<ReportTable>();
            tables.Add(new ReportTable { Title=(en?"Summary by ":"工程量汇总 · ")+(en?GroupEn[group]:GroupZh[group]),Columns=SummaryHeaders(en),ColumnPercent=new[]{23,8,12,10,12,10,15,10},Rows=Summaries(r,group,en).Select(s=>s.Cells) });
            tables.Add(new ReportTable { Title=en?"Element details":"构件明细",Columns=DetailHeaders(en),ColumnPercent=new[]{7,12,22,8,13,12,5,7,7,7},Rows=r.Items.Select(i=>Detail(i,en)) });
            var sources=r.Items.SelectMany(i => i.Metrics).GroupBy(m=>new{m.Unit,m.Source,m.Status}).OrderBy(g=>g.Key.Unit).ThenBy(g=>g.Key.Source).ThenBy(g=>g.Key.Status);
            tables.Add(new ReportTable { Title=en?"Quantity sources and missing data":"数量来源与缺失说明",Columns=en?new[]{"Unit","Revit built-in parameter","Status","Instances"}:new[]{"单位","Revit 内置参数","状态","构件数"},
                Rows=sources.Select(g=>new[]{g.Key.Unit,g.Key.Source,en?g.Key.Status:StatusZh(g.Key.Status),g.Count().ToString()}) });
            TableReportPdf.Export(new TableReport{Title=en?"Revit native quantity report":"Revit 原生工程量统计报告",Language=en?"en":"zh-CN",Notes=notes,Tables=tables},path);
        }
        private static string StatusZh(string s)
        { return s=="available"?"有值":s=="missing"?"参数不存在或未赋值":s=="invalid"?"类型或数值无效":"读取不可用"; }
    }
}
