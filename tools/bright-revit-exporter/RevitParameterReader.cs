using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using Autodesk.Revit.DB;
using BrightVision.Export;

namespace BrightVision.Revit
{
    internal static class RevitParameterReader
    {
        // 旧路径直接构造每个 Element 的两个 JSON 字典，调用方无法共享参数定义。
        // 现在先生成只含托管值的短生命周期记录；共享字典消费 CaptureRecords，
        // 旧格式调用方仍可通过 Capture 投影。这里不保留 Parameter/Definition 包装器。
        internal sealed class ParameterRecord
        {
            internal string Name;
            internal string SourceName;
            internal long ParameterId;
            internal StorageType StorageType;
            internal object Value;
            internal double? Raw;
            internal string Group;
            internal string Unit;
            internal bool Supplemented;
            internal bool RecoveredAfterEnumeration;
            // Observed by the existing formatter; null means no native assignment-state observation.
            internal bool? ObservedAssignment;
            internal bool QuantityBuiltInConfirmed;
        }
        private struct ParameterIdentity : IEquatable<ParameterIdentity>
        {
            private readonly long id;
            private readonly string name;
            private readonly StorageType storage;
            internal ParameterIdentity(long id, string name, StorageType storage) { this.id = id; this.name = name; this.storage = storage; }
            public bool Equals(ParameterIdentity other) { return id == other.id && storage == other.storage && String.Equals(name, other.name, StringComparison.Ordinal); }
            public override bool Equals(object value) { return value is ParameterIdentity && Equals((ParameterIdentity)value); }
            public override int GetHashCode() { unchecked { return (id.GetHashCode() * 397 ^ (int)storage) * 397 ^ StringComparer.Ordinal.GetHashCode(name); } }
        }

        // Revit 2015 至 2026 使用不同的单位/参数组 API。仅缓存反射元数据，
        // 不引用新版本才存在的 ForgeTypeId，避免旧版插件加载或编译失败。
        // 共享表保存稳定的 API 标识，不将本地化显示标签误用为参数身份。
        private static readonly MethodInfo GroupMethod = typeof(Definition).GetMethod("GetGroupTypeId", Type.EmptyTypes);
        private static readonly MethodInfo UnitMethod = typeof(Parameter).GetMethod("GetUnitTypeId", Type.EmptyTypes);
        private static readonly PropertyInfo GroupIdProperty = GroupMethod == null ? null : GroupMethod.ReturnType.GetProperty("TypeId");
        private static readonly PropertyInfo UnitIdProperty = UnitMethod == null ? null : UnitMethod.ReturnType.GetProperty("TypeId");
        private static readonly PropertyInfo LegacyGroupProperty = typeof(Definition).GetProperty("ParameterGroup");
        private static readonly PropertyInfo LegacyUnitProperty = typeof(Parameter).GetProperty("DisplayUnitType");
        // 分类/类型身份与工程量是 Bright.Vision 的固定核心字段。这些原生虚拟参数
        // 即使可按 ID 读取，也可能因 Revit 内部缓存状态而暂不出现在 Parameters 集合中。
        private static readonly BuiltInParameter[] CoreParameters = {
            BuiltInParameter.SYMBOL_FAMILY_NAME_PARAM, BuiltInParameter.SYMBOL_NAME_PARAM, BuiltInParameter.SYMBOL_ID_PARAM,
            BuiltInParameter.ELEM_FAMILY_PARAM, BuiltInParameter.ELEM_TYPE_PARAM, BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM,
            BuiltInParameter.ELEM_CATEGORY_PARAM, BuiltInParameter.ELEM_CATEGORY_PARAM_MT,
            BuiltInParameter.CURVE_ELEM_LENGTH, BuiltInParameter.HOST_AREA_COMPUTED, BuiltInParameter.HOST_VOLUME_COMPUTED,
            BuiltInParameter.RBS_OFFSET_PARAM
        };

        internal static Dictionary<string, object> Capture(Element element, RevitParameterDisplayCache displays = null)
        {
            ParameterRecord[] records = CaptureRecords(element, displays);
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            var raw = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (ParameterRecord record in records)
            {
                // 显示值与原始数值严格使用已经分配好的同一个 Name。
                // 不再分别枚举参数、分别拼接后缀，以免两套结果错配。
                values.Add(record.Name, record.Value);
                if (record.Raw.HasValue) raw.Add(record.Name, record.Raw.Value);
            }
            return PackageWriter.Fields("参数", values, "数值原始值（Revit 内部单位）", raw);
        }

        internal static ParameterRecord[] CaptureRecords(Element element, RevitParameterDisplayCache displays = null)
        {
            return CaptureForScope(element, displays, false);
        }

        internal static ParameterRecord[] CaptureVisibleRecords(Element element, RevitParameterDisplayCache displays = null)
        {
            return CaptureForScope(element, displays, true);
        }

        private static ParameterRecord[] CaptureForScope(Element element, RevitParameterDisplayCache displays, bool visibleOnly)
        {
            if (element == null) throw new ArgumentNullException("element");
            long started = Stopwatch.GetTimestamp();
            RevitParameterDisplayCache.ElementContext context = displays == null ? null : displays.Begin(element);
            Timings.BeginTicks += Stopwatch.GetTimestamp() - started; Timings.Calls++;
            using (context)
                return visibleOnly ? ReadVisibleRecords(element, displays, context) : ReadRecords(element, displays, context);
        }

        // NOTE: A1 性能第二步诊断。只累计 Stopwatch 时间戳差和计数，不改变 Revit 调用
        // 顺序、参数集合或任何输出值。Revit API 为单线程调用；导出上下文构造时 Reset。
        // 区间存在嵌套：FirstPass 包含 FirstPassRead，Core 包含 CoreRead；Read 内部
        // 再拆分为 Group/Unit/Value/Display/ElementId，不能与外层直接相加。
        internal static class Timings
        {
            internal static long Calls, BeginTicks, FirstPassTicks, FirstPassReadTicks, FirstPassEnumerated, CoreTicks, CoreReadTicks, CoreNativeLookups,
                LaterPassTicks, LaterPasses, LaterPassEnumerated, SortNameTicks, ReadTicks, Reads, GroupTicks, UnitTicks, ValueTicks, DisplayTicks,
                ElementIdTicks, StringReads, IntegerReads, DoubleReads, ElementIdReads;
            internal static void Reset()
            {
                Calls = BeginTicks = FirstPassTicks = FirstPassReadTicks = FirstPassEnumerated = CoreTicks = CoreReadTicks = CoreNativeLookups = 0;
                LaterPassTicks = LaterPasses = LaterPassEnumerated = SortNameTicks = ReadTicks = Reads = GroupTicks = UnitTicks = ValueTicks = DisplayTicks = 0;
                ElementIdTicks = StringReads = IntegerReads = DoubleReads = ElementIdReads = 0;
            }
            private static double Ms(long ticks) { return ticks * 1000.0 / Stopwatch.Frequency; }
            internal static Dictionary<string, object> Fields()
            {
                return PackageWriter.Fields("calls", Calls, "displayBeginMilliseconds", Ms(BeginTicks),
                    "firstPassMilliseconds", Ms(FirstPassTicks), "firstPassReadMilliseconds", Ms(FirstPassReadTicks),
                    "firstPassEnumerationOverheadMilliseconds", Ms(FirstPassTicks - FirstPassReadTicks), "firstPassEnumerated", FirstPassEnumerated,
                    "coreSupplementMilliseconds", Ms(CoreTicks), "coreSupplementReadMilliseconds", Ms(CoreReadTicks), "coreNativeLookups", CoreNativeLookups,
                    "laterPassMilliseconds", Ms(LaterPassTicks), "laterPasses", LaterPasses, "laterPassEnumerated", LaterPassEnumerated,
                    "sortAndNameMilliseconds", Ms(SortNameTicks),
                    "readMilliseconds", Ms(ReadTicks), "reads", Reads,
                    "readGroupMetadataMilliseconds", Ms(GroupTicks), "readUnitMetadataMilliseconds", Ms(UnitTicks),
                    "readRawValueMilliseconds", Ms(ValueTicks), "readDoubleDisplayMilliseconds", Ms(DisplayTicks),
                    "readElementIdDisplayMilliseconds", Ms(ElementIdTicks),
                    "stringReads", StringReads, "integerReads", IntegerReads, "doubleReads", DoubleReads, "elementIdReads", ElementIdReads,
                    "scope", "Nested: firstPass includes firstPassRead; coreSupplement includes coreSupplementRead; read* buckets are subsets of read. Instrumentation overhead included.");
            }
        }
        private static ParameterRecord[] ReadVisibleRecords(Element element, RevitParameterDisplayCache displays,
            RevitParameterDisplayCache.ElementContext context)
        {
            long started = Stopwatch.GetTimestamp(), readBefore = Timings.ReadTicks;
            IList<Parameter> visible = element.GetOrderedParameters();
            if (visible == null) throw new InvalidDataException("Revit did not return the visible parameters.");
            if (visible.Count > 2000) throw new InvalidDataException("Element parameter limit exceeded.");
            var entries = new List<ParameterRecord>(visible.Count);
            var originalNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (Parameter parameter in visible)
            {
                if (parameter == null) throw new InvalidDataException("Null element parameter.");
                Definition definition = parameter.Definition;
                if (definition == null) continue;
                string name = definition.Name;
                if (name == null) throw new InvalidDataException("Parameter name is null.");
                ElementId nativeId = parameter.Id;
                if (nativeId == null) throw new InvalidDataException("Parameter ID is null.");
                entries.Add(Read(parameter, definition, name, IdValue(nativeId), nativeId, displays, context));
                originalNames.Add(name);
            }
            Timings.FirstPassTicks += Stopwatch.GetTimestamp() - started;
            Timings.FirstPassReadTicks += Timings.ReadTicks - readBefore;
            Timings.FirstPassEnumerated += visible.Count;
            return SortAndName(entries, originalNames);
        }

        private static long IdValue(ElementId nativeId)
        {
#if REVIT_2024_OR_GREATER
            return nativeId.Value;
#else
            return nativeId.IntegerValue;
#endif
        }

        private static ParameterRecord[] ReadRecords(Element element, RevitParameterDisplayCache displays,
            RevitParameterDisplayCache.ElementContext context)
        {
            var entries = new List<ParameterRecord>();
            var originalNames = new HashSet<string>(StringComparer.Ordinal);
            var captured = new Dictionary<ParameterIdentity, int>();
            var seen = new Dictionary<ParameterIdentity, int>();
            bool settled = false;
            // Revit 可能在读取值时惰性暴露其他参数。按身份和出现次数收敛，
            // 已捕获条目不重复读取数值；同 ID/名称的合法别名按次数完整保留。
            for (int pass = 0; pass < 4; pass++)
            {
                int count = 0, added = 0;
                seen.Clear();
                long passStarted = Stopwatch.GetTimestamp(), passReadBefore = Timings.ReadTicks;
                foreach (Parameter parameter in element.Parameters)
                {
                if (++count > 2000) throw new InvalidDataException("Element parameter limit exceeded.");
                if (parameter == null) throw new InvalidDataException("Null element parameter.");
                Definition definition = parameter.Definition;
                if (definition == null) continue;
                string name = definition.Name;
                if (name == null) throw new InvalidDataException("Parameter name is null.");
                ElementId nativeId = parameter.Id;
                if (nativeId == null) throw new InvalidDataException("Parameter ID is null.");
                long id = IdValue(nativeId);
                // 原生 ParameterSet 可能同时包含相同名称、相同 ID 的别名参数
                // （例如钢筋长度），不能只按 ID 去重。每条值只读取一次，
                // 随后排序和索引分配全部在托管数据上进行。
                StorageType storage = parameter.StorageType;
                var identity = new ParameterIdentity(id, name, storage);
                int occurrence, previous;
                seen.TryGetValue(identity, out occurrence); occurrence++; seen[identity] = occurrence;
                captured.TryGetValue(identity, out previous);
                if (occurrence <= previous) continue;
                if (entries.Count >= 2000) throw new InvalidDataException("Element parameter limit exceeded.");
                ParameterRecord entry = Read(parameter, definition, name, id, nativeId, displays, context, storage);
                entry.RecoveredAfterEnumeration = pass > 0;
                entries.Add(entry);
                originalNames.Add(name);
                captured[identity] = occurrence; added++;
                }
                long passTicks = Stopwatch.GetTimestamp() - passStarted;
                if (pass == 0) { Timings.FirstPassTicks += passTicks; Timings.FirstPassReadTicks += Timings.ReadTicks - passReadBefore; Timings.FirstPassEnumerated += count; }
                else { Timings.LaterPassTicks += passTicks; Timings.LaterPasses++; Timings.LaterPassEnumerated += count; }
            // Revit 的 Parameters 集合并不总会列出可按 BuiltInParameter 读取的虚拟参数。
            // 已实测漏列中间标高、Family Name 和 Volume；核心字段按固定 ID 补足。
            // 仅在本次集合未包含该 ID 时按原生 ID 补读，不按显示名称猜测、不给值造默认项。
            // 原始集合中的同 ID 别名全部保留；补读不会把合法别名去重或覆盖。
                if (pass == 0)
                {
                long coreStarted = Stopwatch.GetTimestamp(), coreReadBefore = Timings.ReadTicks;
                foreach (BuiltInParameter core in CoreParameters)
            {
                bool found = false;
                foreach (ParameterRecord entry in entries)
                    if (entry.ParameterId == (long)core) { found = true; break; }
                if (found) continue;
                Timings.CoreNativeLookups++;
                Parameter parameter = element.get_Parameter(core);
                Definition definition = parameter == null ? null : parameter.Definition;
                if (definition != null)
                {
                    if (++count > 2000) throw new InvalidDataException("Element parameter limit exceeded.");
                    ElementId nativeId = parameter.Id;
                    if (nativeId == null || definition.Name == null) throw new InvalidDataException("Supplemented parameter identity is missing.");
                    long id = IdValue(nativeId);
                    if (id != (long)core) throw new InvalidDataException("Supplemented built-in parameter ID differs.");
                    ParameterRecord entry = Read(parameter, definition, definition.Name, id, nativeId, displays, context);
                    entry.Supplemented = true; entries.Add(entry); originalNames.Add(entry.SourceName);
                    captured.Add(new ParameterIdentity(id, entry.SourceName, entry.StorageType), 1);
                }
            }
                Timings.CoreTicks += Stopwatch.GetTimestamp() - coreStarted; Timings.CoreReadTicks += Timings.ReadTicks - coreReadBefore;
                }
                if (pass > 0 && added == 0) { settled = true; break; }
            }
            if (!settled) throw new InvalidDataException("Native parameter collection did not stabilize within four enumerations.");
            return SortAndName(entries, originalNames);
        }

        private static ParameterRecord[] SortAndName(List<ParameterRecord> entries, HashSet<string> originalNames)
        {
            // 必须先按固定身份排序，再统一分配名称。ParameterSet 的遍历顺序
            // 不属于参数身份；同名组中较小的 ID 拥有不带后缀的名称。
            // 同 ID 的别名继续按存储类型、组、单位以及值排序，避免排列改变映射。
            long sortStarted = Stopwatch.GetTimestamp();
            entries.Sort(delegate(ParameterRecord a, ParameterRecord b)
            {
                int byName = StringComparer.Ordinal.Compare(a.SourceName, b.SourceName);
                if (byName != 0) return byName;
                int byId = a.ParameterId.CompareTo(b.ParameterId);
                if (byId != 0) return byId;
                int byType = ((int)a.StorageType).CompareTo((int)b.StorageType);
                if (byType != 0) return byType;
                int byGroup = StringComparer.Ordinal.Compare(a.Group, b.Group);
                if (byGroup != 0) return byGroup;
                int byUnit = StringComparer.Ordinal.Compare(a.Unit, b.Unit);
                if (byUnit != 0) return byUnit;
                int byPresence = a.Raw.HasValue.CompareTo(b.Raw.HasValue);
                if (byPresence != 0) return byPresence;
                if (a.Raw.HasValue && b.Raw.HasValue)
                {
                    int byRaw = a.Raw.Value.CompareTo(b.Raw.Value);
                    if (byRaw != 0) return byRaw;
                    // CompareTo 将 +0 与 -0 视为相等，但共享数值表按 IEEE 位模式
                    // 保留两者；用位模式补充排序，保证整数索引也不受枚举顺序影响。
                    int byBits = BitConverter.DoubleToInt64Bits(a.Raw.Value).CompareTo(BitConverter.DoubleToInt64Bits(b.Raw.Value));
                    if (byBits != 0) return byBits;
                }
                // 无需为排序临时序列化 JSON；此处的值只可能是 string/int/null。
                if (a.Value is int && b.Value is int) return ((int)a.Value).CompareTo((int)b.Value);
                return StringComparer.Ordinal.Compare(a.Value as string, b.Value as string);
            });
            var assignedNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (ParameterRecord entry in entries)
            {
                string name = entry.SourceName;
                if (assignedNames.Contains(name))
                {
                    string suffix = " [" + entry.ParameterId.ToString(CultureInfo.InvariantCulture) + "]";
                    name += suffix;
                    // 同时保留用户原本就命名为 “X [123]” 的参数名称；
                    // 后缀再次冲突时确定性延长，绝不覆盖已有显示值或原始值。
                    while (originalNames.Contains(name) || assignedNames.Contains(name)) name += suffix;
                }
                if (!assignedNames.Add(name)) throw new InvalidDataException("Parameter name allocation collision.");
                entry.Name = name;
            }
            Timings.SortNameTicks += Stopwatch.GetTimestamp() - sortStarted;
            return entries.ToArray();
        }

        private static string ReadMetadata(object owner, MethodInfo method, PropertyInfo idProperty, PropertyInfo legacyProperty)
        {
            if (method != null && idProperty != null)
            {
                try
                {
                    object id = method.Invoke(owner, null);
                    if (id != null) return idProperty.GetValue(id, null) as string ?? String.Empty;
                }
                catch (TargetInvocationException) { } // 无单位/不支持的定义可由 Revit 抛异常。
                catch (NotSupportedException) { }
            }
            if (legacyProperty != null)
            {
                try
                {
                    object value = legacyProperty.GetValue(owner, null);
                    if (value != null) return Convert.ToString(value, CultureInfo.InvariantCulture);
                }
                catch (TargetInvocationException) { }
                catch (NotSupportedException) { }
            }
            // 空标识表示 API 未提供；不从显示字符串猜测单位，避免错误共享。
            return String.Empty;
        }

        private static ParameterRecord Read(Parameter parameter, Definition definition, string name, long parameterId, ElementId nativeId,
            RevitParameterDisplayCache displays, RevitParameterDisplayCache.ElementContext context, StorageType? enumeratedStorage = null)
        {
            long readStarted = Stopwatch.GetTimestamp(); Timings.Reads++;
            StorageType storage = enumeratedStorage ?? parameter.StorageType;
            long step = Stopwatch.GetTimestamp();
            string group = ReadMetadata(definition, GroupMethod, GroupIdProperty, LegacyGroupProperty);
            Timings.GroupTicks += Stopwatch.GetTimestamp() - step;
            ParameterRecord entry = new ParameterRecord { SourceName = name, ParameterId = parameterId, StorageType = storage,
                Group = group, Unit = String.Empty };
            switch (entry.StorageType)
                {
                    case StorageType.String:
                        Timings.StringReads++; step = Stopwatch.GetTimestamp();
                        entry.Value = parameter.AsString();
                        Timings.ValueTicks += Stopwatch.GetTimestamp() - step;
                        break;
                    case StorageType.Integer:
                        Timings.IntegerReads++; step = Stopwatch.GetTimestamp();
                        entry.Value = parameter.AsInteger();
                        Timings.ValueTicks += Stopwatch.GetTimestamp() - step;
                        break;
                    case StorageType.Double:
                        Timings.DoubleReads++; step = Stopwatch.GetTimestamp();
                        entry.Unit = ReadMetadata(parameter, UnitMethod, UnitIdProperty, LegacyUnitProperty);
                        Timings.UnitTicks += Stopwatch.GetTimestamp() - step;
                        step = Stopwatch.GetTimestamp();
                        double number = parameter.AsDouble();
                        Timings.ValueTicks += Stopwatch.GetTimestamp() - step;
                        entry.Raw = number;
                        step = Stopwatch.GetTimestamp();
                        bool? observedAssignment = null;
                        entry.Value = (displays == null ? parameter.AsValueString() : displays.Format(context, parameter, nativeId, name, parameterId, number, out observedAssignment))
                            ?? number.ToString("R", CultureInfo.InvariantCulture);
                        entry.ObservedAssignment = observedAssignment;
                        Timings.DisplayTicks += Stopwatch.GetTimestamp() - step;
                        break;
                    case StorageType.ElementId:
                        Timings.ElementIdReads++; step = Stopwatch.GetTimestamp();
                        entry.Value = parameter.AsValueString();
                        if (entry.Value == null)
                        {
                            ElementId id = parameter.AsElementId();
#if REVIT_2024_OR_GREATER
                            entry.Value = id.Value.ToString(CultureInfo.InvariantCulture);
#else
                            entry.Value = id.IntegerValue.ToString(CultureInfo.InvariantCulture);
#endif
                        }
                        Timings.ElementIdTicks += Stopwatch.GetTimestamp() - step;
                        break;
                }
            string text = entry.Value as string;
            if (text != null && text.Length > 4096) entry.Value = text.Substring(0, 4096);
            if (entry.Raw.HasValue && (parameterId == (long)BuiltInParameter.CURVE_ELEM_LENGTH
                || parameterId == (long)BuiltInParameter.HOST_AREA_COMPUTED || parameterId == (long)BuiltInParameter.HOST_VOLUME_COMPUTED))
            {
                try
                {
                    InternalDefinition builtInDefinition = definition as InternalDefinition;
                    entry.QuantityBuiltInConfirmed = builtInDefinition != null && (long)builtInDefinition.BuiltInParameter == parameterId;
                }
                catch (Exception error)
                {
                    if (error is OperationCanceledException || error is OutOfMemoryException) throw;
                    // Identity is optional reuse evidence; unavailable evidence keeps the original quantity reader.
                    entry.QuantityBuiltInConfirmed = false;
                }
            }
            Timings.ReadTicks += Stopwatch.GetTimestamp() - readStarted;
            return entry;
        }
    }
}
