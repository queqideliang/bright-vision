// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace BrightVision.Export
{
    /// <summary>
    /// 一次导出会话共用的参数字典，不使用进程级 String.Intern，也不保存 Revit 原生对象。
    /// 旧路径为每个 Element 生成“参数/原始值”两棵 JSON 字典；新路径只保留一份 int[]。
    /// 名称、组、单位、字符串、数值及定义均先去重，再分配连续的零基索引。
    /// 索引仅在本 ZIP 内有效；不能把另一次导出的索引缓存到本次会话。
    /// 所有调用均在导出的单一生产线程执行，不允许后台线程读取 Revit API。
    /// </summary>
    internal sealed class ParameterSharedDictionary
    {
        internal const string Encoding = "bv-parameters-v1";
        internal const long DefaultMaximumRetainedBytes = 256L * 1024 * 1024;
        private readonly long maximumBytes;
        private long retainedBytes;
        private bool written;
        private readonly Pool<string> names = new Pool<string>(StringComparer.Ordinal);
        private readonly Pool<string> groups = new Pool<string>(StringComparer.Ordinal);
        private readonly Pool<string> units = new Pool<string>(StringComparer.Ordinal);
        private readonly Pool<string> strings = new Pool<string>(StringComparer.Ordinal);
        // double 以 IEEE 位模式去重；保留原始数值的精度，并区分 +0 与 -0。
        private readonly Pool<double> numbers = new Pool<double>(new NumberComparer());
        private readonly Pool<Definition> definitions = new Pool<Definition>(EqualityComparer<Definition>.Default);
        internal long ParameterCount { get; private set; }
        internal long RenamedParameterCount { get; private set; }
        internal long RetainedBytes { get { return retainedBytes; } }
        internal int NameCount { get { return names.Values.Count; } }
        internal int GroupCount { get { return groups.Values.Count; } }
        internal int UnitCount { get { return units.Values.Count; } }
        internal int StringCount { get { return strings.Values.Count; } }
        internal int NumberCount { get { return numbers.Values.Count; } }
        internal int DefinitionCount { get { return definitions.Values.Count; } }

        internal ParameterSharedDictionary(long maximumRetainedBytes = DefaultMaximumRetainedBytes)
        {
            if (maximumRetainedBytes < 1) throw new ArgumentOutOfRangeException("maximumRetainedBytes");
            maximumBytes = maximumRetainedBytes;
        }

        private sealed class Pool<T>
        {
            internal readonly List<T> Values = new List<T>();
            internal readonly Dictionary<T, int> Index;
            internal Pool(IEqualityComparer<T> comparer) { Index = new Dictionary<T, int>(comparer); }
        }
        private sealed class NumberComparer : IEqualityComparer<double>
        {
            public bool Equals(double a, double b) { return BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b); }
            public int GetHashCode(double value) { return BitConverter.DoubleToInt64Bits(value).GetHashCode(); }
        }
        private struct Definition : IEquatable<Definition>
        {
            internal int Name, SourceName, Group, Unit, StorageType, ParameterId;
            public bool Equals(Definition other)
            { return Name == other.Name && SourceName == other.SourceName && Group == other.Group && Unit == other.Unit && StorageType == other.StorageType && ParameterId == other.ParameterId; }
            public override bool Equals(object other) { return other is Definition && Equals((Definition)other); }
            public override int GetHashCode()
            {
                unchecked { int h = Name; h = h * 397 ^ SourceName; h = h * 397 ^ Group; h = h * 397 ^ Unit; h = h * 397 ^ StorageType; return h * 397 ^ ParameterId; }
            }
            internal int[] Columns { get { return new[] { Name, SourceName, Group, Unit, StorageType, ParameterId }; } }
        }
        private int Intern<T>(Pool<T> pool, T value, long cost)
        {
            if (written) throw new InvalidOperationException("参数字典写出后不可继续分配索引。");
            int index;
            if (pool.Index.TryGetValue(value, out index)) return index;
            // 已经输出的引用不能因缓存逐出而失效。达到预算时中止本次 ZIP 事务，
            // 不能清空字典、复用旧索引，或静默丢掉参数。预算包含散列表和列表开销估计。
            if (pool.Values.Count == Int32.MaxValue || cost > maximumBytes - retainedBytes)
                throw new InvalidDataException("参数共享字典超过内存预算，请分批导出模型。");
            index = pool.Values.Count;
            pool.Index.Add(value, index); pool.Values.Add(value); retainedBytes += cost;
            return index;
        }
        private int Text(Pool<string> pool, string value)
        {
            if (value == null) throw new ArgumentNullException("value");
            return Intern(pool, value, 128L + value.Length * 2L);
        }
        private int Number(double value)
        {
            if (Double.IsNaN(value) || Double.IsInfinity(value)) throw new InvalidDataException("参数包含非有限数值。");
            return Intern(numbers, value, 96);
        }

        /// <summary>
        /// 写入一个已排序、已分配唯一名称的参数。rows 中每四个整数是一行：
        /// [定义索引, 显示值种类, 显示值索引, 原始数值索引]。
        /// 种类 0=null、1=字符串表、2=数值表；缺失索引统一用 -1，空字符串是合法表项。
        /// 显示值与原始值共享同一行的定义索引，因此不会出现重名后两套映射错位。
        /// Revit 参数 ID 以不丢精度的十进制文本共享，避免 JS 无法精确表示某些 Int64。
        /// </summary>
        internal void Add(int[] rows, int offset, string name, string sourceName, string group, string unit,
            long parameterId, int storageType, object value, double? raw)
        {
            if (rows == null) throw new ArgumentNullException("rows");
            if (offset < 0 || offset % 4 != 0 || offset > rows.Length - 4) throw new ArgumentOutOfRangeException("offset");
            if (name == null || sourceName == null) throw new ArgumentNullException("name");
            if (storageType < 0 || storageType > 4) throw new InvalidDataException("未知的 Revit 参数存储类型。");
            int kind, valueIndex;
            if (value == null) { kind = 0; valueIndex = -1; }
            else if (value is string) { kind = 1; valueIndex = Text(strings, (string)value); }
            else if (value is int) { kind = 2; valueIndex = Number((int)value); }
            else throw new InvalidDataException("参数显示值必须是字符串、Int32 或 null。");
            int rawIndex = raw.HasValue ? Number(raw.Value) : -1;
            Definition definition = new Definition { Name = Text(names, name), SourceName = Text(names, sourceName),
                Group = Text(groups, group ?? ""), Unit = Text(units, unit ?? ""), StorageType = storageType,
                ParameterId = Text(strings, parameterId.ToString(CultureInfo.InvariantCulture)) };
            rows[offset] = Intern(definitions, definition, 160);
            rows[offset + 1] = kind; rows[offset + 2] = valueIndex; rows[offset + 3] = rawIndex;
            ParameterCount++;
            if (!String.Equals(name, sourceName, StringComparison.Ordinal)) RenamedParameterCount++;
        }

        internal IndexedParameterRecord Record(int[] rows, string uniqueId, string elementId, string documentScope, string linkScope)
        {
            return new IndexedParameterRecord(this, rows, new[] { Text(strings, uniqueId), Text(strings, elementId), Text(strings, documentScope), Text(strings, linkScope) });
        }
        internal IndexedParameterRecord Record(int[] rows) { return new IndexedParameterRecord(this, rows, null); }

        internal Dictionary<string, object> Statistics()
        {
            return PackageWriter.Fields("encoding", Encoding, "parameters", ParameterCount, "renamedParameters", RenamedParameterCount,
                "names", NameCount, "groups", GroupCount, "units", UnitCount, "strings", StringCount, "numbers", NumberCount,
                "definitions", DefinitionCount, "estimatedRetainedBytes", retainedBytes, "maximumRetainedBytes", maximumBytes);
        }

        internal void Write(PackageWriter writer, Action checkpoint = null)
        {
            if (writer == null) throw new ArgumentNullException("writer");
            if (written) throw new InvalidOperationException("参数字典不可重复写出。");
            written = true;
            // 共享表也按 RecordSink 的 500 条/约 4 MiB 门槛分块，避免一次序列化巨型列表。
            // ZIP 内属性记录可以先于字典落盘；读取器必须先加载全部字典并验证索引再展开属性。
            WriteTable(writer, "names", names.Values, checkpoint);
            WriteTable(writer, "groups", groups.Values, checkpoint);
            WriteTable(writer, "units", units.Values, checkpoint);
            WriteTable(writer, "strings", strings.Values, checkpoint);
            var numberSink = new RecordSink(writer, "parameterDictionary", "numbers", false);
            for (int i = 0; i < numbers.Values.Count; i++)
            { Checkpoint(checkpoint, i); writer.CheckRecordBudget(); numberSink.Add(i.ToString(CultureInfo.InvariantCulture), new NumberValue(numbers.Values[i])); }
            numberSink.Flush();
            var sink = new RecordSink(writer, "parameterDictionary", "definitions", false);
            for (int i = 0; i < definitions.Values.Count; i++)
            { Checkpoint(checkpoint, i); writer.CheckRecordBudget(); sink.Add(i.ToString(CultureInfo.InvariantCulture), definitions.Values[i].Columns); }
            sink.Flush();
            Checkpoint(checkpoint, 0);
        }
        private static void Checkpoint(Action checkpoint, int index)
        {
            // 按分块门槛响应取消和更新进度；共享表很大时也不能长时间失去停止机会。
            if (checkpoint != null && index % 500 == 0) checkpoint();
        }
        private static void WriteTable<T>(PackageWriter writer, string table, List<T> values, Action checkpoint)
        {
            var sink = new RecordSink(writer, "parameterDictionary", table, false);
            for (int i = 0; i < values.Count; i++)
            { Checkpoint(checkpoint, i); writer.CheckRecordBudget(); sink.Add(i.ToString(CultureInfo.InvariantCulture), values[i]); }
            sink.Flush();
        }

        private sealed class NumberValue : IJsonWritable
        {
            private readonly double value;
            internal NumberValue(double value) { this.value = value; }
            public void WriteJson(TextWriter writer, int depth)
            {
                // .NET Framework 的 "R" 在 x64 上存在跨运行时回读误差，部分值
                // 在 C# 能恢复，却在 JS/Python 偏差 1 ULP。数值表统一用 G17，
                // 并显式保留负零；通用及几何序列化行为保持原样。
                if (BitConverter.DoubleToInt64Bits(value) == Int64.MinValue) writer.Write("-0.0");
                else writer.Write(value.ToString("G17", CultureInfo.InvariantCulture));
            }
        }

        internal sealed class IndexedParameterRecord : IJsonWritable
        {
            private readonly ParameterSharedDictionary owner;
            private readonly int[] rows, source;
            internal IndexedParameterRecord(ParameterSharedDictionary owner, int[] rows, int[] source)
            {
                if (rows == null || rows.Length % 4 != 0 || rows.Length > 2000 * 4) throw new InvalidDataException("参数索引行布局无效。");
                this.owner = owner; this.rows = rows; this.source = source;
            }
            public void WriteJson(TextWriter writer, int depth)
            {
                // 在写出边界校验引用，防止内部调用错误产生不可读取的模型包。
                var assignedNames = new HashSet<int>();
                for (int i = 0; i < rows.Length; i += 4)
                {
                    int d = rows[i], kind = rows[i + 1], value = rows[i + 2], raw = rows[i + 3];
                    if (d < 0 || d >= owner.DefinitionCount || !assignedNames.Add(owner.definitions.Values[d].Name)
                        || kind < 0 || kind > 2 || (kind == 0 ? value != -1 : value < 0 || value >= (kind == 1 ? owner.StringCount : owner.NumberCount))
                        || raw < -1 || raw >= owner.NumberCount) throw new InvalidDataException("参数索引越界或名称冲突。");
                }
                writer.Write("{\"rows\":"); Json.Write(writer, rows, depth + 1);
                if (source != null) { writer.Write(",\"source\":"); Json.Write(writer, source, depth + 1); }
                writer.Write('}');
            }
        }
    }
}
