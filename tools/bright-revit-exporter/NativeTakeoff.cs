using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Autodesk.Revit.DB;
using BrightVision.Civil;
using BrightVision.Export;

namespace BrightVision.Revit
{
    internal sealed class TakeoffCategory
    {
        internal readonly BuiltInCategory Id;
        internal readonly string En, Zh;
        internal readonly bool Mep;
        internal TakeoffCategory(BuiltInCategory id, string zh, string en, bool mep)
        { Id = id; Zh = zh; En = en; Mep = mep; }
        public override string ToString() { return Zh; }
    }

    internal sealed class TakeoffItem
    {
        internal CivilElementRecord Element;
        internal TakeoffCategory Category;
        internal string SystemName, SystemSource, Specification, SpecificationSource;
        internal string GroupKey(int group)
        {
            switch (group) {
                case 0: return Element.LevelUniqueId;
                case 1: return Category.Id.ToString();
                case 2: return SystemName;
                case 3: return Element.TypeUniqueId;
                default: return Specification;
            }
        }
        internal string GroupLabel(int group, bool english)
        {
            switch (group) {
                case 0: return Element.LevelName;
                case 1: return english ? Category.En : Category.Zh;
                case 2: return SystemName;
                case 3: return String.Join(" / ", new[] {Element.Family, Element.TypeName}.Where(s => !String.IsNullOrEmpty(s)));
                default: return Specification;
            }
        }
        internal CivilMetric[] Metrics { get { return new[] { Element.Length, Element.Area, Element.Volume }; } }
    }

    internal sealed class NativeTakeoff
    {
        internal string Project, ProjectNumber, Model, DocumentScope, CapturedUtc, RevitVersion, Scope, Level, CategoryFilter;
        internal bool Mep, Selection;
        internal int SkippedSubcomponents;
        internal List<TakeoffItem> Items = new List<TakeoffItem>();
        internal static readonly TakeoffCategory[] Categories = {
            new TakeoffCategory(BuiltInCategory.OST_Walls,"墙","Walls",false),
            new TakeoffCategory(BuiltInCategory.OST_StructuralFraming,"结构框架（含梁）","Structural framing (including beams)",false),
            new TakeoffCategory(BuiltInCategory.OST_Floors,"楼板","Floors",false),
            new TakeoffCategory(BuiltInCategory.OST_Columns,"建筑柱","Architectural columns",false),
            new TakeoffCategory(BuiltInCategory.OST_StructuralColumns,"结构柱","Structural columns",false),
            new TakeoffCategory(BuiltInCategory.OST_StructuralFoundation,"基础","Foundations",false),
            new TakeoffCategory(BuiltInCategory.OST_Doors,"门","Doors",false),
            new TakeoffCategory(BuiltInCategory.OST_Windows,"窗","Windows",false),
            new TakeoffCategory(BuiltInCategory.OST_Stairs,"楼梯","Stairs",false),
            new TakeoffCategory(BuiltInCategory.OST_PipeCurves,"管道","Pipes",true),
            new TakeoffCategory(BuiltInCategory.OST_FlexPipeCurves,"软管","Flex pipes",true),
            new TakeoffCategory(BuiltInCategory.OST_DuctCurves,"风管","Ducts",true),
            new TakeoffCategory(BuiltInCategory.OST_FlexDuctCurves,"软风管","Flex ducts",true),
            new TakeoffCategory(BuiltInCategory.OST_CableTray,"桥架","Cable trays",true),
            new TakeoffCategory(BuiltInCategory.OST_Conduit,"电线管","Conduits",true),
            new TakeoffCategory(BuiltInCategory.OST_PipeFitting,"管件","Pipe fittings",true),
            new TakeoffCategory(BuiltInCategory.OST_DuctFitting,"风管管件","Duct fittings",true),
            new TakeoffCategory(BuiltInCategory.OST_CableTrayFitting,"桥架配件","Cable tray fittings",true),
            new TakeoffCategory(BuiltInCategory.OST_ConduitFitting,"电线管配件","Conduit fittings",true),
            new TakeoffCategory(BuiltInCategory.OST_PipeAccessory,"管道附件（含阀门）","Pipe accessories (including valves)",true),
            new TakeoffCategory(BuiltInCategory.OST_DuctAccessory,"风管附件","Duct accessories",true),
            new TakeoffCategory(BuiltInCategory.OST_DuctTerminal,"风口","Air terminals",true),
            new TakeoffCategory(BuiltInCategory.OST_MechanicalEquipment,"机械设备","Mechanical equipment",true),
            new TakeoffCategory(BuiltInCategory.OST_ElectricalEquipment,"电气设备","Electrical equipment",true),
            new TakeoffCategory(BuiltInCategory.OST_PlumbingFixtures,"卫浴器具","Plumbing fixtures",true),
            new TakeoffCategory(BuiltInCategory.OST_PipeInsulations,"管道保温","Pipe insulation",true),
            new TakeoffCategory(BuiltInCategory.OST_DuctInsulations,"风管保温","Duct insulation",true)
        };
        private static readonly ConditionalWeakTable<Document,DocumentIdentityRecord> Identities = new ConditionalWeakTable<Document,DocumentIdentityRecord>();
        internal static string Id(ElementId id) { return RevitCivilQuantityReader.Id(id); }

        internal static NativeTakeoff Read(Document doc, bool mep, ICollection<ElementId> selection, Level level, TakeoffCategory category)
        {
            var project = doc.ProjectInformation;
            var report = new NativeTakeoff {
                Project = project == null ? "" : project.Name, ProjectNumber = project == null ? "" : project.Number,
                Model = doc.Title, RevitVersion = doc.Application.VersionNumber, Mep = mep, Selection = selection != null,
                CapturedUtc = DateTime.UtcNow.ToString("o",CultureInfo.InvariantCulture),
                Scope = selection == null ? "document" : "selection", Level = level == null ? "" : level.Name,
                CategoryFilter = category == null ? "" : category.Id.ToString()
            };
            report.DocumentScope = Identities.GetValue(doc,d => new DocumentIdentityRegistry().GetOrAdd(d,d.PathName,project == null ? "" : project.UniqueId,d.Title)).Scope;
            if (selection != null && selection.Count == 0) return report;
            var categories = Categories.Where(c => c.Mep == mep && (category == null || c.Id == category.Id)).ToDictionary(c => (long)c.Id);
            using (var filter = new ElementMulticategoryFilter(categories.Values.Select(c => c.Id).ToList()))
            using (var collector = selection == null ? new FilteredElementCollector(doc) : new FilteredElementCollector(doc, selection)) {
                foreach (Element element in collector.WhereElementIsNotElementType().WherePasses(filter)) {
                    var family = element as FamilyInstance;
                    var wall = element as Wall;
                    // Count the individual walls of a stacked assembly, and top-level family instances.
                    if ((family != null && family.SuperComponent != null) || (wall != null && wall.IsStackedWall))
                    { report.SkippedSubcomponents++; continue; }
                    var definition = categories[Int64.Parse(Id(element.Category.Id),CultureInfo.InvariantCulture)];
                    var record = new CivilElementRecord { ElementId = Id(element.Id), UniqueId = element.UniqueId,
                        Category = element.Category.Name, Name = element.Name, Supported = true, KindCode = LevelKind(definition.Id) };
                    var nativeLevel = CivilLevelResolver.Resolve(record, element);
                    var insulationElement = element as InsulationLiningBase;
                    var host = insulationElement == null ? null : doc.GetElement(insulationElement.HostElementId);
                    if (nativeLevel == null && record.RawLevelId == "-1") {
                        string levelSource;
                        var fallback = ReferenceLevel(element, out levelSource);
                        if (fallback == null && host != null) {
                            fallback = doc.GetElement(host.LevelId) as Level;
                            if(fallback != null) levelSource="host.Element.LevelId";
                            else { fallback=ReferenceLevel(host,out levelSource); levelSource="host."+levelSource; }
                        }
                        if (fallback != null && !record.Issues.Any(s => s.Contains("冲突"))) {
                            nativeLevel = fallback; record.LevelId = Id(fallback.Id); record.LevelUniqueId = fallback.UniqueId;
                            record.LevelName = fallback.Name; record.LevelSource = levelSource;
                        }
                    }
                    if (nativeLevel == null) record.LevelName="";
                    if (level != null && (nativeLevel == null || !level.Id.Equals(nativeLevel.Id))) continue;
                    var type = doc.GetElement(element.GetTypeId()) as ElementType;
                    if (type != null) { record.TypeId = Id(type.Id); record.TypeUniqueId = type.UniqueId; record.TypeName = type.Name; record.Family = type.FamilyName; }
                    var item = new TakeoffItem { Element = record, Category = definition };
                    record.Length = Metric(element, 1, "m", "CURVE_ELEM_LENGTH", definition.Id == BuiltInCategory.OST_StructuralFraming ? "STRUCTURAL_FRAME_CUT_LENGTH" : null);
                    record.Area = Metric(element, 2, "m2", "HOST_AREA_COMPUTED", mep ? "RBS_CURVE_SURFACE_AREA" : null);
                    bool insulation = definition.Id == BuiltInCategory.OST_PipeInsulations || definition.Id == BuiltInCategory.OST_DuctInsulations;
                    record.Volume = Metric(element, 3, "m3", "HOST_VOLUME_COMPUTED", insulation ? "RBS_INSULATION_LINING_VOLUME" : null);
                    try { item.SystemName = mep ? SystemOf(element,host,out item.SystemSource) : ""; }
                    catch (Autodesk.Revit.Exceptions.InvalidOperationException) { item.SystemName=""; item.SystemSource="unavailable"; }
                    item.Specification = Size(element, type, definition.Id, out item.SpecificationSource);
                    report.Items.Add(item);
                }
            }
            CivilWallReport.ValidateSources(report.Items.Select(i => i.Element));
            report.Items = report.Items.OrderBy(i => i.Element.ElementId.Length).ThenBy(i => i.Element.ElementId,StringComparer.Ordinal).ToList();
            return report;
        }
        private static string LevelKind(BuiltInCategory category)
        {
            switch (category) {
                case BuiltInCategory.OST_Walls: return "wall";
                case BuiltInCategory.OST_Floors: return "floor";
                case BuiltInCategory.OST_StructuralFraming: return "beam";
                case BuiltInCategory.OST_StructuralColumns: return "structural-column";
                case BuiltInCategory.OST_Columns: return "architectural-column";
                default: return category.ToString();
            }
        }
        private static Level ReferenceLevel(Element element, out string source)
        {
            Level found = null; source = "";
            foreach (string name in new[] {"RBS_START_LEVEL_PARAM","INSTANCE_REFERENCE_LEVEL_PARAM","FAMILY_LEVEL_PARAM","SCHEDULE_LEVEL_PARAM","STAIRS_BASE_LEVEL","LEVEL_PARAM"}) {
                var p = ParameterOf(element,name);
                if (p == null || !p.HasValue || p.StorageType != StorageType.ElementId) continue;
                var current = element.Document.GetElement(p.AsElementId()) as Level;
                if (current == null) continue;
                if (found != null && !found.Id.Equals(current.Id)) { source = ""; return null; }
                if (found == null) { found = current; source = name; }
            }
            return found;
        }
        private static CivilMetric Metric(Element element, int dimension, string unit, string primary, string fallback)
        {
            CivilMetric result = RevitCivilQuantityReader.ReadMetric(element,(BuiltInParameter)Enum.Parse(typeof(BuiltInParameter),primary),dimension,unit,primary);
            BuiltInParameter id;
            if (result.Status == "missing" && fallback != null && Enum.TryParse(fallback,out id)) {
                var alternative = RevitCivilQuantityReader.ReadMetric(element,id,dimension,unit,fallback);
                if (alternative.Status != "missing") return alternative;
                result.Source += " | " + fallback;
            }
            return result;
        }
        private static Parameter ParameterOf(Element e, string name)
        {
            BuiltInParameter id;
            return e != null && Enum.TryParse(name,out id) ? e.get_Parameter(id) : null;
        }
        private static string SystemOf(Element element,Element host,out string source)
        {
            string value=Text(element,"RBS_SYSTEM_NAME_PARAM",out source);
            if(value.Length>0) return value;
            if(host!=null) { value=Text(host,"RBS_SYSTEM_NAME_PARAM",out source); if(value.Length>0){source="host."+source;return value;} }
            var curve=(host??element) as MEPCurve;
            if(curve!=null && curve.MEPSystem!=null) { source=(host==null?"":"host.")+"MEPCurve.MEPSystem"; return curve.MEPSystem.Name; }
            // Equipment can connect to several named systems. Keep one combined label per instance.
            var family=element as FamilyInstance;
            var manager=family==null||family.MEPModel==null?null:family.MEPModel.ConnectorManager;
            if(manager!=null) {
                var systems=new SortedSet<string>(StringComparer.Ordinal);
                foreach(Connector c in manager.Connectors) {
                    if(c.ConnectorType!=ConnectorType.End && c.ConnectorType!=ConnectorType.Curve) continue;
                    var system=c.MEPSystem;
                    if(system!=null && !String.IsNullOrWhiteSpace(system.Name)) systems.Add(system.Name);
                }
                if(systems.Count>0) {source="Connector.MEPSystem";return String.Join(" / ",systems);}
            }
            source=""; return "";
        }
        private static string Text(Element e, string name, out string source)
        {
            source = ""; var p = ParameterOf(e,name);
            if (p == null || !p.HasValue || p.StorageType != StorageType.String) return "";
            string value = (p.AsString() ?? "").Trim(); if (value.Length > 0) source = name;
            return value;
        }
        private static string Size(Element element, ElementType type, BuiltInCategory category, out string source)
        {
            foreach (string name in new[] {"RBS_CALCULATED_SIZE","RBS_PIPE_CALCULATED_SIZE","RBS_DUCT_CALCULATED_SIZE"}) {
                string value = Text(element,name,out source); if (value.Length > 0) return value;
            }
            var dimensions = new List<string>(); var sources = new List<string>();
            string[] fields;
            switch (category) {
                case BuiltInCategory.OST_Doors: fields = new[]{"DOOR_WIDTH","DOOR_HEIGHT"}; break;
                case BuiltInCategory.OST_Windows: fields = new[]{"WINDOW_WIDTH","WINDOW_HEIGHT"}; break;
                case BuiltInCategory.OST_Walls: fields = new[]{"WALL_ATTR_WIDTH_PARAM"}; break;
                case BuiltInCategory.OST_Floors: fields = new[]{"FLOOR_ATTR_THICKNESS_PARAM"}; break;
                case BuiltInCategory.OST_StructuralFoundation: fields = new[]{"STRUCTURAL_FOUNDATION_THICKNESS"}; break;
                case BuiltInCategory.OST_PipeInsulations: case BuiltInCategory.OST_DuctInsulations: fields = new[]{"RBS_INSULATION_THICKNESS"}; break;
                case BuiltInCategory.OST_CableTray: fields = new[]{"RBS_CABLETRAY_WIDTH_PARAM","RBS_CABLETRAY_HEIGHT_PARAM"}; break;
                case BuiltInCategory.OST_Conduit: fields = new[]{"RBS_CONDUIT_DIAMETER_PARAM"}; break;
                default: fields = new string[0]; break;
            }
            foreach (string name in fields) {
                var p = ParameterOf(element,name); string prefix = "instance.";
                if (p == null || !p.HasValue) { p = ParameterOf(type,name); prefix = "type."; }
                if (p == null || !p.HasValue || p.StorageType != StorageType.Double) { dimensions.Add("—"); continue; }
                var metric = QuantitySnapshot.FromInternalValue(p.AsDouble(),1);
                if (!metric.Value.HasValue) { dimensions.Add("—"); continue; }
                dimensions.Add((1000 * metric.Value.Value).ToString("0.###",CultureInfo.InvariantCulture)); sources.Add(prefix+name);
            }
            source = String.Join(" / ",sources);
            return sources.Count == 0 ? "" : String.Join(" × ",dimensions) + " mm";
        }
    }
}
