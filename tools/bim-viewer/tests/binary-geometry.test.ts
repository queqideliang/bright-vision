import assert from 'node:assert/strict';
import test from 'node:test';
import { zipSync, strToU8 } from 'fflate';
import { encodeBinaryGeometry, decodeBinaryGeometry, BINARY_GEOMETRY_ENCODING, type BinaryGeometry } from '../src/import/binary-geometry.ts';
import { MODEL_LIMITS, parseModelZip } from '../src/import/parse.ts';
import { ImportMemoryBudget } from '../src/import/capacity.ts';

const row = (): BinaryGeometry => ({ id: '几何-1', positions: new Float64Array([-0, 0, 0, 1.123456789012345, 0, 0, 0, 1, 0]),
  indices: new Uint32Array([0, 1, 2]), normals: new Float64Array(), uv: new Float64Array([0, 0, 1, 0, 0, 1]) });
function files(data: Uint8Array = encodeBinaryGeometry([row()])): Record<string, unknown> {
  return {
    'manifest.json': { lengthUnit: 'm', geometryEncoding: BINARY_GEOMETRY_ENCODING },
    'components/components00001.json': [{ Id: 'wall', name: '墙', Nodes: ['n', 'n2'], Property: 'p' }],
    'nodes/n00001.json': { n: { geometry: row().id, material: 'm' }, n2: { geometry: row().id, material: 'm' } },
    'materials/m00001.json': { m: { color: '#b5c4d5' } },
    'properties/p00001.json': { p: { 标识: { ElementId: '42', UniqueId: 'same-source', 名称: '墙' } } },
    'geometries/g00001.bin': data,
  };
}
function archive(input: Record<string, unknown>, prefix = '') {
  return zipSync(Object.fromEntries(Object.entries(input).map(([name, value]) =>
    [prefix + name, value instanceof Uint8Array ? value : strToU8(JSON.stringify(value))])));
}
test('binary Float64 payload, signed zero, indices and absent normals round trip including unaligned input', () => {
  const source = row(), packed = encodeBinaryGeometry([source]);
  const unaligned = new Uint8Array(packed.length + 1); unaligned.set(packed, 1);
  for (const data of [packed, unaligned.subarray(1)]) {
    const decoded = [...decodeBinaryGeometry(data)];
    assert.deepEqual(decoded, [source]); assert(Object.is(decoded[0].positions[0], -0));
    assert.equal(decoded[0].positions[3], 1.123456789012345);
  }
});
test('UTF-8 field decoding preserves a leading BOM in an opaque ID and rejects lossy surrogate encoding', () => {
  const source = { ...row(), id: '\uFEFFopaque-id' };
  assert.equal([...decodeBinaryGeometry(encodeBinaryGeometry([source]))][0].id, source.id);
  assert.throws(() => encodeBinaryGeometry([{ ...row(), id: '\uD800' }]), /二进制/u);
});
test('ZIP binary and legacy paths preserve IDs, instance references, properties, units and Float32 display values', async () => {
  const binary = files(), legacy = files(); delete legacy['geometries/g00001.bin'];
  legacy['manifest.json'] = { lengthUnit: 'm' };
  const r = row();
  legacy['geometries/g00001.json'] = { [r.id]: { type: 'MESH', positions: [...r.positions], indices: [...r.indices], uv: [...r.uv] } };
  for (const prefix of ['', '幼儿园/']) {
    const a = await parseModelZip(archive(binary, prefix), 'same.zip');
    const b = await parseModelZip(archive(legacy, prefix), 'same.zip');
    assert.deepEqual(a.stats, b.stats); assert.deepEqual(a.components, b.components);
    assert.deepEqual(a.nodes, b.nodes); assert.deepEqual(a.units, b.units);
    assert.equal(a.geometries[r.id].positions[3], Math.fround(r.positions[3]));
    // JSON cannot preserve the sign of zero; all other numerical values compare exactly.
    assert(a.geometries[r.id].positions.every((n, i) => n === b.geometries[r.id].positions[i]));
    assert.deepEqual(a.geometries[r.id].indices, b.geometries[r.id].indices);
  }
});
test('binary contract rejects truncation, padding, count, layout and reserved-field corruption', () => {
  const packed = encodeBinaryGeometry([row()]);
  for (const at of [0, 8, 12, 16, 20, 24, 28, 32, 36, 40, 44, 140]) {
    const bad = packed.slice(); bad[at] ^= 1;
    assert.throws(() => [...decodeBinaryGeometry(bad)], /二进制/u, `offset ${at}`);
  }
  assert.throws(() => [...decodeBinaryGeometry(packed.subarray(0, packed.length - 1))]);
  const trailing = new Uint8Array(packed.length + 8); trailing.set(packed);
  assert.throws(() => [...decodeBinaryGeometry(trailing)]);
});
test('bad index, nonfinite/overflow numeric values, duplicate geometry and encoding ambiguity reject the entire model', async () => {
  const source = row(), packed = encodeBinaryGeometry([source]);
  const offset = 16 + Math.ceil((32 + new TextEncoder().encode(source.id).length) / 8) * 8;
  const badIndex = packed.slice(); new DataView(badIndex.buffer).setUint32(offset + source.positions.byteLength, 9, true);
  await assert.rejects(parseModelZip(archive(files(badIndex)), 'bad.zip'), /索引/u);
  for (const value of [NaN, Infinity, 1e100]) {
    const bad = packed.slice(); new DataView(bad.buffer).setFloat64(offset, value, true);
    await assert.rejects(parseModelZip(archive(files(bad)), 'bad.zip'), /非有限|浮点/u);
  }
  const duplicate = files(); duplicate['geometries/g00002.bin'] = packed;
  await assert.rejects(parseModelZip(archive(duplicate), 'bad.zip'), /重复/u);
  const mixed = files(); mixed['geometries/g.json'] = {};
  await assert.rejects(parseModelZip(archive(mixed), 'bad.zip'), /混用/u);
  for (const manifest of [{}, { geometryEncoding: 'future' }]) {
    const bad = files(); bad['manifest.json'] = manifest;
    await assert.rejects(parseModelZip(archive(bad), 'bad.zip'), /声明|编码/u);
  }
  const missing = files(); delete missing['geometries/g00001.bin'];
  await assert.rejects(parseModelZip(archive(missing), 'bad.zip'), /缺少数据/u);
});
test('binary read obeys record and memory limits; temporary reservation releases exactly once', async () => {
  await assert.rejects(parseModelZip(archive(files()), 'small.zip', undefined, { ...MODEL_LIMITS, records: 0 }), /记录数量/u);
  const budget = new ImportMemoryBudget({ ...MODEL_LIMITS, memoryBytes: 1000 });
  const release = budget.temporary(800, 'test');
  assert.throws(() => budget.reserve(201, 'test'), /预算/u);
  release(); release(); budget.reserve(1000, 'test');
  assert.throws(() => budget.reserve(1, 'test'), /预算/u);
  const large = { ...row(), positions: new Float64Array(15000), uv: new Float64Array() };
  await assert.rejects(parseModelZip(archive(files(encodeBinaryGeometry([large]))), 'small-memory.zip', undefined,
    { ...MODEL_LIMITS, memoryBytes: 100000, heapBytes: 100000 }), /二进制几何解码缓冲/u);
});
