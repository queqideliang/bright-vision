import assert from 'node:assert/strict';
import test from 'node:test';
import { unzipSync } from 'fflate';
import { exportScv, scvBasename, type ScvData } from '../src/export/scv.ts';
import type { BimComponent, BimModel } from '../src/model.ts';

const identity = () => new Float64Array([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);
const timestamp = new Date('2026-11-13T00:00:00.000Z');
function model(): BimModel {
  const component: BimComponent = { id: 'link.a:墙/1', name: '测试墙', category: 'Walls', family: 'Basic Wall', type: '200 mm', matrix: identity(),
    nodeIds: ['node'], levelNames: ['1F'], properties: { Identity: { Mark: '实例 A', Empty: null }, 来源标识: {
      UniqueId: 'revit-guid', ElementId: '9223372036854775806', DocumentScope: 'source-doc', LinkInstanceScope: 'link-occurrence' } },
    typeProperties: { Dimensions: { Width: '200 mm', Mark: '类型 A' } }, familyProperties: { Family: { Code: 'W01' } } };
  component.matrix[12] = 1000;
  const nodeMatrix = identity(); nodeMatrix[14] = 2000;
  return { name: '厂房.zip', units: { length: 'mm' }, components: [component],
    geometries: { mesh: { id: 'mesh', positions: new Float32Array([0, 0, 0, 2000, 0, 0, 0, 3000, 0]), indices: new Uint32Array([0, 1, 2]) } },
    nodes: { node: { id: 'node', geometryId: 'mesh', materialId: 'red', matrix: nodeMatrix } },
    materials: { red: { id: 'red', raw: { color: '#ff0000' } } }, textures: {},
    levels: [{ name: '1F', elevation: 2000, componentIds: [component.id] }], warnings: [],
    stats: { components: 1, geometries: 1, nodes: 1, triangles: 1 }, source: { modelName: '厂房', revitVersion: '2026', viewName: '三维', viewUniqueId: 'view-guid' } };
}
function readGlb(bytes: Uint8Array): Record<string, any> {
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  assert.equal(view.getUint32(0, true), 0x46546c67);
  assert.equal(view.getUint32(4, true), 2);
  assert.equal(view.getUint32(8, true), bytes.byteLength);
  assert.equal(view.getUint32(16, true), 0x4e4f534a);
  return JSON.parse(new TextDecoder().decode(bytes.subarray(20, 20 + view.getUint32(12, true))));
}
function json<T>(bytes: Uint8Array): T { return JSON.parse(new TextDecoder().decode(bytes)); }

test('SCV ordinary ZIP binds source-axis GLB to schema 3 attributes and converts bounds to feet', async () => {
  const input = model();
  const result = await exportScv(input, { createdAt: timestamp });
  assert.equal(result.filename, '厂房.scv');
  assert.deepEqual([...result.bytes.subarray(0, 4)], [0x50, 0x4b, 3, 4]);
  const files = unzipSync(result.bytes);
  assert.deepEqual(Object.keys(files).sort(), ['厂房.glb', '厂房_data.json', '厂房_manifest.json'].sort());
  const data = json<ScvData>(files[result.files.dataName]);
  const glb = readGlb(files[result.files.glbName]);
  const element = data.elements[input.components[0].id];
  assert.equal(data.schemaVersion, 3);
  assert.equal(data.project.project, '厂房');
  assert.equal(element.uniqueId, 'revit-guid');
  assert.equal(element.bv_source.elementId, '9223372036854775806');
  assert.equal(data.elementsByFbxName[element.fbx_node_name], input.components[0].id);
  const parent = glb.nodes.find((node: any) => node.name === element.fbx_node_name);
  assert(parent && parent.children.length === 1);
  assert.equal(glb.nodes[parent.children[0]].matrix[12], 1);
  assert.equal(glb.nodes[parent.children[0]].matrix[14], 2);
  for (const [actual, expected] of element.bbox!.flat().map((value, index) => [value, [1, 0, 2, 3, 3, 2][index] / .3048]))
    assert(Math.abs(actual - expected) < 1e-5, `${actual} != ${expected}`);
  assert.equal(data.levels[0].elevationMeters, 2);
  assert.equal(element.parameters.HierarchyL1, '1F');
  assert.equal(element.parameters.HierarchyL2, 'Walls');
  assert.equal(element.parameters.Mark, '实例 A');
  assert(element.param_details.some(detail => detail.n === 'Mark' && detail.v === '类型 A' && detail.g === 'Type / Dimensions'));
  const manifest = json<Record<string, any>>(files[result.files.manifestName]);
  assert.equal(manifest.GlbFileName, result.files.glbName);
  assert.equal(manifest.JsonFileName, result.files.dataName);
  assert.equal(manifest.ElementsExportedToJson, 1);
  assert.match(manifest.ExporterVersion, /^BRIGHT VISION/);
  assert.equal(input.components[0].matrix[12], 1000);
  assert.equal(result.stats.triangles, 1);
});

test('SCV retains distinct scoped IDs, multiple mesh children and Unicode parameter mappings', async () => {
  const input = model(), a = input.components[0];
  a.id = 'a.b'; a.nodeIds.push('node');
  const b = { ...a, id: 'ab', nodeIds: ['node'], properties: { 参数: { 编号: '乙' } } };
  input.components.push(b);
  const result = await exportScv(input, { createdAt: timestamp, hierarchy: ['category'],
    parameterMappings: [{ source: '编号', target: 'HierarchyL2', scope: 'instance' }] });
  const files = unzipSync(result.bytes), data = json<ScvData>(files[result.files.dataName]);
  assert.notEqual(data.elements['a.b'].fbx_node_name, data.elements.ab.fbx_node_name);
  assert.equal(data.elements.ab.parameters.HierarchyL2, '乙');
  assert.equal(data.elements['a.b'].parameters.HierarchyL1, 'Walls');
  const glb = readGlb(files[result.files.glbName]);
  const parent = glb.nodes.find((node: any) => node.name === data.elements['a.b'].fbx_node_name);
  assert.equal(parent.children.length, 2);
  assert(parent.children.every((index: number) => data.elementsByFbxName[glb.nodes[index].name] === 'a.b'));
});

test('SCV reads indexed properties without losing groups, raw units or source identity', async () => {
  const input = model(), component = input.components[0];
  input.parameterDictionary = { names: ['长度', 'BuiltInLength'], groups: ['尺寸'], units: ['mm'],
    strings: ['1000 mm', 'uid-indexed', '100', 'doc-indexed', 'link-indexed'], numbers: [3.280839895013123], definitions: [[0, 1, 0, 0, 2, 0]] };
  input.indexedProperties = { records: { instance: { rows: new Int32Array([0, 1, 0, 0]), source: new Int32Array([1, 2, 3, 4]) } } };
  component.propertyRefs = ['instance', null, null]; component.properties = {}; component.typeProperties = {}; component.familyProperties = {};
  const result = await exportScv(input, { createdAt: timestamp });
  const data = json<ScvData>(unzipSync(result.bytes)[result.files.dataName]), element = data.elements[component.id];
  assert.equal(element.uniqueId, 'uid-indexed');
  assert.equal(element.parameters['长度'], '1000 mm');
  assert(element.param_details.some(detail => detail.n === '长度' && detail.g === '尺寸' && detail.v === '1000 mm'));
  assert(element.param_details.some(detail => detail.g === '数值原始值（Revit 内部单位）' && detail.v === '3.280839895013123'));
});

test('SCV can omit detailed properties while keeping category, identity and unit requirements', async () => {
  const input = model();
  const result = await exportScv(input, { createdAt: timestamp, includeProperties: false });
  const data = json<ScvData>(unzipSync(result.bytes)[result.files.dataName]), element = data.elements[input.components[0].id];
  assert.deepEqual(element.param_details, []);
  assert.equal(element.parameters.Category, 'Walls');
  assert.equal(element.uniqueId, 'revit-guid');
  input.units = { length: 'unknown' };
  await assert.rejects(exportScv(input), /unit|单位/iu);
});

test('SCV rejects insufficient output budgets and sanitizes archive basenames', async () => {
  await assert.rejects(exportScv(model(), { maxBytes: 128 }), /limit|预算|上限|超过|exceed/iu);
  await assert.rejects(exportScv(model(), { maxBytes: -1 }), /maxBytes/);
  assert.equal(scvBasename('../../CON.zip'), 'model_CON');
  assert.equal(scvBasename('..\\厂房?<>.zip'), '厂房___');
  assert.equal(scvBasename('...'), 'model');
  const result = await exportScv(model(), { basename: '../../测试?.scv', createdAt: timestamp });
  assert.equal(result.filename, '测试_.scv');
  assert(Object.keys(unzipSync(result.bytes)).every(name => !/[\\/]/u.test(name)));
});
