import type { BimComponent, BimModel } from './model.ts';
import { ASSISTANT_LIMITS, type AssistantContext, type AssistantEvidence, type AssistantScope } from './model-assistant.ts';
import { createQuantityIndex, QUANTITY_DEFINITIONS, QUANTITY_KEYS, type QuantityIndex, type QuantityKey, type QuantityMetricSummary } from './quantities.ts';
import { isReviewValueEmpty, mergeComponentProperties } from './review.ts';

type Plan = { intent: 'quantities' | 'components' | 'properties' | 'missing'; level?: string; category?: string; property?: string; metric?: QuantityKey };
interface Evidence {
  status: 'ok' | 'unavailable' | 'clarify';
  scope: AssistantScope;
  matchedRecords: number;
  summary: string;
  metrics?: Partial<Record<QuantityKey, QuantityMetricSummary & { unit: string; parameter: string }>>;
  samples?: string[];
}
interface QueryResult { evidence: Evidence; rows: AssistantEvidence[] }

const maxExamples = 5;
const maxLabel = 100;
const metricNames = { length: '长度', area: '面积', volume: '体积' };
const metricUnits = { length: 'm', area: 'm²', volume: 'm³' };
const indexes = new WeakMap<BimModel, QuantityIndex>();
const safeText = (text: string) => text.replace(/[\u0000-\u001f\u007f]/gu, ' ').slice(0, maxLabel);
const safeField = (value: unknown): value is string => typeof value === 'string' && value.length <= 256
  && value.trim().length > 0 && !/[\u0000-\u001f\u007f]/u.test(value);

function isPlan(input: unknown): input is Plan {
  if (!input || typeof input !== 'object' || Array.isArray(input)) return false;
  const plan = input as Record<string, unknown>;
  return typeof plan.intent === 'string' && ['quantities', 'components', 'properties', 'missing'].includes(plan.intent)
    && Object.keys(plan).every(key => ['intent', 'level', 'category', 'property', 'metric'].includes(key))
    && ['level', 'category', 'property'].every(key => plan[key] === undefined || safeField(plan[key]))
    && (plan.metric === undefined || (plan.intent === 'quantities' && QUANTITY_KEYS.some(key => plan.metric === key)))
    && (plan.property === undefined || plan.intent === 'properties' || plan.intent === 'missing');
}

/** Resolve selection/filter references against this model; never use data carried by stale references. */
function scopeRecords(ctx: AssistantContext, scope: AssistantScope): BimComponent[] {
  if (!ctx.model || (scope === 'filtered' && ctx.filtering)) return [];
  const accepted = scope === 'all' ? null : new Set((scope === 'selection' ? ctx.selected : ctx.filtered).map(item => item.id));
  const seen = new Set<string>();
  return ctx.model.components.filter(item => {
    if (seen.has(item.id) || (accepted && !accepted.has(item.id))) return false;
    seen.add(item.id);
    return true;
  });
}

export function buildAskContext(ctx: AssistantContext, scope: AssistantScope) {
  const records = scopeRecords(ctx, scope);
  const levels = new Set<string>();
  const categories = new Set<string>();
  for (const item of records) {
    if (item.category) categories.add(item.category);
    for (const level of item.levelNames) if (level) levels.add(level);
  }
  const bounded = (values: Set<string>) => [...values].filter(value => safeField(value) && value.length <= maxLabel).slice(0, 20);
  const listedLevels = bounded(levels);
  const listedCategories = bounded(categories);
  return { scope, recordCount: records.length, levels: listedLevels, categories: listedCategories,
    levelsTruncated: listedLevels.length < levels.size, categoriesTruncated: listedCategories.length < categories.size };
}

function row(label: string, detail: string, records: readonly BimComponent[]): AssistantEvidence {
  return { label, detail, totalRecords: records.length, componentIds: records.slice(0, ASSISTANT_LIMITS.sourceIds).map(record => record.id) };
}

function quantityResult(model: BimModel, records: BimComponent[], scope: AssistantScope, metric?: QuantityKey): QueryResult {
  let index = indexes.get(model);
  if (!index) { index = createQuantityIndex(model.components); indexes.set(model, index); }
  const total = index.summarize(records);
  const metrics: NonNullable<Evidence['metrics']> = {};
  const rows: AssistantEvidence[] = [];
  const details: string[] = [];
  let hasTotal = false;
  for (const key of metric ? [metric] : QUANTITY_KEYS) {
    const item = total.metrics[key];
    metrics[key] = { ...item, ...QUANTITY_DEFINITIONS[key] };
    const value = item.overflow ? '合计超出数值范围' : item.value === null ? '无可用原始量' : '有效值合计 ' + item.value + ' ' + metricUnits[key];
    const detail = metricNames[key] + '：' + value + '（有效 ' + item.available + '，缺失 ' + item.missing
      + '，无效 ' + item.invalid + '，读取失败 ' + item.unavailable + '）';
    hasTotal ||= item.value !== null;
    details.push(detail);
    rows.push({ label: metricNames[key], detail, componentIds: total.componentIds.slice(0, ASSISTANT_LIMITS.sourceIds), totalRecords: total.recordCount });
  }
  const summary = records.length + ' 条匹配记录涉及 ' + total.count + ' 个计量对象。' + details.join('。')
    + '。来源为 Revit 实例原始量。按来源去重，跨楼层对象取整体量，未做地区规则扣减。';
  return { evidence: { status: hasTotal ? 'ok' : 'unavailable', scope, matchedRecords: records.length, summary, metrics }, rows };
}

async function propertyResult(records: BimComponent[], scope: AssistantScope, plan: Plan, signal?: AbortSignal): Promise<QueryResult> {
  const evidence: Evidence = { status: 'clarify', scope, matchedRecords: records.length, summary: '' };
  if (!plan.property) {
    evidence.summary = '请指定要查询的参数名，可写成“属性组.参数名”。';
    return { evidence, rows: [] };
  }
  const key = plan.property;
  const missing: BimComponent[] = [];
  const examples: AssistantEvidence[] = [];
  let found = 0;
  let unreadable = 0;
  let identity: string | undefined;
  let lastYield = performance.now();
  for (const record of records) {
    if (performance.now() - lastYield >= 16) {
      await new Promise<void>(resolve => setTimeout(resolve, 0));
      signal?.throwIfAborted();
      lastYield = performance.now();
    }
    let groups;
    try { groups = mergeComponentProperties(record); } catch { unreadable++; continue; }
    let current: unknown;
    for (const [groupName, values] of Object.entries(groups)) {
      for (const [name, value] of Object.entries(values)) {
        if (key !== name && key !== groupName + '.' + name) continue;
        const field = JSON.stringify([groupName, name]);
        if (identity !== undefined && identity !== field) {
          evidence.summary = '参数名匹配多个字段，请用完整的“属性组.参数名”限定查询。';
          return { evidence, rows: [] };
        }
        identity = field;
        current = value;
      }
    }
    if (isReviewValueEmpty(current)) { missing.push(record); continue; }
    found++;
    if (plan.intent === 'properties' && examples.length < maxExamples) {
      const display = typeof current === 'object' ? '结构化属性值（未展开）' : safeText(String(current));
      examples.push(row(safeText(record.name || '未命名构件'), display, [record]));
    }
  }
  const detail = '检查模型导出的参数“' + key + '”：有值 ' + found + ' 条，缺失或空值 ' + missing.length + ' 条，读取失败 ' + unreadable + ' 条。';
  evidence.status = unreadable === records.length ? 'unavailable' : 'ok';
  evidence.summary = detail + (plan.intent === 'properties' && found > examples.length ? '仅列前 ' + examples.length + ' 个有值样例。' : '');
  if (plan.intent === 'missing') {
    evidence.samples = missing.slice(0, maxExamples).map(item => safeText(item.name || '未命名构件'));
    if (missing.length > maxExamples) evidence.summary += '仅列前 ' + maxExamples + ' 个缺失构件名称。';
    return { evidence, rows: missing.length ? [row('缺失或空值', detail, missing)] : [] };
  }
  evidence.samples = examples.map(item => item.label + '：' + item.detail);
  return { evidence, rows: examples };
}

/** Only evidence is suitable for sending. The separate rows keep scene IDs on the user's device. */
export async function runAskPlan(ctx: AssistantContext, scope: AssistantScope, plan: unknown, signal?: AbortSignal): Promise<QueryResult> {
  signal?.throwIfAborted();
  const empty = (status: Evidence['status'], summary: string): QueryResult => (
    { evidence: { status, scope, matchedRecords: 0, summary }, rows: [] }
  );
  if (!ctx.model) return empty('unavailable', '请先打开模型。');
  if (scope === 'filtered' && ctx.filtering) return empty('unavailable', '筛选仍在更新，请稍后重新提问。');
  if (!isPlan(plan)) return empty('clarify', '这个条件超出了当前查询范围，请指定楼层、类别、原始量或参数名。');
  const base = scopeRecords(ctx, scope);
  if (!base.length) return empty('unavailable', '当前查询范围没有构件记录。');
  if (plan.level && !base.some(item => item.levelNames.includes(plan.level!))) return empty('clarify', '当前范围没有名为“' + plan.level + '”的楼层，请核对名称。');
  if (plan.category && !base.some(item => item.category === plan.category)) return empty('clarify', '当前范围没有名为“' + plan.category + '”的类别，请核对名称。');
  const records = base.filter(item => (!plan.level || item.levelNames.includes(plan.level)) && (!plan.category || item.category === plan.category));
  let result: QueryResult;
  if (plan.intent === 'components') {
    const summary = '根据当前模型的构件记录，符合条件的共有 ' + records.length + ' 条。'
      + (records.length > maxExamples ? '仅列前 ' + maxExamples + ' 个构件名称。' : '');
    result = { evidence: { status: 'ok', scope, matchedRecords: records.length, summary,
      samples: records.slice(0, maxExamples).map(item => safeText(item.name || '未命名构件')) },
    rows: records.length ? [row('匹配的构件记录', summary, records)] : [] };
  } else if (!records.length) {
    result = empty('unavailable', '当前楼层和类别组合没有匹配的构件记录。');
  } else if (plan.intent === 'quantities') {
    result = quantityResult(ctx.model, records, scope, plan.metric);
  } else {
    result = await propertyResult(records, scope, plan, signal);
  }
  const scopeLabel = { all: '全部模型', selection: '当前选择', filtered: '当前筛选' }[scope];
  const range = [scopeLabel, plan.level && '楼层“' + plan.level + '”', plan.category && '类别“' + plan.category + '”'].filter(Boolean).join('，');
  result.evidence.summary = '查询范围：' + range + '。' + result.evidence.summary;
  return result;
}
