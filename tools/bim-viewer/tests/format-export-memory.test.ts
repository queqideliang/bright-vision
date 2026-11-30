import assert from 'node:assert/strict';
import test from 'node:test';
import { Matrix4 } from 'three';
import type { BimComponent, BimModel, PropertyGroups } from '../src/model.ts';
import { estimateFormatExportMemory, assertConversionMemory } from '../src/export/memory.ts';
import { bindIndexedProperties, indexedPropertyStats } from '../src/property-store.ts';

const limit = 512 * 1024 ** 2;
const identity = () => new Float64Array(new Matrix4().elements);
function component(id: string): BimComponent {
  return { id, name: id, family: 'Family', type: 'Type', category: 'Walls', matrix: identity(), nodeIds: ['n'],
    properties: {}, typeProperties: {}, familyProperties: {}, levelNames: [] };
}
function fixture(count = 1): BimModel {
  return { name: 'Memory fixture', units: { length: 'm' }, components: Array.from({ length: count }, (_, i) => component(`c${i}`)),
    geometries: { g: { id: 'g', positions: new Float32Array([0, 0, 0, 1, 0, 0, 0, 1, 0]), indices: new Uint32Array([0, 1, 2]) } },
    nodes: { n: { id: 'n', geometryId: 'g', materialId: 'm', matrix: identity() } }, materials: {}, textures: {}, levels: [], warnings: [],
    stats: { components: count, nodes: 1, geometries: 1, triangles: count } };
}
function indexedFixture(count: number): BimModel {
  const model = fixture(count);
  model.parameterDictionary = { names: ['Length'], groups: ['Dimensions'], units: ['m'], strings: ['1 m', 'doc', 'id', 'unique', 'link'],
    numbers: [1], definitions: [[0, 0, 0, 0, 1, 0]] };
  model.indexedProperties = { records: { shared: { rows: new Int32Array([0, 1, 0, 0]), source: new Int32Array([3, 2, 1, 4]) } } };
  for (const item of model.components) item.propertyRefs = ['shared', 'shared', 'shared'];
  return bindIndexedProperties(model);
}

test('clone estimate counts each complete backing buffer once, including shared subarrays', () => {
  const model = fixture(), buffer = new ArrayBuffer(4096);
  model.geometries.g.positions = new Float32Array(buffer, 0, 9);
  model.geometries.g.indices = new Uint32Array(buffer, 64, 3);
  model.textures.a = { bytes: new Uint8Array(buffer, 128, 10), mimeType: 'image/png' };
  model.textures.b = { bytes: new Uint8Array(buffer, 256, 10), mimeType: 'image/png' };
  const estimate = estimateFormatExportMemory(model, 'glb', limit);
  assert.equal(estimate.clonedBufferBytes, 4096 + model.components[0].matrix.byteLength + model.nodes.n.matrix.byteLength);
  assert.equal(estimate.additionalMemoryBytes, estimate.clonedModelBytes + estimate.workingMemoryBytes);
});

test('indexed parameter estimates never invoke getters or populate the decode cache', () => {
  const model = indexedFixture(10), before = indexedPropertyStats(model);
  for (const item of model.components) for (const field of ['properties', 'typeProperties', 'familyProperties'])
    Object.defineProperty(item, field, { enumerable: true, configurable: true, get() { throw new Error('Getter must not be invoked'); } });
  assert(estimateFormatExportMemory(model, 'glb', limit).expandedPropertyBytes > 0);
  assert(estimateFormatExportMemory(model, 'scv', limit).expandedPropertyBytes > 0);
  assert.deepEqual(indexedPropertyStats(model), before);
});

test('shared indexed records expand per component and per property scope in both output formats', () => {
  for (const format of ['glb', 'scv'] as const) {
    const single = estimateFormatExportMemory(indexedFixture(1), format, limit);
    const many = estimateFormatExportMemory(indexedFixture(20), format, limit);
    assert.equal(many.expandedPropertyBytes, single.expandedPropertyBytes * 20);
    assert(many.workingMemoryBytes > single.workingMemoryBytes);
    assert.equal(many.clonedBufferBytes - single.clonedBufferBytes, 19 * 128);
  }
});

test('shared eager property objects are cloned once but counted for every serialized occurrence', () => {
  const one = fixture(), many = fixture(12);
  const shared: PropertyGroups = { Identity: { text: '"\n'.repeat(500), number: 42 } };
  one.components[0].properties = shared;
  for (const item of many.components) item.properties = shared;
  const first = estimateFormatExportMemory(one, 'glb', limit), repeated = estimateFormatExportMemory(many, 'glb', limit);
  assert.equal(repeated.expandedPropertyBytes, first.expandedPropertyBytes * 12);
  assert(repeated.clonedModelBytes - first.clonedModelBytes < shared.Identity.text!.toString().length * 12 * 2);
});

test('output limits do not hide clone cost or unbounded expanded JSON temporaries', () => {
  const model = indexedFixture(30);
  (model.parameterDictionary!.strings as string[])[0] = '\u0001'.repeat(10_000);
  const estimate = estimateFormatExportMemory(model, 'scv', 1024);
  assert(estimate.clonedModelBytes > 20_000);
  assert(estimate.workingMemoryBytes > 1_000_000);
  assert(estimate.expandedPropertyBytes > 5_000_000);
});

test('SCV includes additional property maps, contiguous output and ZIP working buffers', () => {
  const model = indexedFixture(20);
  const glb = estimateFormatExportMemory(model, 'glb', limit), scv = estimateFormatExportMemory(model, 'scv', limit);
  assert.equal(scv.clonedModelBytes, glb.clonedModelBytes);
  assert(scv.workingMemoryBytes > glb.workingMemoryBytes);
});

test('ordinary geometry instances share output arrays while distinct shear transforms need copies', () => {
  const model = fixture(2);
  model.geometries.g.positions = new Float32Array(300_000);
  model.geometries.g.indices = new Uint32Array(300_000);
  const shared = estimateFormatExportMemory(model, 'glb', limit);
  model.components[1].matrix[4] = .25;
  const baked = estimateFormatExportMemory(model, 'glb', limit);
  assert(baked.workingMemoryBytes - shared.workingMemoryBytes > 3_000_000);
});

test('conversion guard enforces retained model plus conversion at the exact budget boundary', () => {
  const estimate = estimateFormatExportMemory(fixture(), 'glb', limit);
  assert.doesNotThrow(() => assertConversionMemory(estimate, estimate.additionalMemoryBytes));
  assert.throws(() => assertConversionMemory(estimate, estimate.additionalMemoryBytes - 1), { name: 'ResourceCapacityError' });
  assert.throws(() => assertConversionMemory(estimate, estimate.workingMemoryBytes), { name: 'ResourceCapacityError' });
  for (const invalid of [-1, NaN, Infinity, 1.5, Number.MAX_SAFE_INTEGER + 1]) {
    assert.throws(() => estimateFormatExportMemory(fixture(), 'glb', invalid));
    assert.throws(() => assertConversionMemory(estimate, invalid));
  }
});

test('unresolvable indexed references and unexpected accessors fail without evaluating code', () => {
  const model = indexedFixture(1); model.components[0].propertyRefs![0] = 'missing';
  assert.throws(() => estimateFormatExportMemory(model, 'glb', limit), /reference/u);
  const eager = fixture();
  Object.defineProperty(eager.components[0].properties, 'unsafe', { enumerable: true, get() { throw new Error('Executed getter'); } });
  assert.throws(() => estimateFormatExportMemory(eager, 'glb', limit), /accessor-backed/u);
});
