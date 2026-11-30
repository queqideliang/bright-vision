import assert from 'node:assert/strict';
import test from 'node:test';
import { strToU8, zipSync } from 'fflate';
import { parseModelZip } from '../src/import/parse.ts';
import { bindIndexedProperties, indexedPropertyBuffers, indexedPropertyStats, IndexedPropertyStore, modelForPropertyTransport } from '../src/property-store.ts';
import { exportVim } from '../src/export-vim.ts';
import { estimateVimExportMemory } from '../src/vim-export-capacity.ts';
import { ModelAssistant, type AssistantContext } from '../src/model-assistant.ts';
import type { BimModel } from '../src/model.ts';

const table = (values: unknown[]) => Object.fromEntries(values.map((value, index) => [String(index), value]));
function files(count = 4): Record<string, unknown> {
  const properties: Record<string, unknown> = { type: { rows: [2, 1, 2, -1] }, family: { rows: [] } };
  for (let i = 0; i < count; i++) properties[`p${i}`] = { rows: [0, 1, 0, i % 2, 1, 2, 2, -1, 2, 1, 1, -1, 3, 0, -1, -1], source: [3, 4, 5, 6] };
  return {
    'manifest.json': { parameterEncoding: 'bv-parameters-v1', lengthUnit: 'm' },
    'components/components00001.json': Array.from({ length: count }, (_, i) => ({ Id: `c${i}`, name: `墙${i}`, type: '墙', Nodes: ['n'], Property: `p${i}`, SymbolProperty: 'type', FamilyProperty: 'family' })),
    'nodes/n00001.json': { n: { geometry: 'g', material: 'm' } },
    'materials/m00001.json': { m: { color: '#b5c4d5' } },
    'geometries/g00001.json': { g: { type: 'MESH', positions: [0, 0, 0, 1, 0, 0, 0, 1, 0], indices: [0, 1, 2] } },
    'parameterDictionary/names00001.json': table(['长度', '数量', '__proto__', '空']),
    'parameterDictionary/groups00001.json': table(['PG_GEOMETRY']),
    'parameterDictionary/units00001.json': table(['DUT_METERS']),
    'parameterDictionary/strings00001.json': table(['0 m', '', '类型文字', 'source', '9223372036854775806', 'doc', 'root', '-1']),
    'parameterDictionary/numbers00001.json': strToU8('{"0":-0.0,"1":0,"2":42}'),
    'parameterDictionary/definitions00001.json': table([[0, 0, 0, 0, 2, 7], [1, 1, 0, 0, 1, 7], [2, 2, 0, 0, 3, 7], [3, 3, 0, 0, 0, 7]]),
    'properties/p00001.json': properties,
  };
}
function archive(data: Record<string, unknown>): Uint8Array {
  return zipSync(Object.fromEntries(Object.entries(data).map(([name, value]) => [name, value instanceof Uint8Array ? value : strToU8(JSON.stringify(value))])));
}
async function parse(data: Record<string, unknown>, indexed: boolean) {
  return parseModelZip(archive(data), 'same.zip', undefined, undefined, undefined, { propertyMode: indexed ? 'indexed' : 'eager' });
}
function sameProperties(left: BimModel, right: BimModel) {
  assert.equal(left.components.length, right.components.length);
  for (let i = 0; i < left.components.length; i++) {
    for (const field of ['properties', 'typeProperties', 'familyProperties'] as const) assert.deepEqual(left.components[i][field], right.components[i][field]);
  }
}

test('indexed transport validates all rows without materialization and transfers bounded shared pages', async () => {
  const eager = await parse(files(1001), false), compact = await parse(files(1001), true);
  assert(compact.indexedProperties);
  assert.equal(indexedPropertyStats(compact), undefined);
  assert.equal(Object.keys(compact.components[0].properties).length, 0);
  const buffers = indexedPropertyBuffers(compact);
  assert(buffers.length < 10, 'one transferable page serves many parameter records');
  assert.equal(new Set(buffers).size, buffers.length);
  assert(buffers.every(buffer => buffer.byteLength > 0));
  const received = structuredClone(compact, { transfer: buffers });
  assert.equal(compact.indexedProperties.records.p0.rows.byteLength, 0);
  bindIndexedProperties(received);
  assert.equal(indexedPropertyStats(received)?.decodedRecords, 0);
  assert(Object.is(received.components[0].properties['数值原始值（Revit 内部单位）']['长度'], -0));
  assert(Object.is(received.components[1].properties['数值原始值（Revit 内部单位）']['长度'], 0));
  assert.equal(received.components[0].properties['参数']['__proto__'], '');
  assert.equal(received.components[0].properties['来源标识']['ElementId'], '9223372036854775806');
  assert.equal(received.components[0].typeProperties, received.components[1].typeProperties);
  sameProperties(received, eager);
  assert.deepEqual(received.geometries, structuredClone(eager.geometries));
  assert.deepEqual(received.nodes, structuredClone(eager.nodes));
  assert.deepEqual(received.stats, eager.stats);
  assert(indexedPropertyStats(received)!.cachedRecords <= 256);
  assert(indexedPropertyStats(received)!.retainedBytes <= indexedPropertyStats(received)!.maximumBytes);
  assert(indexedPropertyStats(received)!.evictions > 0);
});

test('retransmitting bound models and VIM capacity estimation never invoke property getters', async () => {
  const model = bindIndexedProperties(await parse(files(30), true));
  const statsBefore = indexedPropertyStats(model);
  const estimate = estimateVimExportMemory(model, 1024 ** 3);
  assert(estimate.additionalMemoryBytes > 0);
  const transfer = modelForPropertyTransport(model);
  assert.deepEqual(indexedPropertyStats(model), statsBefore);
  assert.equal(Object.getOwnPropertyDescriptor(transfer.components[0], 'properties')?.get, undefined);
  const received = structuredClone(transfer);
  assert.equal(Object.keys(received.components[0].properties).length, 0);
  bindIndexedProperties(received);
  assert.equal(indexedPropertyStats(received)?.decodedRecords, 0);
  assert.equal(received.components[0].typeProperties['参数']['__proto__'], '类型文字');
  assert.deepEqual(indexedPropertyStats(model), statsBefore, 'receiving worker has an independent cache');
});

test('on-demand VIM conversion is byte-identical and model assistant retains property queries', async () => {
  const eager = await parse(files(4), false);
  const compact = await parse(files(4), true);
  const options = { createdAt: new Date('2026-11-02T00:00:00Z'), modelId: '11111111-1111-4111-8111-111111111111', revisionId: '22222222-2222-4222-8222-222222222222' };
  assert.deepEqual(exportVim(compact, options).bytes, exportVim(eager, options).bytes);
  const context = (model: BimModel): AssistantContext => ({ model, filtered: model.components, selected: [model.components[0]], filtering: false, filterDescription: 'all' });
  for (const query of ['selected properties', 'missing property: 长度', 'find: 类型文字']) {
    assert.deepEqual(new ModelAssistant().query(query, context(compact)), new ModelAssistant().query(query, context(eager)));
  }
});

test('byte-bound cache evicts and oversize records remain correct without being retained', async () => {
  const compact = await parse(files(3), true);
  const store = new IndexedPropertyStore(compact.parameterDictionary!, compact.indexedProperties!, 3000, 2);
  store.get('p0'); store.get('p1'); store.get('p2');
  assert(store.stats.evictions >= 1); assert(store.stats.retainedBytes <= 3000);
  const zero = new IndexedPropertyStore(compact.parameterDictionary!, compact.indexedProperties!, 0, 0);
  assert.deepEqual(zero.get('p0'), store.get('p0'));
  assert.equal(zero.stats.cachedRecords, 0); assert.equal(zero.stats.retainedBytes, 0);
  assert.equal(zero.get(null), zero.get(undefined));
  assert.throws(() => zero.get('missing'), /引用丢失/u);
});

test('malformed or conflicting unqueried property rows still reject during indexed import', async () => {
  for (const record of [{ rows: [99, 1, 0, 0] }, { rows: [0, 1, 0, 0, 0, 1, 0, 1] }, { rows: [], source: [0, 1, 2, 99] }]) {
    const data = files(); (data['properties/p00001.json'] as Record<string, unknown>).unreferenced = record;
    await assert.rejects(parse(data, true), /共享参数/u);
  }
  const same = files(); same['properties/p00002.json'] = { p0: (same['properties/p00001.json'] as Record<string, unknown>).p0 };
  await parse(same, true);
  const different = files(); different['properties/p00002.json'] = { p0: { rows: [0, 1, 0, 1] } };
  await assert.rejects(parse(different, true), /数据冲突/u);
});

test('legacy property mode and missing indexed references preserve previous warnings and empty behavior', async () => {
  const data = files();
  data['components/components00001.json'] = [{ Id: 'one', Nodes: ['n'], Property: 'missing', SymbolProperty: '' }];
  const eager = await parse(data, false), indexed = bindIndexedProperties(await parse(data, true));
  sameProperties(indexed, eager); assert.deepEqual(indexed.warnings, eager.warnings);
  for (const key of Object.keys(data)) if (key.startsWith('parameterDictionary/')) delete data[key];
  data['manifest.json'] = { lengthUnit: 'm' }; data['properties/p00001.json'] = {};
  const legacy = await parse(data, true);
  assert.equal(legacy.indexedProperties, undefined);
  assert.equal(bindIndexedProperties(legacy), legacy); assert.equal(modelForPropertyTransport(legacy), legacy);
});
