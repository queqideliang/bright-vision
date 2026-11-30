import assert from 'node:assert/strict';
import test from 'node:test';
import { Matrix4, Mesh, Vector3 } from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { strToU8, zipSync } from 'fflate';
import { exportGlb, exportGlbParts, glbComponentNodeName } from '../src/export/glb.ts';
import type { BimComponent, BimModel } from '../src/model.ts';
import { parseModelZip } from '../src/import/parse.ts';
import { BINARY_GEOMETRY_ENCODING, encodeBinaryGeometry } from '../src/import/binary-geometry.ts';

const identity = () => new Float64Array(new Matrix4().elements);
function component(id: string): BimComponent {
  return { id, name: `Wall ${id}`, category: 'Walls', family: 'Basic', type: '200mm', matrix: identity(), nodeIds: ['n'],
    properties: { Identity: { ElementId: '9223372036854775806', Count: 2, Visible: true, Missing: null } },
    typeProperties: { Type: { Width: 200 } }, familyProperties: {}, levelNames: ['1F'] };
}
function fixture(): BimModel {
  return { name: 'Model', units: { length: 'm' }, components: [component('a.b'), component('ab')],
    nodes: { n: { id: 'n', geometryId: 'g', materialId: 'red', matrix: identity() } },
    geometries: { g: { id: 'g', positions: new Float32Array([0, 0, 0, 2, 0, 0, 0, 3, 0]), indices: new Uint32Array([0, 1, 2]), uv: new Float32Array([0, 0, 1, 0, 0, 1]) } },
    materials: { red: { id: 'red', raw: { color: '#ff0000', opacity: 0.5 } } }, textures: {}, levels: [], warnings: [],
    stats: { components: 2, geometries: 1, triangles: 2, nodes: 1 } };
}
interface Document {
  asset: { version: string };
  nodes: { name: string; mesh?: number; matrix?: number[]; extras: Record<string, unknown> }[];
  meshes: { primitives: { indices: number; attributes: Record<string, number> }[] }[];
  materials: { pbrMetallicRoughness: { baseColorFactor: number[]; baseColorTexture?: { index: number } }; alphaMode: string }[];
  accessors: { bufferView: number; componentType: number; type: string; count: number; min?: number[]; max?: number[] }[];
  bufferViews: { byteOffset: number; byteLength: number }[];
  buffers: { byteLength: number }[];
  images?: { bufferView: number; mimeType: string }[];
}
/** Independently inspect GLB framing/accessors; rendering interoperability is checked below. */
function read(bytes: Uint8Array) {
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  assert.equal(view.getUint32(0, true), 0x46546c67); assert.equal(view.getUint32(4, true), 2); assert.equal(view.getUint32(8, true), bytes.length);
  const jsonLength = view.getUint32(12, true); assert.equal(jsonLength % 4, 0); assert.equal(view.getUint32(16, true), 0x4e4f534a);
  const json = JSON.parse(new TextDecoder().decode(bytes.subarray(20, 20 + jsonLength))) as Document;
  const binStart = 20 + jsonLength + 8;
  const binary = bytes.subarray(binStart);
  if (binary.length) { assert.equal(view.getUint32(binStart - 4, true), 0x004e4942); assert.equal(view.getUint32(binStart - 8, true), binary.length); }
  const accessor = (index: number) => {
    const a = json.accessors[index], b = json.bufferViews[a.bufferView];
    assert.equal(b.byteOffset % 4, 0); assert(b.byteOffset + b.byteLength <= binary.length);
    const d = new DataView(binary.buffer, binary.byteOffset + b.byteOffset, b.byteLength);
    return Array.from({ length: b.byteLength / 4 }, (_, i) => a.componentType === 5125 ? d.getUint32(i * 4, true) : d.getFloat32(i * 4, true));
  };
  return { json, binary, accessor };
}
function near(actual: number[], expected: number[], tolerance = 1e-5) {
  assert.equal(actual.length, expected.length);
  actual.forEach((n, i) => assert(Math.abs(n - expected[i]) <= tolerance, `${actual} != ${expected}`));
}

test('GLTFLoader preserves shared meshes, component*node transforms, reflection, metre units and default Y up', async () => {
  const model = fixture(); model.units = { length: 'mm' };
  model.components[0].matrix = new Float64Array(new Matrix4().makeTranslation(1000, 2000, 3000).elements);
  model.components[1].matrix = new Float64Array(new Matrix4().makeTranslation(5000, 6000, 7000).multiply(new Matrix4().makeScale(-1, 2, 1)).elements);
  model.nodes.n.matrix = new Float64Array(new Matrix4().makeTranslation(100, 200, 300).elements);
  const sourcePositions = model.geometries.g.positions.slice();
  const output = exportGlb(model), out = read(output.bytes);
  assert.equal(out.json.meshes.length, 1); assert.equal(output.stats.instances, 2); assert.equal(output.stats.triangles, 2);
  const loaded = await new GLTFLoader().parseAsync(output.bytes.slice().buffer, ''); loaded.scene.updateMatrixWorld(true);
  const loadedMeshes: Mesh[] = []; loaded.scene.traverse(o => { if (o instanceof Mesh) loadedMeshes.push(o); });
  assert.equal(loadedMeshes.length, 2); assert.equal(loadedMeshes[0].geometry, loadedMeshes[1].geometry);
  assert(loadedMeshes[1].matrixWorld.determinant() < 0);
  for (let i = 0; i < model.components.length; i++) {
    const c = model.components[i]; const parent = loaded.scene.getObjectByName(output.componentNodeNames[c.id]); assert(parent);
    assert.equal(parent.userData.componentId, c.id);
    const mesh = loadedMeshes.find(m => m.userData.componentId === c.id)!;
    const transform = new Matrix4().fromArray(c.matrix).multiply(new Matrix4().fromArray(model.nodes.n.matrix));
    for (let vertex = 0; vertex < 3; vertex++) {
      const expected = new Vector3().fromArray(sourcePositions, vertex * 3).applyMatrix4(transform).multiplyScalar(0.001);
      const actual = new Vector3().fromBufferAttribute(mesh.geometry.getAttribute('position'), vertex).applyMatrix4(mesh.matrixWorld);
      near(actual.toArray(), [expected.x, expected.z, -expected.y]);
    }
    assert.deepEqual(parent.userData.properties, c.properties); assert.deepEqual(parent.userData.typeProperties, c.typeProperties);
  }
  near(output.componentBoundsMeters['a.b'].min, [1.1, 2.2, 3.3]); near(output.componentBoundsMeters['a.b'].max, [1.102, 2.203, 3.3]);
  assert.deepEqual(model.geometries.g.positions, sourcePositions, 'export does not modify the source mesh');
  assert(out.json.materials.every(m => m.alphaMode === 'BLEND'));
  assert.notEqual(output.componentNodeNames['a.b'], output.componentNodeNames.ab);
});

test('sheared reflections bake positions, inverse-transpose normals and winding, then load correctly', async () => {
  const model = fixture(); model.components = [model.components[0]]; const matrix = new Matrix4().makeScale(-2, 3, 1); matrix.elements[4] = 1; matrix.elements[12] = 8;
  model.components[0].matrix = new Float64Array(matrix.elements);
  const output = exportGlb(model, { coordinateSystem: 'source' }), out = read(output.bytes);
  const primitive = out.json.meshes[0].primitives[0]; assert.deepEqual(out.accessor(primitive.indices), [0, 2, 1]);
  assert(output.warnings.some(v => v.includes('剪切')));
  const loaded = await new GLTFLoader().parseAsync(output.bytes.slice().buffer, ''); loaded.scene.updateMatrixWorld(true);
  let mesh: Mesh | undefined; loaded.scene.traverse(o => { if (o instanceof Mesh) mesh = o; }); assert(mesh);
  for (let i = 0; i < 3; i++) near(new Vector3().fromBufferAttribute(mesh.geometry.getAttribute('position'), i).applyMatrix4(mesh.matrixWorld).toArray(), new Vector3().fromArray(model.geometries.g.positions, i * 3).applyMatrix4(matrix).toArray());
  near(out.accessor(primitive.attributes.NORMAL), [0, 0, 1, 0, 0, 1, 0, 0, 1]);
});

test('embedded PNG bytes and transformed UVs match the existing viewer texture convention', () => {
  const model = fixture();
  const png = new Uint8Array(Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a8XcAAAAASUVORK5CYII=', 'base64'));
  model.textures['texture/check.png'] = { bytes: png, mimeType: 'image/png' };
  Object.assign(model.materials.red.raw, { map: 'C:\\export\\check.png', mapScaleX: 2, mapScaleY: 3, mapOffsetX: 0.2, mapOffsetY: 0.1, mapWAngle: Math.PI / 2 });
  const output = exportGlb(model), out = read(output.bytes); assert.equal(output.stats.textures, 1);
  assert.equal(out.json.images?.[0].mimeType, 'image/png'); const image = out.json.bufferViews[out.json.images![0].bufferView];
  assert.deepEqual(out.binary.subarray(image.byteOffset, image.byteOffset + image.byteLength), png);
  const primitive = out.json.meshes[0].primitives[0]; near(out.accessor(primitive.attributes.TEXCOORD_0), [0.2, 0.9, 0.2, 3.9, 2.2, 0.9]);
  assert.equal(out.json.materials[0].pbrMetallicRoughness.baseColorTexture?.index, 0);
  near(out.json.materials[0].pbrMetallicRoughness.baseColorFactor, [1, 0, 0, 0.5]);
});

test('legacy JSON and binary geometry + indexed parameter imports produce the same geometry and property extras', async () => {
  const shared: Record<string, unknown> = {
    'components/components00001.json': [{ Id: 'wall', name: 'Wall', Nodes: ['n'], Property: 'p' }],
    'nodes/n00001.json': { n: { geometry: 'g', material: 'm' } }, 'materials/m00001.json': { m: { color: '#ff0000' } },
  };
  const row = { id: 'g', positions: new Float64Array([0, 0, 0, 2, 0, 0, 0, 3, 0]), indices: new Uint32Array([0, 1, 2]), normals: new Float64Array(), uv: new Float64Array() };
  const table = (values: unknown[]) => Object.fromEntries(values.map((value, i) => [String(i), value]));
  const legacy = { ...shared, 'manifest.json': { lengthUnit: 'm' }, 'geometries/g00001.json': { g: { type: 'MESH', positions: [...row.positions], indices: [...row.indices] } }, 'properties/p00001.json': { p: { 参数: { Code: 'W01' }, '数值原始值（Revit 内部单位）': {} } } };
  const indexed = { ...shared, 'manifest.json': { lengthUnit: 'm', geometryEncoding: BINARY_GEOMETRY_ENCODING, parameterEncoding: 'bv-parameters-v1' },
    'geometries/g00001.bin': encodeBinaryGeometry([row]), 'parameterDictionary/names00001.json': table(['Code']), 'parameterDictionary/groups00001.json': table(['PG_IDENTITY_DATA']),
    'parameterDictionary/units00001.json': table(['']), 'parameterDictionary/strings00001.json': table(['W01', '-1']), 'parameterDictionary/numbers00001.json': {},
    'parameterDictionary/definitions00001.json': table([[0, 0, 0, 0, 3, 1]]), 'properties/p00001.json': { p: { rows: [0, 1, 0, -1] } } };
  const archive = (data: Record<string, unknown>) => zipSync(Object.fromEntries(Object.entries(data).map(([key, value]) => [key, value instanceof Uint8Array ? value : strToU8(JSON.stringify(value))])));
  const a = await parseModelZip(archive(legacy), 'Model.zip');
  const b = await parseModelZip(archive(indexed), 'Model.zip', undefined, undefined, undefined, { propertyMode: 'indexed' });
  assert(b.indexedProperties); const ao = read(exportGlb(a).bytes), bo = read(exportGlb(b).bytes);
  assert.deepEqual(bo.json.nodes[0].extras.properties, ao.json.nodes[0].extras.properties);
  assert.deepEqual(bo.accessor(bo.json.meshes[0].primitives[0].attributes.POSITION), ao.accessor(ao.json.meshes[0].primitives[0].attributes.POSITION));
});

test('size boundaries are exact, segmented output matches flat output, and invalid inputs fail explicitly', () => {
  const model = fixture(), flat = exportGlb(model), parts = exportGlbParts(model);
  assert.deepEqual(new Uint8Array(Buffer.concat(parts.parts)), flat.bytes); assert.equal(parts.byteLength, flat.bytes.length);
  assert.equal(exportGlbParts(model, { maxBytes: flat.bytes.length }).byteLength, flat.bytes.length);
  assert.throws(() => exportGlbParts(model, { maxBytes: flat.bytes.length - 1 }), /maxBytes/u);
  assert.throws(() => exportGlbParts(model, { maxBytes: 40 }), /maxBytes/u);
  assert.throws(() => exportGlbParts(model, { maxBytes: 0x100000000 }), /maxBytes/u);
  model.units = { length: 'unknown' }; assert.throws(() => exportGlb(model), /单位/u); model.units = { length: 'm' };
  model.geometries.g.indices[2] = 99; assert.throws(() => exportGlb(model), /invalid position or index/u);
  model.geometries.g.indices[2] = 2; model.components[0].matrix[0] = 0; assert.throws(() => exportGlb(model), /singular/u);
});

test('stable names survive loader sanitization, are collision-free and properties can be excluded', () => {
  const ids = ['a.b', 'ab', '__proto__', 'a/b', 'a:b', 'a b', '汉字', '\uD800', '\uFFFD', ''];
  const names = ids.map(glbComponentNodeName); assert.equal(new Set(names).size, ids.length); assert(names.every(name => /^[A-Za-z0-9_]+$/u.test(name)));
  const model = fixture(); model.components = ids.filter(Boolean).map(component);
  const output = exportGlb(model, { includeProperties: false });
  assert.equal(Object.keys(output.componentNodeNames).length, ids.length - 1);
  for (const node of read(output.bytes).json.nodes) assert(!Object.hasOwn(node.extras ?? {}, 'properties'));
  model.components.push(component('')); assert.throws(() => exportGlb(model), /ID must not be empty/u);
});

test('new Float32 loss above one millimetre is measured and reported for baked world positions', () => {
  const model = fixture(); model.components = [model.components[0]];
  model.components[0].matrix[4] = 0.2; model.components[0].matrix[12] = 1e8 + 0.125;
  const out = exportGlb(model, { coordinateSystem: 'source' });
  assert(out.warnings.some(v => v.includes('Float32') && v.includes('超过 1 mm')));
  assert.equal(out.componentBoundsMeters['a.b'].min[0], 1e8 + 0.125, 'source bounds retain double precision');
});

test('missing or unsupported textures are reported, and empty models remain valid GLBs', async () => {
  const model = fixture(); model.materials.red.raw.map = 'missing.png';
  assert(exportGlb(model).warnings.some(v => v.includes('missing.png')));
  model.textures['missing.png'] = { bytes: new Uint8Array([1, 2, 3]), mimeType: 'image/png' };
  assert(exportGlb(model).warnings.some(v => v.includes('PNG/JPEG')));
  model.components = []; const out = exportGlb(model); assert.equal(out.stats.components, 0);
  const loaded = await new GLTFLoader().parseAsync(out.bytes.slice().buffer, ''); assert.equal(loaded.scene.children.length, 0);
});
