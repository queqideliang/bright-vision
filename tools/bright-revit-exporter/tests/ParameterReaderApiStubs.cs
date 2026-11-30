using System;
using System.Collections.Generic;

namespace Autodesk.Revit.DB
{
    internal sealed class Document { }
    internal sealed class FormatOptions : IDisposable
    {
        internal bool UseDefault = true;
        public void Dispose() { }
    }
    internal enum StorageType { None, Integer, Double, String, ElementId }
    internal enum BuiltInParameter {
        INVALID = 0,
        SYMBOL_FAMILY_NAME_PARAM = -1002002, SYMBOL_NAME_PARAM = -1002001, SYMBOL_ID_PARAM = -1002000,
        ELEM_FAMILY_PARAM = -1002051, ELEM_TYPE_PARAM = -1002050, ELEM_FAMILY_AND_TYPE_PARAM = -1002052,
        ELEM_CATEGORY_PARAM = -1140362, ELEM_CATEGORY_PARAM_MT = -1140363,
        CURVE_ELEM_LENGTH = -1004005, HOST_AREA_COMPUTED = -1012805, HOST_VOLUME_COMPUTED = -1012806,
        RBS_OFFSET_PARAM = -1114132
    }
    internal sealed class ElementId
    {
        internal long Value;
        internal int IntegerValue { get { return checked((int)Value); } }
        internal ElementId(long value) { Value = value; }
    }
    internal sealed class ForgeTypeId
    {
        private readonly string id;
        internal ForgeTypeId(string value) { id = value; }
        public string TypeId { get { return id; } }
    }
    internal class Definition
    {
        internal string Name;
        internal string Group = "PG_DATA";
        internal string LegacyGroup;
        internal bool MetadataUnavailable;
        public string ParameterGroup { get { if (MetadataUnavailable) throw new InvalidOperationException(); return LegacyGroup ?? Group; } }
#if REVIT_2024_OR_GREATER
        public ForgeTypeId GetGroupTypeId() { if (MetadataUnavailable) throw new InvalidOperationException(); return new ForgeTypeId(Group); }
#endif
    }
    internal sealed class InternalDefinition : Definition
    {
        internal BuiltInParameter BuiltIn;
        public BuiltInParameter BuiltInParameter { get { if (MetadataUnavailable) throw new InvalidOperationException(); return BuiltIn; } }
    }
    internal sealed class Parameter
    {
        internal Definition Definition;
        internal ElementId Id;
        private readonly StorageType storageType;
        internal int StorageTypeReads;
        internal StorageType StorageType { get { StorageTypeReads++; return storageType; } }
        internal object Value;
        internal string Display;
        internal int DoubleReads;
        internal bool HasValue = true;
        internal int FormatReads;
        internal string Unit = "DUT_GENERAL";
        internal string LegacyUnit;
        internal bool MetadataUnavailable;
        public string DisplayUnitType { get { if (MetadataUnavailable) throw new InvalidOperationException(); return LegacyUnit ?? Unit; } }
#if REVIT_2024_OR_GREATER
        public ForgeTypeId GetUnitTypeId() { if (MetadataUnavailable) throw new InvalidOperationException(); return new ForgeTypeId(Unit); }
#endif
        internal Parameter(string name, long id, StorageType type, object value, string display)
        { Definition = new InternalDefinition { Name = name, BuiltIn = id == (long)BuiltInParameter.CURVE_ELEM_LENGTH
            || id == (long)BuiltInParameter.HOST_AREA_COMPUTED || id == (long)BuiltInParameter.HOST_VOLUME_COMPUTED
            ? (BuiltInParameter)id : BuiltInParameter.INVALID }; Id = new ElementId(id); storageType = type; Value = value; Display = display; }
        internal string AsString() { return (string)Value; }
        internal int AsInteger() { return (int)Value; }
        internal double AsDouble() { DoubleReads++; return (double)Value; }
        internal ElementId AsElementId() { return new ElementId((long)Value); }
        internal string AsValueString() { FormatReads++; return Display; }
    }
    internal sealed class Element
    {
        internal Document Document;
        internal ElementId TypeId = new ElementId(-1);
        internal bool DefaultFormat = true;
        internal ElementId GetTypeId() { return TypeId; }
        internal FormatOptions GetParameterFormatOptions(ElementId id) { return new FormatOptions { UseDefault = DefaultFormat }; }
        internal IEnumerable<Parameter> Parameters;
        internal IList<Parameter> OrderedParameters;
        internal int OrderedReads, CoreLookups;
        internal IList<Parameter> GetOrderedParameters()
        { OrderedReads++; return OrderedParameters ?? new List<Parameter>(Parameters); }
        internal readonly Dictionary<BuiltInParameter, Parameter> AdditionalParameters = new Dictionary<BuiltInParameter, Parameter>();
        internal Parameter get_Parameter(BuiltInParameter id)
        { CoreLookups++; Parameter value; return AdditionalParameters.TryGetValue(id, out value) ? value : null; }
        internal Element(IEnumerable<Parameter> parameters) { Parameters = parameters; }
    }
}
