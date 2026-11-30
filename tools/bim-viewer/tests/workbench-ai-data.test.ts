import assert from 'node:assert/strict';
import test from 'node:test';
import { createDemoModel } from '../src/demo.ts';
import type { BimComponent } from '../src/model.ts';
import type { AssistantContext } from '../src/model-assistant.ts';
import { QUANTITY_DEFINITIONS, type QuantitySnapshot } from '../src/quantities.ts';
import { buildAskContext, runAskPlan } from '../src/workbench-ai-data.ts';

function snapshot(id: string, volume: number): QuantitySnapshot {
  return { schemaVersion: 1, source: 'revit-parameters',
    sourceElement: { uniqueId: id, elementId: id, documentScope: 'private-document', linkInstanceScope: '' },
    metrics: { length: { ...QUANTITY_DEFINITIONS.length, status: 'missing', value: null },
      area: { ...QUANTITY_DEFINITIONS.area, status: 'missing', value: null },
      volume: { ...QUANTITY_DEFINITIONS.volume, status: 'available', value: volume } } };
}
function context(input: Partial<BimComponent>[]): AssistantContext {
  const model = createDemoModel();
  const wall = model.components[0]!;
  model.components = input.map((record, index) => ({ ...wall, id: 'private-id-' + index, properties: {}, typeProperties: {}, familyProperties: {}, ...record }));
  return { model, filtered: model.components, selected: [], filtering: false, filterDescription: '' };
}

test('the planning catalog is bounded and only carries category and level labels from the chosen scope', () => {
  const ctx = context(Array.from({ length: 60 }, (_, i) => ({
    name: 'secret component name', category: '类别' + i, levelNames: ['楼层' + i], properties: { private: { email: 'secret@example.com' } },
  })));
  const catalog = buildAskContext(ctx, 'all');
  assert.equal(catalog.recordCount, 60);
  assert.ok(catalog.levelsTruncated && catalog.categoriesTruncated);
  assert.ok(Buffer.byteLength(JSON.stringify(catalog)) < 48000);
  assert.doesNotMatch(JSON.stringify(catalog), /private|secret|合成数据/);
  ctx.selected = [{ ...ctx.model!.components[0]!, category: '伪造名称' }];
  const selected = buildAskContext(ctx, 'selection');
  assert.equal(selected.recordCount, 1);
  assert.deepEqual(selected.categories, ['类别0']);
  assert.deepEqual(buildAskContext({ ...ctx, filtering: true }, 'filtered').levels, []);
});

test('filtered quantities use the full-model source identity and distinguish zero, missing and conflicting quantities', async () => {
  const ctx = context([
    { quantitySnapshot: snapshot('a', 2.25) }, { quantitySnapshot: snapshot('a', 2.25) },
    { quantitySnapshot: snapshot('b', 0) }, {}, { quantitySnapshot: snapshot('c', 7) },
    { levelNames: ['二层'], quantitySnapshot: snapshot('c', 9) },
  ]);
  const result = await runAskPlan(ctx, 'all', { intent: 'quantities', level: '一层', category: '墙', metric: 'volume' });
  assert.equal(result.evidence.status, 'ok');
  assert.equal(result.evidence.matchedRecords, 5);
  assert.deepEqual(result.evidence.metrics?.volume, {
    ...QUANTITY_DEFINITIONS.volume, value: 2.25, available: 2, missing: 1, invalid: 1, unavailable: 0, overflow: false,
  });
  assert.deepEqual(Object.keys(result.evidence.metrics!), ['volume']);
  assert.deepEqual(result.rows[0]!.componentIds, ctx.model!.components.map(item => item.id));
  assert.doesNotMatch(JSON.stringify(result.evidence), /private-id|private-document/);
  const missing = await runAskPlan(ctx, 'all', { intent: 'quantities', metric: 'area' });
  assert.equal(missing.evidence.status, 'unavailable');
  assert.equal(missing.evidence.metrics?.area?.value, null);
});

test('unknown conditions and non-existent labels never fall back to querying every component', async () => {
  const ctx = context([{ levelNames: ['三层'] }, { levelNames: ['一层'], category: '楼板' }]);
  for (const plan of [
    { intent: 'quantities', level: '三' }, { intent: 'components', category: '所有墙体' },
    { intent: 'quantities', material: '钢材' }, { intent: 'quantities', metric: 'price' }, { intent: 'missing' },
    { intent: { toString: null } },
  ]) assert.equal((await runAskPlan(ctx, 'all', plan)).evidence.status, 'clarify');
  const zero = await runAskPlan(ctx, 'all', { intent: 'components', category: '楼板', level: '三层' });
  assert.equal(zero.evidence.matchedRecords, 0);
  assert.equal(zero.evidence.status, 'ok');
  assert.deepEqual(zero.rows, []);
  assert.equal((await runAskPlan(ctx, 'selection', { intent: 'quantities' })).evidence.status, 'unavailable');
});

test('required properties use review precedence, flag group ambiguity and keep source IDs local', async () => {
  const ctx = context([
    { properties: { '交付': { '编码': 0 } } }, { properties: { '交付': { '编码': false } } },
    { properties: { '交付': { '编码': '' } }, typeProperties: { '交付': { '编码': '不应覆盖实例' } } },
    { properties: { '设备': { '编码': '其他字段' } } },
    { name: '', properties: {} },
  ]);
  assert.equal((await runAskPlan(ctx, 'all', { intent: 'missing', property: '编码' })).evidence.status, 'clarify');
  const result = await runAskPlan(ctx, 'all', { intent: 'missing', property: '交付.编码' });
  assert.equal(result.evidence.status, 'ok');
  assert.match(result.evidence.summary, /有值 2 条，缺失或空值 3 条/);
  assert.deepEqual(result.rows[0]!.componentIds, ctx.model!.components.slice(2).map(item => item.id));
  assert.doesNotMatch(JSON.stringify(result.evidence), /private-id|不应覆盖实例|其他字段/);
  const values = await runAskPlan(ctx, 'all', { intent: 'properties', property: '交付.编码' });
  assert.deepEqual(values.rows.map(item => item.detail), ['0', 'false']);
});
