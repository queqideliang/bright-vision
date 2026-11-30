import assert from 'node:assert/strict';
import test from 'node:test';
import { exportVim, exportVimParts } from '../src/export-vim.ts';
import { flattenVim } from '../src/vim-buffers.ts';
import type { BimComponent, BimModel } from '../src/model.ts';
import type { QuantitySnapshot } from '../src/quantities.ts';

const identity = () => new Float64Array([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);
const options = { createdAt: new Date('2026-10-31T00:00:00Z'), modelId: '11111111-1111-4111-8111-111111111111', revisionId: '22222222-2222-4222-8222-222222222222' };

test('segmented output is byte-identical to the compatible flat API and accepts an increased limit', () => {
  const input = model();
  const output = exportVimParts(input, { ...options, maxBytes: 4 * 1024 ** 3 });
  assert.deepEqual(flattenVim(output), exportVim(input, options).bytes);
  assert.equal(input.geometries.mesh.positions[3], 2);
});

function snapshot(): QuantitySnapshot {
  return { schemaVersion: 1, source: 'revit-parameters', sourceElement: { uniqueId: 'native-id', elementId: '9223372036854775806', documentScope: 'doc-1', linkInstanceScope: 'root' }, metrics: {
    length: { status: 'available', value: 3.048, unit: 'm', parameter: 'CURVE_ELEM_LENGTH' },
    area: { status: 'missing', value: null, unit: 'm2', parameter: 'HOST_AREA_COMPUTED' },
    volume: { status: 'available', value: 0, unit: 'm3', parameter: 'HOST_VOLUME_COMPUTED' },
  } };
}

function component(id = 'scene-a'): BimComponent {
  return { id, name: '测试墙 | A\\B', category: '墙', categoryCode: 'OST_Walls', family: '基本墙', type: '200 mm',
    matrix: identity(), nodeIds: ['node'], properties: { 参数: { 编号: '测试 | A\\B', 空值: null, 整数: 12 } },
    typeProperties: { 类型: { 宽度: '200 mm' } }, familyProperties: { 族: { 名称: '基本墙' } }, levelNames: ['1F'], quantitySnapshot: snapshot() };
}

function model(): BimModel {
  return { name: '工程.zip', units: { length: 'm' }, components: [component()],
    geometries: { mesh: { id: 'mesh', positions: new Float32Array([0, 0, 0, 2, 0, 0, 0, 3, 0]), indices: new Uint32Array([0, 1, 2]), normals: new Float32Array([0, 0, 1, 0, 0, 1, 0, 0, 1]), uv: new Float32Array([0, 0, 1, 0, 0, 1]) } },
    nodes: { node: { id: 'node', geometryId: 'mesh', materialId: 'red', matrix: identity() } },
    materials: { red: { id: 'red', raw: { color: '#ff0000', opacity: 0.75 } } }, textures: {},
    levels: [{ name: '1F', elevation: 1.2, componentIds: ['scene-a'] }], warnings: [], stats: { components: 1, nodes: 1, geometries: 1, triangles: 1 },
    source: { schema: 'Bright.Vision.Model/1', sourceDocument: '工程.rvt', documentScope: 'doc-1', scope: 'visible-selected-3d-view', viewName: '出口三维', viewUniqueId: 'view-1' },
  };
}

/** Independent, deliberately small reader. All offsets/column lengths are validated. */
function archive(bytes: Uint8Array): Map<string, Uint8Array> {
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  assert.equal(view.getBigUint64(0, true), 0xbfa5n);
  const start = Number(view.getBigUint64(8, true)); const end = Number(view.getBigUint64(16, true)); const count = Number(view.getBigUint64(24, true));
  assert.equal(start % 64, 0); assert(end <= bytes.length); assert(count >= 1); assert(start >= 32 + count * 16);
  const buffers: Uint8Array[] = []; let last = start;
  for (let i = 0; i < count; i++) {
    const from = Number(view.getBigUint64(32 + i * 16, true)); const to = Number(view.getBigUint64(40 + i * 16, true));
    assert.equal(from % 64, 0); assert(from >= last && to >= from && to <= end); last = to;
    buffers.push(bytes.slice(from, to));
  }
  const names = new TextDecoder().decode(buffers[0]).split('\0');
  if (names.at(-1) === '') names.pop();
  assert.equal(names.length, count - 1); assert.equal(new Set(names).size, names.length);
  return new Map(names.map((name, i) => [name, buffers[i + 1]!]));
}

function numbers(bytes: Uint8Array, kind: 'i32' | 'f32' | 'f64' = 'i32'): number[] {
  const width = kind === 'f64' ? 8 : 4; assert.equal(bytes.length % width, 0);
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength); const result: number[] = [];
  for (let i = 0; i < bytes.length; i += width) result.push(kind === 'f64' ? view.getFloat64(i, true) : kind === 'f32' ? view.getFloat32(i, true) : view.getInt32(i, true));
  return result;
}

function read(bytes: Uint8Array) {
  const top = archive(bytes); const strings = new TextDecoder().decode(top.get('strings')).split('\0'); strings.pop();
  const tables = new Map([...archive(top.get('entities')!)].map(([name, value]) => [name, archive(value)]));
  const text = (table: string, column: string) => numbers(tables.get(table)!.get(`string:${column}`)!).map(index => strings[index]);
  const ints = (table: string, column: string) => numbers(tables.get(table)!.get(column)!);
  const parameter = (element: number, group: string, name: string) => {
    const names = text('Vim.ParameterDescriptor', 'Name'); const groups = text('Vim.ParameterDescriptor', 'Group');
    const elements = ints('Vim.Parameter', 'index:Vim.Element:Element'); const descriptors = ints('Vim.Parameter', 'index:Vim.ParameterDescriptor:ParameterDescriptor');
    const values = text('Vim.Parameter', 'Value');
    const i = elements.findIndex((e, index) => e === element && names[descriptors[index]!] === name && groups[descriptors[index]!] === group);
    return i < 0 ? undefined : values[i];
  };
  return { top, strings, tables, text, ints, parameter, geometry: archive(top.get('geometry')!), assets: archive(top.get('assets')!) };
}

test('VIM has valid aligned BFAST hierarchy, typed entity references, Unicode strings and exact int64 source IDs', () => {
  const result = exportVim(model(), options); const out = read(result.bytes);
  assert.deepEqual(result.stats, { elements: 1, instances: 1, meshes: 1, triangles: 1 });
  assert.match(new TextDecoder().decode(out.top.get('header')), /vim=1\.0\.0\nschema=5\.7\.0/u);
  assert.equal(out.text('Vim.Element', 'Name')[0], '测试墙 | A\\B');
  const id = out.tables.get('Vim.Element')!.get('long:Id')!;
  assert.equal(new DataView(id.buffer, id.byteOffset, id.byteLength).getBigInt64(0, true), 9223372036854775806n);
  for (const [name, columns] of out.tables) {
    let rows: number | undefined;
    for (const [column, values] of columns) {
      const width = /^(long|double):/u.test(column) ? 8 : column.startsWith('byte:') ? 1 : 4;
      assert.equal(values.length % width, 0, `${name}.${column}`);
      rows ??= values.length / width; assert.equal(values.length / width, rows, `${name} row count`);
      if (column.startsWith('index:')) {
        const target = out.tables.get(column.split(':')[1]!);
        const targetColumn = target?.entries().next().value as [string, Uint8Array] | undefined;
        const targetRows = targetColumn ? targetColumn[1].length / (/^(long|double):/u.test(targetColumn[0]) ? 8 : targetColumn[0].startsWith('byte:') ? 1 : 4) : 0;
        assert(numbers(values).every(value => value === -1 || value >= 0 && value < targetRows), column);
      }
    }
  }
  assert.equal(out.parameter(0, 'Instance / 参数', '编号'), '测试 \\| A\\\\B');
  assert.equal(out.parameter(0, 'BRIGHT VISION', 'BV.ExportScope'), 'visible-selected-3d-view');
  // Flex 1.4.2.3 dereferences a display-unit record even for plain text values.
  assert(out.ints('Vim.ParameterDescriptor', 'index:Vim.DisplayUnit:DisplayUnit').every(index => index >= 0));
  assert.equal(out.text('Vim.DisplayUnit', 'Spec')[0], '');
  assert.equal(out.text('Vim.DisplayUnit', 'Type')[0], '');
  assert.equal(out.text('Vim.DisplayUnit', 'Label')[0], '');
  assert.deepEqual([...out.geometry.get('meta')!], [0x63, 0xd0, 109, 0, 2, 0, 1, 0]);
});

test('source records coalesce without duplicating quantities while linked placements remain separate', () => {
  const input = model(); const duplicate = component('scene-b'); const linked = component('scene-c');
  linked.quantitySnapshot!.sourceElement.linkInstanceScope = 'link-instance-1';
  input.components.push(duplicate, linked);
  const result = exportVim(input, options); const out = read(result.bytes);
  assert.equal(result.stats.elements, 2); assert.equal(result.stats.instances, 3); assert.equal(result.stats.meshes, 1);
  assert.deepEqual(out.ints('Vim.Node', 'index:Vim.Element:Element'), [0, 0, 1]);
  assert.deepEqual(numbers(out.geometry.get('g3d:instance:element:0:int32:1')!), [0, 0, 1]);
  assert.equal(out.parameter(0, 'BV Raw quantities', 'length'), '3.048|3.048 m');
  assert.equal(out.parameter(0, 'BV Raw quantities', 'area.status'), 'missing');
  assert.equal(out.parameter(0, 'BV Raw quantities', 'area'), undefined);
  assert.equal(out.parameter(0, 'BV Raw quantities', 'volume'), '0|0 m3');
  const mapping = JSON.parse(new TextDecoder().decode(out.assets.get('bright-vision/mapping.json')));
  assert.deepEqual(mapping.elements[0].componentIds, ['scene-a', 'scene-b']);
  assert.equal(mapping.elements[1].source.linkInstanceScope, 'link-instance-1');
});

test('conflicting source quantities stay invalid and cannot silently become a plausible sum', () => {
  const input = model(); const duplicate = component('conflict'); duplicate.quantitySnapshot!.metrics.length.value = 99; input.components.push(duplicate);
  const out = read(exportVim(input, options).bytes);
  assert.equal(out.parameter(0, 'BV Raw quantities', 'length.status'), 'invalid');
  assert.equal(out.parameter(0, 'BV Raw quantities', 'length'), undefined);
  assert.equal(out.parameter(0, 'BV Raw quantities', 'volume.status'), 'available');
});

test('nested rotation, translation and mirror preserve world points and triangle orientation', () => {
  const input = model();
  input.components[0]!.matrix = new Float64Array([0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 10, 20, 30, 1]);
  input.nodes.node!.matrix = new Float64Array([-2, 0, 0, 0, 0, 3, 0, 0, 0, 0, 1, 0, 4, 5, 6, 1]);
  const out = read(exportVim(input, options).bytes);
  const p = numbers(out.geometry.get('g3d:vertex:position:0:float32:3')!, 'f32');
  const m = numbers(out.geometry.get('g3d:instance:transform:0:float32:16')!, 'f32');
  assert.deepEqual(numbers(out.geometry.get('g3d:corner:index:0:int32:1')!), [0, 2, 1]);
  for (let i = 0; i < p.length; i += 3) {
    const x = p[i]!; const y = p[i + 1]!; const z = p[i + 2]!;
    const actual = [x * m[0]! + y * m[4]! + z * m[8]! + m[12]!, x * m[1]! + y * m[5]! + z * m[9]! + m[13]!, x * m[2]! + y * m[6]! + z * m[10]! + m[14]!];
    const original = input.geometries.mesh!.positions;
    assert.deepEqual(actual, [5 - 3 * original[i + 1]!, 24 - 2 * original[i]!, 36 + original[i + 2]!]);
  }
  const determinant = m[0]! * (m[5]! * m[10]! - m[6]! * m[9]!) - m[4]! * (m[1]! * m[10]! - m[2]! * m[9]!) + m[8]! * (m[1]! * m[6]! - m[2]! * m[5]!);
  assert(determinant > 0);
});

test('millimetres normalize geometry, transform translations and level elevations to metres without scaling SI quantities twice', () => {
  const input = model(); input.units = { length: 'mm' }; input.geometries.mesh!.positions[3] = 2000;
  input.components[0]!.matrix[12] = 3000; input.nodes.node!.matrix[13] = 4000; input.levels[0]!.elevation = 1200;
  const out = read(exportVim(input, options).bytes);
  assert.equal(numbers(out.geometry.get('g3d:vertex:position:0:float32:3')!, 'f32')[3], 2);
  assert.deepEqual(numbers(out.geometry.get('g3d:instance:transform:0:float32:16')!, 'f32').slice(12, 15), [3, 4, 0]);
  assert.equal(numbers(out.tables.get('Vim.Level')!.get('double:Elevation')!, 'f64')[0], 1.2);
  assert.equal(out.parameter(0, 'BV Raw quantities', 'length'), '3.048|3.048 m');
});

test('manifest, supplemental metadata and safe texture bytes survive with explicit conversion limits', () => {
  const input = model(); input.metadata = { 'metadata/systems.json': { systems: [{ name: '供水' }] }, 'metadata/drawings.json': { files: ['drawings/1.dwg'] } };
  input.textures['tile.png'] = { bytes: new Uint8Array([137, 80, 78, 71]), mimeType: 'image/png' };
  input.textures['../bad.png'] = { bytes: new Uint8Array([1]), mimeType: 'image/png' };
  input.materials.red!.raw.map = 'tile.png'; input.materials.red!.raw.color = [255, 0, 0];
  const result = exportVim(input, options); const out = read(result.bytes);
  assert.deepEqual([...out.assets.get('texture/tile.png')!], [137, 80, 78, 71]);
  assert(!out.assets.has('texture/../bad.png'));
  const data = JSON.parse(new TextDecoder().decode(out.assets.get('bright-vision/source.json')));
  assert.deepEqual(data.source, input.source); assert.deepEqual(data.metadata, input.metadata); assert.deepEqual(data.warnings, result.warnings);
  assert(result.warnings.some(w => w.includes('DWG'))); assert(result.warnings.some(w => w.includes('Texture')));
  assert.deepEqual(numbers(out.geometry.get('g3d:material:color:0:float32:4')!, 'f32'), [1, 0, 0, 0.75]);
});

test('unknown units, broken references, duplicate identities, invalid geometry and bounded-output failures reject without changing input', () => {
  const initial = model(); const before = JSON.stringify(initial); exportVim(initial, options); assert.equal(JSON.stringify(initial), before);
  const unknown = model(); unknown.units = { length: 'unknown' }; assert.throws(() => exportVim(unknown), /unit/u);
  const broken = model(); broken.components[0]!.nodeIds.push('absent'); assert.throws(() => exportVim(broken), /Missing scene node/u);
  const duplicate = model(); duplicate.components.push(component()); assert.throws(() => exportVim(duplicate), /Duplicate/u);
  const invalid = model(); invalid.geometries.mesh!.indices[2] = 999; assert.throws(() => exportVim(invalid), /vertex range/u);
  const singular = model(); singular.nodes.node!.matrix[0] = 0; assert.throws(() => exportVim(singular), /singular/u);
  const nul = model(); nul.components[0]!.name = 'bad\0name'; assert.throws(() => exportVim(nul), /NUL/u);
  assert.throws(() => exportVim(model(), { ...options, maxBytes: 1024 }), /size limit/u);
  assert.throws(() => exportVim(model(), { ...options, modelId: 'not-a-guid' }), /GUID/u);
  assert.deepEqual(exportVim(initial, options).bytes, exportVim(initial, options).bytes);
});
