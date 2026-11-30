import type { ParameterDictionaryData, PropertyGroups } from '../model.ts';
import type { ImportMemoryBudget } from './capacity.ts';

export const PARAMETER_ENCODING = 'bv-parameters-v1';
const tableNames = ['names', 'groups', 'units', 'strings', 'numbers', 'definitions'] as const;
type TableName = typeof tableNames[number];
type Definition = readonly [number, number, number, number, number, number];
type TableValue = string | number | Definition;
export interface ValidatedParameterRecord { rows: readonly number[]; source?: readonly number[] }
const own = (value: object, key: string | number) => Object.hasOwn(value, key);
const dict = <T>(): Record<string, T> => Object.create(null) as Record<string, T>;
function invalid(reason: string): never { throw new Error(`共享参数${reason}。`); }
function integer(value: unknown, minimum = 0): value is number {
  return typeof value === 'number' && Number.isInteger(value) && value >= minimum && value <= 0x7fffffff;
}

/** 从文件名识别分块；未知表不能作为可选附件静默忽略。 */
export function parameterTable(path: string): TableName {
  const match = /^parameterDictionary\/(names|groups|units|strings|numbers|definitions)\d{5}\.json$/u.exec(path);
  if (!match) invalid('字典文件名或表类型无效');
  return match[1] as TableName;
}

/**
 * 导出端每个属性只写 int 索引。读取时先收集全局表，再校验所有引用，最后恢复
 * 既有 PropertyGroups 接口，使属性面板、模型助手和 VIM 输出共用同一份完整值映射。
 * 这里不访问或变更几何数据，也不把重名参数按显示名称覆盖合并。
 */
export class ParameterDictionary {
  private readonly tables: Record<TableName, TableValue[]> = { names: [], groups: [], units: [], strings: [], numbers: [], definitions: [] };
  private readonly counts: Record<TableName, number> = { names: 0, groups: 0, units: 0, strings: 0, numbers: 0, definitions: 0 };
  private readonly memory: ImportMemoryBudget;
  private readonly maximumRecords: number;
  private finished = false;

  constructor(memory: ImportMemoryBudget, maximumRecords: number) {
    this.memory = memory; this.maximumRecords = maximumRecords;
  }

  add(table: TableName, key: string, value: unknown): void {
    if (this.finished) invalid('字典已封存');
    // 禁止负数、小数、前导零、超大稀疏索引，避免同一索引存在多种字符串身份。
    if (!/^(0|[1-9]\d*)$/u.test(key)) invalid('字典索引必须是非负 int');
    const index = Number(key);
    if (!integer(index) || index >= this.maximumRecords) invalid('字典索引超出记录预算');
    const entries = this.tables[table];
    if (own(entries, index)) invalid('字典索引重复');
    let bytes = 96;
    if (table === 'definitions') {
      if (!Array.isArray(value) || value.length !== 6 || !value.every(item => integer(item))) invalid('定义必须是六个 int 索引');
      if (value[4] > 4) invalid('定义存储类型无效');
      bytes += 72;
    } else if (table === 'numbers') {
      if (typeof value !== 'number' || !Number.isFinite(value)) invalid('数值表包含无效数字');
      bytes += 8;
    } else {
      if (typeof value !== 'string') invalid('字符串表包含非字符串');
      bytes += 24 + value.length * 2;
    }
    // 在保留任何字典项之前收费；表不是可丢弃的 sidecar，预算不足必须停止加载。
    this.memory.reserve(bytes, '共享参数字典', bytes);
    entries[index] = value as TableValue; this.counts[table]++;
  }

  private at(table: TableName, index: unknown): TableValue {
    const entries = this.tables[table];
    if (!integer(index) || !own(entries, index)) invalid(`${table}引用越界或缺失`);
    return entries[index]!;
  }

  finish(statistics?: unknown): void {
    for (const name of tableNames) {
      if (this.tables[name].length !== this.counts[name]) invalid(`${name}索引不连续`);
    }
    // 文件名排序可能使 definitions 先于 names 读取，所有表就绪后再验证前向引用。
    for (const row of this.tables.definitions as Definition[]) {
      this.at('names', row[0]); this.at('names', row[1]); this.at('groups', row[2]);
      this.at('units', row[3]); this.at('strings', row[5]);
    }
    if (statistics !== undefined) {
      if (statistics === null || typeof statistics !== 'object' || Array.isArray(statistics)) invalid('字典统计无效');
      const declared = statistics as Record<string, unknown>;
      if (declared.encoding !== undefined && declared.encoding !== PARAMETER_ENCODING) invalid('字典统计编码不一致');
      for (const name of tableNames) {
        if (own(declared, name) && (!integer(declared[name]) || declared[name] !== this.counts[name])) invalid(`${name}数量与清单不一致`);
      }
    }
    this.finished = true;
  }

  get data(): ParameterDictionaryData {
    if (!this.finished) invalid('字典尚未校验');
    return this.tables as unknown as ParameterDictionaryData;
  }

  validate(value: unknown): ValidatedParameterRecord {
    if (!this.finished) invalid('字典尚未校验');
    if (value === null || typeof value !== 'object' || Array.isArray(value)) invalid('属性记录必须是对象');
    const record = value as Record<string, unknown>;
    if (Object.keys(record).some(key => key !== 'rows' && key !== 'source')) invalid('属性记录含有未知字段或混用了旧格式');
    const rows = record.rows;
    if (!Array.isArray(rows) || rows.length % 4 !== 0) invalid('属性行长度必须为四的倍数');
    // 校验与展开分开。Worker 只验证索引及重名冲突，不为每条构件分配 display/raw 字典。
    const assignedNames = new Set<string>();
    for (let i = 0; i < rows.length; i += 4) {
      const definition = this.at('definitions', rows[i]) as Definition;
      const name = this.at('names', definition[0]) as string;
      if (assignedNames.has(name)) invalid('属性记录包含重复的已分配名称');
      assignedNames.add(name);
      const kind = rows[i + 1], valueIndex = rows[i + 2], rawIndex = rows[i + 3];
      if (!integer(kind) || kind > 2 || !integer(valueIndex, -1) || !integer(rawIndex, -1)) invalid('属性行的类型或索引无效');
      if (kind === 0) {
        if (valueIndex !== -1) invalid('空值必须使用 -1 索引');
      } else this.at(kind === 1 ? 'strings' : 'numbers', valueIndex);
      if (rawIndex !== -1) this.at('numbers', rawIndex);
    }
    if (own(record, 'source')) {
      const source = record.source;
      if (!Array.isArray(source) || source.length !== 4) invalid('来源标识必须有四个索引');
      for (let i = 0; i < 4; i++) this.at('strings', source[i]);
      return { rows, source };
    }
    return { rows };
  }

  decode(value: unknown): PropertyGroups {
    return decodeParameterRecord(this.data, this.validate(value));
  }
}

/** 输入必须来自 validate 或受控 Worker 传输。每次仅展开被查询的一条属性记录。 */
export function decodeParameterRecord(data: ParameterDictionaryData,
  record: { readonly rows: ArrayLike<number>; readonly source?: ArrayLike<number> }): PropertyGroups {
  const display = dict<unknown>(), raw = dict<unknown>();
  for (let i = 0; i < record.rows.length; i += 4) {
    const definition = data.definitions[record.rows[i]]!;
    const name = data.names[definition[0]]!;
    const kind = record.rows[i + 1], valueIndex = record.rows[i + 2], rawIndex = record.rows[i + 3];
    display[name] = kind === 0 ? null : kind === 1 ? data.strings[valueIndex] : data.numbers[valueIndex];
    // 名称与原始数值仍共用同一条定义，不按参数值或遍历顺序重新命名。
    if (rawIndex !== -1) raw[name] = data.numbers[rawIndex];
  }
  const result = dict<Record<string, unknown>>();
  result['参数'] = display; result['数值原始值（Revit 内部单位）'] = raw;
  if (record.source) {
    const names = ['UniqueId', 'ElementId', 'DocumentScope', 'LinkInstanceScope'];
    const identity = dict<unknown>();
    for (let i = 0; i < 4; i++) identity[names[i]] = data.strings[record.source[i]];
    result['来源标识'] = identity;
  }
  return result;
}
