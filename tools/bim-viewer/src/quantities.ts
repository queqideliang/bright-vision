import type { BimComponent, IfcModelQuantity } from './model.ts';

export const QUANTITY_KEYS = ['length', 'area', 'volume'] as const;
export type QuantityKey = typeof QUANTITY_KEYS[number];
export type QuantityStatus = 'available' | 'missing' | 'invalid' | 'unavailable';
export type QuantityMode = 'component' | 'category' | 'level';
export type QuantityLanguage = 'zh' | 'en';
/** The metadata-only model index and the scene use the same source deduplication. */
export type QuantityComponent = Pick<BimComponent, 'id' | 'category' | 'levelNames' | 'quantitySnapshot' | 'quantityIssue'> & { name?: string };
export const QUANTITY_DEFINITIONS = Object.freeze({
  length: { unit: 'm', parameter: 'CURVE_ELEM_LENGTH' },
  area: { unit: 'm2', parameter: 'HOST_AREA_COMPUTED' },
  volume: { unit: 'm3', parameter: 'HOST_VOLUME_COMPUTED' },
} as const);

export interface QuantitySourceElement {
  uniqueId: string;
  elementId: string;
  documentScope: string;
  linkInstanceScope: string;
}
export interface QuantityMetric {
  status: QuantityStatus;
  value: number | null;
  unit: 'm' | 'm2' | 'm3';
  parameter: string;
  issue?: string;
}
export interface QuantitySnapshot {
  schemaVersion: 1;
  source: 'revit-parameters';
  sourceElement: QuantitySourceElement;
  metrics: Record<QuantityKey, QuantityMetric>;
}
export interface QuantityMetricSummary {
  value: number | null;
  available: number;
  missing: number;
  invalid: number;
  unavailable: number;
  overflow: boolean;
}
export interface QuantityRow {
  key: string;
  label: string;
  componentIds: string[];
  count: number;
  recordCount: number;
  duplicateSources: number;
  category: string;
  level: string;
  sources: QuantitySourceElement[];
  metrics: Record<QuantityKey, QuantityMetricSummary>;
}

const object = (value: unknown): value is Record<string, unknown> => value !== null && typeof value === 'object' && !Array.isArray(value);
const identityText = (value: unknown, empty = false): value is string => typeof value === 'string'
  && value.length <= 1024 && ((empty && value === '') || value.trim().length > 0) && !/[\u0000-\u001f\u007f]/u.test(value);

function metricStatus(key: QuantityKey, status: QuantityStatus, issue?: string): QuantityMetric {
  return { ...QUANTITY_DEFINITIONS[key], status, value: null, ...(issue ? { issue } : {}) };
}

/** An invalid quantity field never makes the display model unusable or becomes a zero quantity. */
export function parseQuantitySnapshot(raw: unknown): { snapshot?: QuantitySnapshot; issue?: string } {
  if (raw === undefined) return {};
  if (!object(raw)) return { issue: 'invalid-snapshot' };
  if (raw.schemaVersion !== 1) return { issue: 'unsupported-version' };
  if (raw.source !== 'revit-parameters') return { issue: 'invalid-source' };
  const source = raw.sourceElement;
  if (!object(source) || !identityText(source.uniqueId) || !identityText(source.elementId)
    || !identityText(source.documentScope) || !identityText(source.linkInstanceScope, true)) return { issue: 'invalid-source-element' };
  if (!object(raw.metrics)) return { issue: 'invalid-metrics' };
  const metrics = {} as Record<QuantityKey, QuantityMetric>;
  let invalid = false;
  for (const key of QUANTITY_KEYS) {
    const value = raw.metrics[key];
    const expected = QUANTITY_DEFINITIONS[key];
    if (!object(value) || value.unit !== expected.unit || value.parameter !== expected.parameter) {
      metrics[key] = metricStatus(key, 'invalid', 'invalid-metric-definition'); invalid = true; continue;
    }
    if (value.status === 'available') {
      if (typeof value.value === 'number' && Number.isFinite(value.value) && value.value >= 0) {
        metrics[key] = { ...expected, status: 'available', value: value.value };
      } else { metrics[key] = metricStatus(key, 'invalid', 'invalid-number'); invalid = true; }
    } else if ((value.status === 'missing' || value.status === 'invalid' || value.status === 'unavailable') && value.value === null) {
      metrics[key] = metricStatus(key, value.status);
    } else { metrics[key] = metricStatus(key, 'invalid', 'invalid-status-value'); invalid = true; }
  }
  return {
    snapshot: {
      schemaVersion: 1, source: 'revit-parameters',
      sourceElement: { uniqueId: source.uniqueId, elementId: source.elementId, documentScope: source.documentScope, linkInstanceScope: source.linkInstanceScope },
      metrics,
    },
    ...(invalid ? { issue: 'invalid-metric' } : {}),
  };
}

interface QuantityObject {
  ordinal: number;
  key: string;
  label: string;
  componentIds: string[];
  categories: Set<string>;
  levels: Set<string>;
  source?: QuantitySourceElement;
  metrics: Record<QuantityKey, QuantityMetric>;
}

function sourceKey(source: QuantitySourceElement): string {
  return `source:${JSON.stringify([source.documentScope, source.linkInstanceScope, source.uniqueId, source.elementId])}`;
}

/** A Revit element can produce several scene records; these are one quantity object per link placement. */
function mergeQuantityObjects(universe: readonly QuantityComponent[]): QuantityObject[] {
  const objects = new Map<string, QuantityObject>();
  const sceneIds = new Set<string>();
  for (const component of universe) {
    if (sceneIds.has(component.id)) continue;
    sceneIds.add(component.id);
    const snapshot = component.quantitySnapshot;
    const key = snapshot ? sourceKey(snapshot.sourceElement) : `record:${JSON.stringify(component.id)}`;
    const metrics = snapshot?.metrics ?? Object.fromEntries(QUANTITY_KEYS.map(metric => [metric, metricStatus(metric, component.quantityIssue ? 'invalid' : 'missing')])) as Record<QuantityKey, QuantityMetric>;
    const existing = objects.get(key);
    if (existing) {
      existing.componentIds.push(component.id);
      existing.categories.add(component.category);
      for (const level of component.levelNames) if (level) existing.levels.add(level);
      for (const metric of QUANTITY_KEYS) {
        const left = existing.metrics[metric]; const right = metrics[metric];
        if (left.issue === 'conflicting-source') continue;
        if (left.status !== right.status || left.value !== right.value || left.unit !== right.unit || left.parameter !== right.parameter) {
          existing.metrics[metric] = metricStatus(metric, 'invalid', 'conflicting-source');
        }
      }
    } else {
      objects.set(key, {
        ordinal: objects.size, key, label: component.name || component.id, componentIds: [component.id], categories: new Set([component.category]),
        levels: new Set(component.levelNames.filter(Boolean)), source: snapshot ? { ...snapshot.sourceElement } : undefined,
        metrics: Object.fromEntries(QUANTITY_KEYS.map(metric => [metric, { ...metrics[metric] }])) as Record<QuantityKey, QuantityMetric>,
      });
    }
  }
  return [...objects.values()];
}

function labels(language: QuantityLanguage) {
  return language === 'en'
    ? { mixedCategory: 'Conflicting categories', noCategory: 'Unclassified', multiLevel: 'Multiple levels (not split)', noLevel: 'Unassigned level', total: 'Total' }
    : { mixedCategory: '类别不一致', noCategory: '未分类', multiLevel: '多楼层（未拆分）', noLevel: '未指定楼层', total: '合计' };
}
function categoryOf(item: QuantityObject, language: QuantityLanguage): string {
  return item.categories.size > 1 ? labels(language).mixedCategory : ([...item.categories][0] || labels(language).noCategory);
}
function levelOf(item: QuantityObject, language: QuantityLanguage): string {
  return item.levels.size > 1 ? labels(language).multiLevel : ([...item.levels][0] || labels(language).noLevel);
}

export function summarizeMetricValues<T>(items: readonly T[], get: (item: T) => Pick<QuantityMetric, 'status' | 'value'>): QuantityMetricSummary {
  const result: QuantityMetricSummary = { value: null, available: 0, missing: 0, invalid: 0, unavailable: 0, overflow: false };
  let sum = 0; let correction = 0;
  for (const item of items) {
    const metric = get(item); result[metric.status]++;
    if (metric.status !== 'available') continue;
    const value = metric.value!;
    const next = sum + value;
    if (!Number.isFinite(next)) { result.overflow = true; continue; }
    // Neumaier summation retains small contributions when element quantities differ greatly.
    correction += Math.abs(sum) >= Math.abs(value) ? (sum - next) + value : (value - next) + sum;
    sum = next;
  }
  const total = sum + correction;
  if (!Number.isFinite(total)) result.overflow = true;
  if (result.available && !result.overflow) result.value = total;
  return result;
}

function totals(objects: readonly QuantityObject[]) {
  return Object.fromEntries(QUANTITY_KEYS.map(key => [key, summarizeMetricValues(objects, object => object.metrics[key])])) as Record<QuantityKey, QuantityMetricSummary>;
}

function row(key: string, label: string, objects: readonly QuantityObject[], category: string, level: string): QuantityRow {
  const componentIds = objects.flatMap(object => object.componentIds);
  return {
    key, label, componentIds, count: objects.length, recordCount: componentIds.length,
    duplicateSources: componentIds.length - objects.length, category, level,
    sources: objects.flatMap(object => object.source ? [{ ...object.source }] : []),
    metrics: totals(objects),
  };
}

function rowsForObjects(objects: readonly QuantityObject[], mode: QuantityMode, language: QuantityLanguage): QuantityRow[] {
  if (mode === 'component') return objects.map(object => row(object.key, object.label, [object], categoryOf(object, language), levelOf(object, language)));
  const groups = new Map<string, { label: string; objects: QuantityObject[] }>();
  for (const object of objects) {
    const label = mode === 'category' ? categoryOf(object, language) : levelOf(object, language);
    const values = mode === 'category' ? object.categories : object.levels;
    const key = values.size > 1 ? `${mode}:multiple` : values.size === 0 || [...values][0] === '' ? `${mode}:unassigned` : `${mode}:${JSON.stringify([...values][0])}`;
    const group = groups.get(key);
    if (group) group.objects.push(object); else groups.set(key, { label, objects: [object] });
  }
  return [...groups].map(([key, group]) => row(key, group.label, group.objects, mode === 'category' ? group.label : '', mode === 'level' ? group.label : ''));
}

export interface QuantityIndex {
  buildRows(scope: readonly BimComponent[], mode: QuantityMode, language?: QuantityLanguage): QuantityRow[];
  summarize(scope: readonly BimComponent[], language?: QuantityLanguage): QuantityRow;
  aggregate(scope: readonly QuantityComponent[]): { count: number; identifiedObjects: number; metrics: Record<QuantityKey, QuantityMetricSummary> };
}

/** Build once per loaded model, then query scopes without merging the full model again. */
export function createQuantityIndex(universe: readonly QuantityComponent[]): QuantityIndex {
  const objects = mergeQuantityObjects(universe);
  const bySceneId = new Map<string, QuantityObject>();
  for (const object of objects) for (const id of object.componentIds) bySceneId.set(id, object);
  const select = (scope: readonly QuantityComponent[]): QuantityObject[] => {
    const selected = new Set<QuantityObject>();
    for (const component of scope) {
      const object = bySceneId.get(component.id);
      if (object) selected.add(object);
    }
    // Keep full-model order even when the selection arrives in a different order.
    if (selected.size === objects.length) return objects;
    return [...selected].sort((left, right) => left.ordinal - right.ordinal);
  };
  return {
    buildRows: (scope, mode, language = 'zh') => rowsForObjects(select(scope), mode, language),
    summarize: (scope, language = 'zh') => row('total', labels(language).total, select(scope), '', ''),
    aggregate(scope) {
      const items = select(scope);
      return { count: items.length, identifiedObjects: items.reduce((n, item) => n + Number(!!item.source), 0), metrics: totals(items) };
    },
  };
}

export function buildQuantityRows(components: readonly BimComponent[], mode: QuantityMode, language: QuantityLanguage = 'zh', universe: readonly BimComponent[] = components): QuantityRow[] {
  if (!components.length) return [];
  return createQuantityIndex(universe).buildRows(components, mode, language);
}

export function summarizeQuantities(components: readonly BimComponent[], language: QuantityLanguage = 'zh', universe: readonly BimComponent[] = components): QuantityRow {
  if (!components.length) return row('total', labels(language).total, [], '', '');
  return createQuantityIndex(universe).summarize(components, language);
}

export interface QuantityCsvContext {
  fileName?: string;
  projectGlobalId?: string;
  revision?: string;
  globalIds?: ReadonlyMap<string, string>;
  ifcSource?: boolean;
  language: QuantityLanguage;
  modelName: string;
  scope: string;
  mode?: QuantityMode;
  quantitySnapshotsExported?: boolean;
}

/** Read only on export. Large BV archives need not fit in a second ArrayBuffer. */
export async function quantityFileRevision(file: Blob): Promise<string> {
  const { sha256 } = await import('@noble/hashes/sha2.js');
  const hash = sha256.create();
  const stream = file.stream().getReader();
  try {
    for (;;) {
      const chunk = await stream.read();
      if (chunk.done) break;
      hash.update(chunk.value);
    }
    return 'sha256:' + Array.from(hash.digest(), byte => byte.toString(16).padStart(2, '0')).join('');
  } finally {
    stream.releaseLock();
    hash.destroy();
  }
}

const ifcGlobalId = /^[0-3][0-9A-Za-z_$]{21}$/u;

/** Validate against the entire model, including components outside the export scope. */
function globalIdColumns(context: QuantityCsvContext) {
  const counts = new Map<string, number>();
  for (const value of context.globalIds?.values() ?? []) {
    if (value) counts.set(value, (counts.get(value) ?? 0) + 1);
  }
  return (ids: readonly string[]) => {
    const values = ids.map(id => context.globalIds?.get(id) ?? '');
    const states = values.map(value => !value ? (context.ifcSource ? 'missing' : 'not-provided')
      : !ifcGlobalId.test(value) ? 'invalid' : counts.get(value) === 1 ? 'unique' : 'duplicate');
    // Do not let a malformed identifier insert a second entry in a grouped cell.
    return [values.map(value => value.replace(/[\r\n]/gu, ' ') || '—').join('\n'), states.join('\n')];
  };
}

function provenance(context: QuantityCsvContext): string[][] {
  const en = context.language === 'en';
  const revision = context.revision && /^sha256:[0-9a-f]{64}$/u.test(context.revision) ? context.revision : '';
  const project = context.projectGlobalId && ifcGlobalId.test(context.projectGlobalId) ? context.projectGlobalId : '';
  return [
    [en ? 'Source file' : '源文件', context.fileName || context.modelName],
    ['IfcProject.GlobalId', project || (en ? 'Unverified' : '未核实')],
    [en ? 'Model revision' : '模型版本摘要', revision || (en ? 'No verified digest' : '无可核对摘要')],
    [en ? 'GlobalId status' : 'GlobalId 状态说明', en
      ? 'In component ID order. Values are unique within this model, duplicate, missing, invalid or not-provided.'
      : '与构件标识逐行对应。unique 本版唯一，duplicate 重复，missing 缺失，invalid 无效，not-provided 未提供。'],
    [en ? 'Exported (UTC)' : '导出时间 (UTC)', new Date().toISOString()],
  ];
}

export function spreadsheetText(value: string): string {
  // Quoting alone does not stop spreadsheet programs evaluating user-controlled formulas.
  return /^[\s\u0000-\u001f]*[=+\-@]/u.test(value) || /^[\t\r\n]/u.test(value) ? `'${value}` : value;
}

export function csvCell(value: string | number | null): string {
  const text = typeof value === 'string' ? spreadsheetText(value) : String(value ?? '');
  return `"${text.replaceAll('"', '""')}"`;
}

export interface IfcQuantityField {
  definition: IfcModelQuantity;
  values: Map<string, IfcModelQuantity>;
  conflicts: Map<string, IfcModelQuantity[]>;
}

/** Use the same IFC field identity for the visible schedule and project queries. */
export function indexIfcFields(records: readonly Pick<BimComponent, 'id' | 'ifcQuantities'>[],
  maxFields = Infinity): Map<string, IfcQuantityField> {
  const fields = new Map<string, IfcQuantityField>();
  for (const record of records) {
    for (const item of record.ifcQuantities ?? []) {
      const key = JSON.stringify([item.group, item.name, item.metric, item.measurementMethod || '']);
      let field = fields.get(key);
      if (!field) {
        if (fields.size >= maxFields) throw new Error('模型统计资料超过可引用范围，请在源模型中缩小导出范围后重试。');
        field = { definition: item, values: new Map(), conflicts: new Map() };
        fields.set(key, field);
      }
      const prior = field.values.get(record.id);
      if (!prior) field.values.set(record.id, item);
      else if (field.conflicts.has(record.id) || prior.status !== item.status || prior.value !== item.value ||
        (prior.quantityId !== undefined && item.quantityId !== undefined && prior.quantityId !== item.quantityId)) {
        // The field resolves to competing source quantities on this occurrence.
        const originals = field.conflicts.get(record.id) ?? [prior];
        if (!originals.some(q => q === item || (item.quantityId !== undefined && q.quantityId === item.quantityId))) originals.push(item);
        field.conflicts.set(record.id, originals);
        field.values.set(record.id, { ...prior, rawValue: null, sourceUnit: null, value: null, status: 'invalid' });
      }
    }
  }
  return fields;
}

export function ifcFieldTotal(field: IfcQuantityField, ids: readonly string[]): QuantityMetricSummary {
  return summarizeMetricValues(ids, id => field.values.get(id) ?? { value: null, status: 'missing' });
}

export function ifcFieldCsv(rows: readonly QuantityRow[], summary: QuantityRow, field: IfcQuantityField, context: QuantityCsvContext): string {
  const en = context.language === 'en';
  const identity = globalIdColumns({ ...context, ifcSource: true });
  const { group, name, metric, measurementMethod } = field.definition;
  const unit = QUANTITY_DEFINITIONS[metric].unit;
  const lines: (string|number|null)[][] = [
    [en ? 'Model' : '模型', context.modelName], [en ? 'Scope' : '范围', context.scope],
    ...provenance(context),
    [en ? 'Source' : '来源', 'IFC IfcElementQuantity'], [en ? 'Set' : '数量集', group],
    [en ? 'Field' : '字段', name], [en ? 'Quantity type' : '数量类型', 'IfcQuantity'+metric[0]!.toUpperCase()+metric.slice(1)],
    [en ? 'Measurement method' : '计量方法', measurementMethod ?? ''],
    [en ? 'Grouping' : '分组', context.mode ?? 'component'],
    [en?'Name':'名称',en?'Category':'类别',en?'Level':'楼层',en?'Objects':'构件数',name+' ('+unit+')',
      en?'Available':'有效数',en?'Missing':'缺失数',en?'Invalid':'无效数',en?'Unavailable':'单位不可用数',en?'Overflow':'溢出',en?'Component IDs':'构件标识',
      'IFC GlobalId', en ? 'GlobalId status' : 'GlobalId 状态'],
  ];
  for (const row of [...rows, summary]) {
    const sum = ifcFieldTotal(field,row.componentIds);
    lines.push([row.label,row.category,row.level,row.count,sum.value,sum.available,sum.missing,sum.invalid,sum.unavailable,Number(sum.overflow),
      row === summary ? '' : row.componentIds.join('\n'), ...identity(row === summary ? [] : row.componentIds)]);
  }
  lines.push([], [en?'Component ID':'构件标识',en?'Set STEP ID':'数量集 STEP ID',en?'Quantity STEP ID':'数量 STEP ID',
    en?'Source value':'原始值', en?'Source unit':'原始单位', en?'Unit source':'单位来源', en?'SI factor':'换算系数',
    name+' ('+unit+')',en?'Status':'状态', 'IFC GlobalId', en ? 'GlobalId status' : 'GlobalId 状态']);
  for (const row of rows) for (const id of row.componentIds) {
    const conflicts = field.conflicts.get(id);
    for (const q of conflicts ?? [field.values.get(id)]) {
      lines.push([id,q?.setId ?? null,q?.quantityId ?? null,q?.rawValue ?? null,q?.sourceUnit ?? null,
        q?.unitSource ?? null,q?.factorToSI ?? null,q?.value ?? null,conflicts ? 'conflict' : q?.status ?? 'missing', ...identity([id])]);
    }
  }
  return '\ufeff' + lines.map(line => line.map(csvCell).join(',')).join('\r\n') + '\r\n';
}

/** UTF-8 BOM belongs in the returned text, so browser Blob downloads and direct writes agree. */
export function quantityCsv(rows: readonly QuantityRow[], context: QuantityCsvContext): string {
  const english = context.language === 'en';
  const modeNames: Record<QuantityMode, string> = english
    ? { component: 'Component', category: 'Category', level: 'Level' }
    : { component: '构件', category: '类别', level: '楼层' };
  const omitted = context.quantitySnapshotsExported === false && rows.every(item => !item.sources.length);
  const source = context.ifcSource
    ? (english ? 'IFC element records (counts only, IFC Qto values not aggregated)' : 'IFC 构件记录（仅计数，未汇总 IFC Qto）')
    : omitted ? (english ? 'Model component records (quantities omitted from export)' : '模型构件记录（未导出工程量）')
      : (english ? 'Revit instance built-in parameters; no regional deduction rules' : 'Revit 实例内置参数；未应用地区扣减规则');
  const metadata = english
    ? [['Model', context.modelName], ['Scope', context.scope], ['Source', source], ['Grouping', modeNames[context.mode ?? 'component']]]
    : [['模型', context.modelName], ['范围', context.scope], ['来源', source], ['分组', modeNames[context.mode ?? 'component']]];
  const head = english
    ? ['Key', 'Name', 'Category', 'Level', 'Quantity objects', 'Scene records', 'Duplicate source records', 'Component IDs', 'Source elements']
    : ['标识', '名称', '类别', '楼层', '计量对象数', '模型记录数', '重复来源记录数', '构件标识', '来源构件'];
  const names: Record<QuantityKey, string> = english ? { length: 'Length', area: 'Area', volume: 'Volume' } : { length: '长度', area: '面积', volume: '体积' };
  for (const key of QUANTITY_KEYS) {
    head.push(`${names[key]} (${QUANTITY_DEFINITIONS[key].unit})`, ...(english
      ? [`${names[key]} available`, `${names[key]} missing`, `${names[key]} invalid`, `${names[key]} unavailable`, `${names[key]} sum overflow`]
      : [`${names[key]}有效数`, `${names[key]}缺失数`, `${names[key]}无效数`, `${names[key]}读取失败数`, `${names[key]}合计溢出`]));
  }
  const identity = globalIdColumns(context);
  head.push('IFC GlobalId', english ? 'GlobalId status' : 'GlobalId 状态');
  const lines: (string | number | null)[][] = [...metadata, ...provenance(context), [], head];
  for (const item of rows) {
    const line: (string | number | null)[] = [item.key, item.label, item.category, item.level, item.count, item.recordCount, item.duplicateSources,
      item.componentIds.join('\n'), JSON.stringify(item.sources)];
    for (const key of QUANTITY_KEYS) {
      const metric = item.metrics[key];
      line.push(metric.value, metric.available, metric.missing, metric.invalid, metric.unavailable, metric.overflow ? (english ? 'Yes' : '是') : '');
    }
    line.push(...identity(item.componentIds));
    lines.push(line);
  }
  return '\ufeff' + lines.map(line => line.map(csvCell).join(',')).join('\r\n') + '\r\n';
}
