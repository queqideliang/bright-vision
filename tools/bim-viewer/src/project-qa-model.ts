import { createQuantityIndex, QUANTITY_DEFINITIONS, QUANTITY_KEYS, summarizeMetricValues } from './quantities.ts';
import type { QuantityComponent, QuantityKey, QuantityMetricSummary } from './quantities.ts';
import type { BimModel, IfcModelQuantity } from './model.ts';

type RecordData = QuantityComponent & { ifcQuantities?: IfcModelQuantity[] };
type ModelData = Pick<BimModel, 'name' | 'source'> & { components: readonly RecordData[] };
type Aggregate = QuantityMetricSummary & { unit: 'm' | 'm2' | 'm3' };
type NamedQuantity = Aggregate & Pick<IfcModelQuantity, 'group' | 'name' | 'metric'>;
export interface ProjectModelFact {
  scope: 'model' | 'category' | 'level' | 'level-category';
  category: string | null;
  level: string | null;
  components: number;
  objects: number;
  identifiedObjects: number;
  source: 'revit-parameters' | 'model-records' | 'ifc';
  metrics: Record<QuantityKey, Aggregate>;
  ifcQuantities?: NamedQuantity[];
}
export interface ProjectModelDocument {
  kind: 'model';
  title: string;
  passages: { location: string; text: string; fact?: ProjectModelFact }[];
}

const labels = { length: '长度', area: '面积', volume: '体积' };
const displayUnits = { m: 'm', m2: 'm²', m3: 'm³' };
const wallCategories = new Set(['墙', '墙体', 'wall', 'walls', 'ifcwall', 'ifcwallstandardcase', 'ifcwallelementedcase']);
const wallUnion = '墙体（全部墙类）';
const tooLarge = '模型统计资料超过可引用范围，请在源模型中缩小导出范围后重试。';
const hasUnsafeLabel = (value: string) => /[\u0000-\u001f\u007f]/u.test(value);

function namedTotals(records: readonly RecordData[]): NamedQuantity[] {
  const fields = new Map<string, { quantity: IfcModelQuantity; values: Map<string, IfcModelQuantity> }>();
  for (const record of records) {
    for (const item of record.ifcQuantities ?? []) {
      const key = JSON.stringify([item.group, item.name, item.metric]);
      let field = fields.get(key);
      if (!field) {
        if (fields.size >= 64) throw new Error(tooLarge);
        field = { quantity: item, values: new Map() };
        fields.set(key, field);
      }
      const prior = field.values.get(record.id);
      // Two relations can reference the same instance quantity. Conflicting
      // definitions for one product cannot silently become two contributions.
      if (prior && (prior.value !== item.value || prior.status !== item.status)) {
        field.values.set(record.id, { ...item, value: null, status: 'invalid' });
      } else if (!prior) field.values.set(record.id, item);
    }
  }
  return [...fields.values()].map(({ quantity: { name, group, metric }, values }) => {
    const sum = summarizeMetricValues([...values.values()], item => item);
    sum.missing += records.length - values.size;
    return { name, group, metric, unit: QUANTITY_DEFINITIONS[metric].unit, ...sum };
  });
}

function metricText(label: string, total: Aggregate) {
  const unit = displayUnits[total.unit];
  const amount = total.overflow ? '合计溢出' : total.value === null ? '无可用合计' : '有效合计 ' + total.value + ' ' + unit;
  return label + '（' + unit + '）' + amount + '，有效 ' + total.available + '、缺失 ' + total.missing + '、无效 ' + total.invalid + '、读取或单位不可用 ' + total.unavailable;
}

interface Group {
  category: string | null;
  level: string | null;
  records: RecordData[];
  unionCategories?: Set<string>;
}

/** Model-wide source identity is resolved before selecting a floor/category.
 * Floors overlap for multi-storey elements; none of these totals is apportioned. */
export async function buildModelQaDocument(model: ModelData, options: { signal?: AbortSignal } = {}): Promise<ProjectModelDocument> {
  const signal = options.signal;
  signal?.throwIfAborted();
  const name = model.name.split(/[\\/]/u).at(-1)?.trim().replace(/[\u0000-\u001f\u007f]/gu, ' ') || '未命名模型';
  const result: ProjectModelDocument = { kind: 'model', title: name.slice(0, 180) + ' · 模型统计', passages: [] };
  const all: Group = { category: null, level: null, records: [] };
  const groups = new Map<string, Group>();
  const ids = new Set<string>();
  let textLength = 0;
  let yieldedAt = Date.now();
  const yieldIfBusy = async () => {
    if (Date.now() - yieldedAt >= 20) {
      await new Promise<void>(resolve => setTimeout(resolve, 0));
      signal?.throwIfAborted();
      yieldedAt = Date.now();
    }
  };
  const add = (item: RecordData, category: string | null, level: string | null, union = false) => {
    const key = JSON.stringify([category, level, union]);
    let group = groups.get(key);
    if (!group) {
      if (groups.size >= 6000) throw new Error(tooLarge);
      group = { category, level, records: [], ...(union ? { unionCategories: new Set<string>() } : {}) };
      groups.set(key, group);
    }
    group.records.push(item);
    group.unionCategories?.add(item.category);
  };
  for (const component of model.components) {
    if (ids.has(component.id)) continue;
    ids.add(component.id);
    all.records.push(component);
    const category = component.category || '';
    const levels = new Set(component.levelNames.filter(Boolean));
    if (!levels.size) levels.add('');
    if (hasUnsafeLabel(category) || [...levels].some(hasUnsafeLabel)) throw new Error('模型的类别或楼层名称含有无法引用的控制字符。');
    add(component, category, null);
    const wall = wallCategories.has(category.trim().toLowerCase());
    if (wall) add(component, wallUnion, null, true);
    for (const level of levels) {
      add(component, null, level);
      add(component, category, level);
      if (wall) add(component, wallUnion, level, true);
    }
    if (ids.size % 512 === 0) await yieldIfBusy();
  }
  const indexed = createQuantityIndex(all.records);
  const ifc = model.source?.format === 'IFC';
  const source: ProjectModelFact['source'] = ifc ? 'ifc' : all.records.some(record => record.quantitySnapshot) ? 'revit-parameters' : 'model-records';
  const provenance = ifc ? 'IFC 实例记录与文件声明的命名工程量' : source === 'revit-parameters' ? 'BV 模型中导出的 Revit 实例原始参数' : '模型构件记录，未提供可核验的 Revit 实例原始量快照';
  for (const group of [all, ...groups.values()]) {
    await yieldIfBusy();
    const { category, level, records } = group;
    if (group.unionCategories && group.unionCategories.size < 2) continue;
    if (group.unionCategories && groups.has(JSON.stringify([wallUnion, level, false]))) throw new Error('模型实际类别与墙类合计名称相同，无法区分，请调整源分类。');
    const scope = category === null ? level === null ? 'model' : 'level' : level === null ? 'category' : 'level-category';
    const location = [level !== null && '楼层「' + (level || '未指定楼层') + '」', category !== null && '类别「' + (category || '未分类') + '」'].filter(Boolean).join(' · ') || '全模型';
    if (location.length > 220) throw new Error('楼层或类别名称过长，无法保留完整模型出处。');
    const totals = indexed.aggregate(records);
    const metrics = Object.fromEntries(QUANTITY_KEYS.map(key => [key, { unit: QUANTITY_DEFINITIONS[key].unit, ...totals.metrics[key] }])) as ProjectModelFact['metrics'];
    const fact: ProjectModelFact = { scope, category, level, source, components: records.length, objects: totals.count,
      identifiedObjects: ifc ? records.length : totals.identifiedObjects, metrics };
    const definitions = ifc ? namedTotals(records) : [];
    if (definitions.length) fact.ifcQuantities = definitions;
    const base = '模型「' + result.title.slice(0, -' · 模型统计'.length) + '」，' + location + '。来源为' + provenance + '。'
      + '构件记录数 ' + fact.components + '，计量对象数 ' + fact.objects + '，其中有可识别来源的对象 ' + fact.identifiedObjects + '。'
      + (ifc ? '按 IFC 实例计数，净量和毛量分别列示。' : '同一来源及链接实例去重，缺少来源时按记录计数。')
      + '跨楼层对象取整体量，各楼层结果不可相加。';
    const units = QUANTITY_KEYS.map(key => metricText(labels[key], metrics[key])).join('。') + '。';
    const note = source === 'revit-parameters' ? '参数分别为 CURVE_ELEM_LENGTH、HOST_AREA_COMPUTED、HOST_VOLUME_COMPUTED。未做地区规则扣减。'
      : ifc ? '通用长度、面积、体积无统一取值口径，IFC 命名量按各字段列示。' : '';
    const passage = { location, text: base + units + note, fact };
    result.passages.push(passage);
    textLength += passage.text.length;
    for (const item of definitions) {
      const text = metricText(item.group + '.' + item.name, item) + '。';
      if (hasUnsafeLabel(item.name) || hasUnsafeLabel(item.group) || text.length > 3500 - base.length) throw new Error(tooLarge);
      if (passage.text.length + text.length <= 3500) passage.text += text;
      else { result.passages.push({ location, text: base + text }); textLength += base.length; }
      textLength += text.length;
    }
    if (textLength > 1_200_000 || result.passages.length > 6000) throw new Error(tooLarge);
  }
  signal?.throwIfAborted();
  return result;
}
