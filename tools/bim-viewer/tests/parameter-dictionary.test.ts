import assert from 'node:assert/strict';
import test from 'node:test';
import { strToU8, zipSync } from 'fflate';
import { parseModelZip, MODEL_LIMITS } from '../src/import/parse.ts';
import { PARAMETER_ENCODING, ParameterDictionary } from '../src/import/parameter-dictionary.ts';
import { ImportMemoryBudget } from '../src/import/capacity.ts';

const table = (items: unknown[]) => Object.fromEntries(items.map((value, index) => [String(index), value]));
function files(): Record<string, unknown> {
  return {
    'manifest.json': { parameterEncoding: PARAMETER_ENCODING, lengthUnit: 'm', parameterDictionary: {
      encoding: PARAMETER_ENCODING, names: 6, groups: 1, units: 2, strings: 10, numbers: 2, definitions: 5,
    } },
    'components/components00001.json': [{ Id: 'wall', Nodes: ['n'], Property: 'p', SymbolProperty: 'type', FamilyProperty: 'empty' }],
    'nodes/n00001.json': { n: { geometry: 'g', material: 'm' } },
    'materials/m00001.json': { m: { color: '#b5c4d5' } },
    'geometries/g00001.json': { g: { type: 'MESH', positions: [0, 0, 0, 1, 0, 0, 0, 1, 0], indices: [0, 1, 2] } },
    'parameterDictionary/names00001.json': table(['长度', '长度 [7]', '数量', '备注', '未定义', '原始长度']),
    'parameterDictionary/groups00001.json': table(['autodesk.parameter.group:geometry-1.0.0']),
    'parameterDictionary/units00001.json': table(['autodesk.unit.unit:meters-1.0.0', '']),
    'parameterDictionary/strings00001.json': table(['7', '8', '9', '10', '3048 mm', '', 'source-uid', '9007199254740993', 'doc', 'link']),
    'parameterDictionary/numbers00001.json': table([10.123456789012345, 42]),
    'parameterDictionary/definitions00001.json': table([
      [0, 5, 0, 0, 2, 0], [1, 5, 0, 0, 2, 0], [2, 2, 0, 1, 1, 1], [3, 3, 0, 1, 3, 2], [4, 4, 0, 1, 0, 3],
    ]),
    'properties/p00001.json': {
      p: { rows: [0, 1, 4, 0, 1, 1, 4, 0, 2, 2, 1, -1, 3, 1, 5, -1, 4, 0, -1, -1], source: [6, 7, 8, 9] },
      type: { rows: [3, 1, 5, -1] }, empty: { rows: [] },
    },
  };
}
function archive(input: Record<string, unknown>, prefix = '') {
  return zipSync(Object.fromEntries(Object.entries(input).reverse().map(([name, value]) => [prefix + name, strToU8(JSON.stringify(value))])));
}
function legacy(): Record<string, unknown> {
  const data = files();
  for (const name of Object.keys(data)) if (name.startsWith('parameterDictionary/')) delete data[name];
  data['manifest.json'] = { lengthUnit: 'm' };
  data['properties/p00001.json'] = {
    p: { 参数: { 长度: '3048 mm', '长度 [7]': '3048 mm', 数量: 42, 备注: '', 未定义: null },
      '数值原始值（Revit 内部单位）': { 长度: 10.123456789012345, '长度 [7]': 10.123456789012345 },
      来源标识: { UniqueId: 'source-uid', ElementId: '9007199254740993', DocumentScope: 'doc', LinkInstanceScope: 'link' } },
    type: { 参数: { 备注: '' }, '数值原始值（Revit 内部单位）': {} },
    empty: { 参数: {}, '数值原始值（Revit 内部单位）': {} },
  };
  return data;
}

test('indexed and legacy ZIPs recover identical complete properties, raw values, source IDs and geometry', async () => {
  for (const prefix of ['', '模型/']) {
    const indexed = await parseModelZip(archive(files(), prefix), 'same.zip');
    const old = await parseModelZip(archive(legacy(), prefix), 'same.zip');
    assert.deepEqual(indexed.components, old.components);
    assert.deepEqual(indexed.stats, old.stats);
    assert.deepEqual(indexed.geometries, old.geometries);
    assert.deepEqual(indexed.nodes, old.nodes);
    assert.deepEqual(indexed.materials, old.materials);
    assert.deepEqual(indexed.units, old.units);
    assert.equal(indexed.parameterDictionary?.groups[0], 'autodesk.parameter.group:geometry-1.0.0');
    assert.equal(indexed.parameterDictionary?.units[0], 'autodesk.unit.unit:meters-1.0.0');
    assert.deepEqual(indexed.parameterDictionary?.definitions[0], [0, 5, 0, 0, 2, 0]);
    assert.equal(old.parameterDictionary, undefined);
  }
});

test('global indices span chunks and table ordering permits forward definitions', async () => {
  const data = files();
  data['parameterDictionary/names00001.json'] = { '0': '长度', '1': '长度 [7]' };
  data['parameterDictionary/names00002.json'] = { '2': '数量', '3': '备注', '4': '未定义', '5': '原始长度' };
  const model = await parseModelZip(archive(data), 'chunks.zip');
  assert.equal(model.components[0].properties['参数']['长度 [7]'], '3048 mm');
  assert.equal(model.parameterDictionary?.names.length, 6);
});

test('unknown/missing declaration, legacy mixing and unsupported dictionary file reject', async () => {
  for (const manifest of [{}, { parameterEncoding: 'future' }, { parameterEncoding: 1 }]) {
    const data = files(); data['manifest.json'] = manifest;
    await assert.rejects(parseModelZip(archive(data), 'bad.zip'), /参数编码|声明/u);
  }
  const mixed = files(); mixed['properties/p00001.json'] = legacy()['properties/p00001.json'];
  await assert.rejects(parseModelZip(archive(mixed), 'bad.zip'), /混用/u);
  const unknown = files(); unknown['parameterDictionary/surprise00001.json'] = {};
  await assert.rejects(parseModelZip(archive(unknown), 'bad.zip'), /文件名|表类型/u);
});

test('empty tables and empty records are valid while advertised missing rows reject', async () => {
  const data = files();
  for (const name of Object.keys(data)) if (name.startsWith('parameterDictionary/')) delete data[name];
  data['manifest.json'] = { parameterEncoding: PARAMETER_ENCODING };
  data['properties/p00001.json'] = { p: { rows: [] }, type: { rows: [] }, empty: { rows: [] } };
  const result = await parseModelZip(archive(data), 'empty.zip');
  assert.equal(Object.keys(result.components[0].properties['参数']).length, 0);
  const missing = files(); delete missing['parameterDictionary/numbers00001.json'];
  await assert.rejects(parseModelZip(archive(missing), 'bad.zip'), /数量与清单/u);
});

test('duplicate, sparse, fractional and out-of-range dictionary references reject before exposing properties', async () => {
  const changes: Array<(data: Record<string, unknown>) => void> = [
    data => { data['parameterDictionary/names00002.json'] = { '0': 'overwrite' }; },
    data => { data['parameterDictionary/names00002.json'] = { '7': 'gap' }; },
    data => { data['parameterDictionary/names00002.json'] = { '01': 'alias' }; },
    data => { data['parameterDictionary/names00002.json'] = { '2147483648': 'oversized' }; },
    data => { data['parameterDictionary/definitions00001.json'] = { '0': [6, 5, 0, 0, 2, 0] }; },
    data => { data['parameterDictionary/definitions00001.json'] = { '0': [0, 5, 0.5, 0, 2, 0] }; },
    data => { data['parameterDictionary/definitions00001.json'] = { '0': [0, 5, 0, 0, 5, 0] }; },
    data => { data['parameterDictionary/strings00001.json'] = { '0': 7 }; },
    data => { data['parameterDictionary/numbers00001.json'] = { '0': '10' }; },
  ];
  for (const change of changes) {
    const data = files(); change(data);
    await assert.rejects(parseModelZip(archive(data), 'bad.zip'), /共享参数/u);
  }
});

test('invalid property rows, duplicate assigned names and malformed provenance reject', async () => {
  for (const record of [
    { rows: [0, 1, 4] }, { rows: [99, 1, 4, 0] }, { rows: [0.5, 1, 4, 0] },
    { rows: [0, 3, 4, 0] }, { rows: [0, 1, -1, 0] }, { rows: [0, 0, 4, 0] },
    { rows: [0, 2, 99, 0] }, { rows: [0, 1, 4, -2] }, { rows: [0, 1, 4, 99] },
    { rows: [0, 1, 4, 0, 0, 1, 4, 0] }, { rows: [], source: [6, 7, 8] }, { rows: [], source: [6, 7, 8, -1] },
  ]) {
    const data = files(); data['properties/p00001.json'] = { p: record };
    await assert.rejects(parseModelZip(archive(data), 'bad.zip'), /共享参数/u);
  }
});

test('dictionary records and retained bytes consume model limits', async () => {
  await assert.rejects(parseModelZip(archive(files()), 'small.zip', undefined, { ...MODEL_LIMITS, records: 5 }), /记录|索引/u);
  const memory = new ImportMemoryBudget({ ...MODEL_LIMITS, memoryBytes: 100, heapBytes: 100 });
  const dictionary = new ParameterDictionary(memory, 10);
  assert.throws(() => dictionary.add('names', '0', 'a'), /预算/u);
});

test('signed zero survives property sharing and conflicting duplicate property IDs reject', async () => {
  const data = files();
  data['components/components00001.json'] = [{ Id: 'wall', Nodes: ['n'], Property: 'minus', SymbolProperty: 'plus' }];
  data['properties/p00001.json'] = { minus: { rows: [0, 1, 4, 0] }, plus: { rows: [0, 1, 4, 1] } };
  // 模拟 C# 的 NumberValue 输出，不能用 JS JSON.stringify 生成负零，否则夹具本身就丢失符号。
  const signedArchive = () => zipSync(Object.fromEntries(Object.entries(data).map(([name, value]) => [name,
    strToU8(name === 'parameterDictionary/numbers00001.json' ? '{"0":-0.0,"1":0}' : JSON.stringify(value))])));
  const model = await parseModelZip(signedArchive(), 'signed-zero.zip');
  assert(Object.is(model.parameterDictionary?.numbers[0], -0));
  assert(Object.is(model.components[0].properties['数值原始值（Revit 内部单位）']['长度'], -0));
  assert(Object.is(model.components[0].typeProperties['数值原始值（Revit 内部单位）']['长度'], 0));
  data['properties/p00002.json'] = { minus: { rows: [0, 1, 4, 1] } };
  await assert.rejects(parseModelZip(signedArchive(), 'conflict.zip'), /数据冲突/u);
});
