import assert from 'node:assert/strict';
import test from 'node:test';
import { ComponentIndex, revitElementId } from '../src/component-index.ts';
import type { BimComponent, BimModel } from '../src/model.ts';
import { finishGeometryPreview } from '../src/staged-model.ts';

test('a complete Revit ID finds all placements and respects storey, category and text filters', () => {
  const door = { id: 'local-a', name: 'Sample door', family: 'Test Leaf', type: 'D',
    category: 'Doors', categoryCode: '', levels: ['A'], triangles: 8, revitId: '123' };
  const records = [door, { ...door, id: 'local-b', levels: ['B'] }, { ...door, id: 'local-c', revitId: '1230' }];
  const index = new ComponentIndex(structuredClone(records));
  const find = (search: string, level = '', category = '') => [...index.query({ search, level, category }).indices];
  for (const query of ['123', '#123', ' Revit #123 ']) assert.deepEqual(find(query), [0, 1]);
  assert.deepEqual(find('#123', 'B', 'Doors'), [1]);
  assert.deepEqual(find('#123', '', 'Walls'), []);
  assert.deepEqual(find('LOCAL-A'), [0]);
  assert.deepEqual(find('leaf'), [0, 1, 2]);
});

test('a ZIP preview refreshes an active source search when engineering properties arrive', () => {
  const item = { name: 'Sample', family: 'Test', type: 'D', category: 'Doors', categoryCode: '', levels: ['A'], triangles: 0 };
  const records = [{ ...item, id: 'local-a' }, { ...item, id: 'local-b' }];
  const model: BimModel = {
    name: 'fixture', components: records.map(record => ({
      ...record, levelNames: record.levels, nodeIds: [], matrix: new Float64Array(), properties: {}, typeProperties: {},
      familyProperties: {}, propertyRefs: [record.id, null, null],
    })),
    nodes: {}, geometries: {}, materials: {}, textures: {}, levels: [], warnings: [],
    stats: { components: 2, triangles: 0, nodes: 0, geometries: 0 },
  };
  const index = new ComponentIndex(structuredClone(records));
  const query = { search: '#123', category: 'Doors', level: 'A' };
  assert.deepEqual([...index.query(query).indices], []);
  finishGeometryPreview(model, {
    dictionary: { names: [], groups: [], units: [], numbers: [], definitions: [], strings: ['uid', '123', 'doc', 'root'] },
    properties: { records: { 'local-b': { rows: new Int32Array(), source: new Int32Array([0, 1, 2, 3]) } } },
    quantities: [], warnings: [],
  }, new Map(records.map((record, i) => [record.id, i])), 0);
  index.setRevitIds(model.components.map(component => revitElementId(model, component)));
  assert.deepEqual([...index.query(query).indices], [1]);
  assert.throws(() => index.setRevitIds(['123']));
  assert.deepEqual([...index.query(query).indices], [1]);
  assert.deepEqual([...index.query({ ...query, search: 'local-a' }).indices], [0]);
});

test('compact instance IDs stay exact without decoding parameter rows', () => {
  const id = String(BigInt(Number.MAX_SAFE_INTEGER) + 2n);
  const model: Pick<BimModel, 'indexedProperties' | 'parameterDictionary'> = {
    indexedProperties: { records: { p: { rows: new Int32Array(), source: new Int32Array([0, 1, 2, 3]) } } },
    parameterDictionary: { names: [], groups: [], units: [], numbers: [], definitions: [], strings: ['uid', id, 'doc', 'root'] },
  };
  const component: Pick<BimComponent, 'properties' | 'propertyRefs'> = {
    propertyRefs: ['p', null, null],
    get properties(): BimComponent['properties'] { throw new Error('Unexpected property decoding'); },
  };
  const index = new ComponentIndex([{ id: 'synthetic-door', name: 'Leaf', family: 'D', type: 'D',
    category: 'Doors', categoryCode: '', levels: [], triangles: 0, revitId: revitElementId(model, component) }]);
  const find = (search: string) => [...index.query({ search, level: '', category: '' }).indices];
  assert.deepEqual(find('#' + id), [0]);
  assert.deepEqual(find(String(Number(id))), []);
  assert.deepEqual(find('synthetic-door'), [0]);
  assert.equal(revitElementId({ ...model, source: { format: 'IFC' } }, component), undefined);
  assert.equal(revitElementId({}, { properties: { '来源标识': { ElementId: '123' } } }), '123');
  assert.equal(revitElementId({}, { properties: { '来源标识': { ElementId: 'ABC' } } }), undefined);
  assert.equal(revitElementId({}, { properties: {} }), undefined);
});
