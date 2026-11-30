import assert from 'node:assert/strict';
import test from 'node:test';
import { zipSync, strToU8 } from 'fflate';
import { GiB, MiB, MODEL_LIMITS, resolveModelCapacity, ImportMemoryBudget } from '../src/import/capacity.ts';
import { ModelArchive, type SliceSource } from '../src/import/zip.ts';
import { parseModelZip } from '../src/import/parse.ts';
import { jsonRecords } from '../src/import/json-stream.ts';
import { inspectPackage, unpackZipMember } from '../src/import/packages.ts';

function modelFiles(extra: Record<string, unknown> = {}) {
  return Object.fromEntries(Object.entries({
    'components/components-0.json': [{ Id: 'wall', Nodes: ['n'] }],
    'nodes/nodes-0.json': { n: { geometry: 'g', material: 'm' } },
    'geometries/geometries-0.json': { g: { type: 'MESH', positions: [0,0,0,1,0,0,0,1,0], indices: [0,1,2] } },
    ...extra,
  }).map(([key, value]) => [key, strToU8(JSON.stringify(value))]));
}

/** A few KiB of actual bytes mapped above 4 GiB; no large buffer or on-disk fixture. */
function sparseZip64(padding = 5 * GiB) {
  const original = zipSync(modelFiles());
  const old = new DataView(original.buffer, original.byteOffset, original.length);
  const oldEnd = original.length - 22; const oldDirectory = old.getUint32(oldEnd + 16, true);
  const entries: Uint8Array[] = [];
  for (let at = oldDirectory; at < oldEnd;) {
    const names = old.getUint16(at + 28, true), extras = old.getUint16(at + 30, true), comments = old.getUint16(at + 32, true);
    const length = 46 + names + extras + comments;
    const entry = new Uint8Array(length + 12); const view = new DataView(entry.buffer);
    entry.set(original.subarray(at, at + 46 + names + extras));
    entry.set(original.subarray(at + 46 + names + extras, at + length), 46 + names + extras + 12);
    view.setUint16(30, extras + 12, true); view.setUint32(42, 0xffffffff, true);
    const field = 46 + names + extras;
    view.setUint16(field, 1, true); view.setUint16(field + 2, 8, true);
    view.setBigUint64(field + 4, BigInt(padding + old.getUint32(at + 42, true)), true);
    entries.push(entry); at += length;
  }
  const directoryLength = entries.reduce((n, e) => n + e.length, 0);
  const tail = new Uint8Array(directoryLength + 98); let pos = 0;
  for (const entry of entries) { tail.set(entry, pos); pos += entry.length; }
  const v = new DataView(tail.buffer); const footerOffset = padding + oldDirectory + directoryLength;
  v.setUint32(pos, 0x06064b50, true); v.setBigUint64(pos + 4, 44n, true);
  v.setBigUint64(pos + 24, BigInt(entries.length), true); v.setBigUint64(pos + 32, BigInt(entries.length), true);
  v.setBigUint64(pos + 40, BigInt(directoryLength), true); v.setBigUint64(pos + 48, BigInt(padding + oldDirectory), true);
  v.setUint32(pos + 56, 0x07064b50, true); v.setBigUint64(pos + 64, BigInt(footerOffset), true); v.setUint32(pos + 72, 1, true);
  v.setUint32(pos + 76, 0x06054b50, true); v.setUint16(pos + 84, 0xffff, true); v.setUint16(pos + 86, 0xffff, true);
  v.setUint32(pos + 88, 0xffffffff, true); v.setUint32(pos + 92, 0xffffffff, true);
  const segments = [{ start: padding, data: original.subarray(0, oldDirectory) }, { start: padding + oldDirectory, data: tail }];
  const reads: Array<[number, number]> = [];
  const source: SliceSource = { size: padding + oldDirectory + tail.length, slice(start, end) { return { async arrayBuffer() {
    assert(Number.isSafeInteger(start) && Number.isSafeInteger(end));
    assert(end - start <= 65_557, 'small central directory and entry fixture must remain bounded');
    reads.push([start, end]); const result = new Uint8Array(end - start);
    for (const segment of segments) {
      const a = Math.max(start, segment.start), b = Math.min(end, segment.start + segment.data.length);
      if (b > a) result.set(segment.data.subarray(a - segment.start, b - segment.start), a - start);
    }
    return result.buffer;
  } }; } };
  return { source, reads, tail, directoryLength };
}

test('default file limits rise independently from bounded record/entry/metadata protection', () => {
  assert.equal(MODEL_LIMITS.compressedBytes, 16 * GiB);
  assert.equal(MODEL_LIMITS.uncompressedBytes, 128 * GiB);
  assert.equal(MODEL_LIMITS.entryBytes, 16 * GiB);
  assert.equal(MODEL_LIMITS.metadataBytes, 64 * MiB);
  const capacity = resolveModelCapacity({}, { totalMemoryBytes: 32 * GiB, availableMemoryBytes: 20 * GiB, heapLimitBytes: 3_760_000_000 });
  assert(capacity.memoryBudgetBytes < 12 * GiB);
  assert(capacity.limits.heapBytes! <= 3_760_000_000 * 0.65);
  assert(capacity.notes.some(note => /ZIP 大小不等于/u.test(note)));
});

test('custom capacity is validated, hardware-clamped, and heap aliases use the smaller measured value', () => {
  const capacity = resolveModelCapacity({ profile: 'custom', compressedGiB: 32, uncompressedGiB: 256, memoryMiB: 32768 },
    { totalMemoryBytes: 32 * GiB, availableMemoryBytes: 4 * GiB, heapLimitBytes: 8 * GiB, rendererHeapLimitBytes: 3_760_000_000 });
  assert.equal(capacity.limits.compressedBytes, 32 * GiB);
  assert.equal(capacity.limits.uncompressedBytes, 256 * GiB);
  assert(capacity.memoryBudgetBytes <= 4 * GiB * 0.8);
  assert(capacity.limits.heapBytes! <= 3_760_000_000 * 0.65);
  assert(capacity.notes.some(note => /下调/u.test(note)));
  for (const value of [NaN, Infinity, -1, 1025]) assert.throws(() => resolveModelCapacity({ profile: 'custom', compressedGiB: value }));
  assert.throws(() => resolveModelCapacity({}, { totalMemoryBytes: 1, availableMemoryBytes: 2 }));
  assert.throws(() => resolveModelCapacity({}, { heapLimitBytes: NaN }));
});

test('automatic ZIP/raw tiers match exporter ceil-total-RAM policy, including threshold rounding', () => {
  for (const [ramGiB, zipGiB] of [[8,4], [15,4], [15.01,8], [16,8], [31,8], [31.01,16], [32,16],
    [63,16], [63.01,32], [64,32], [127,32], [127.01,64], [128,64], [255,64], [255.01,128], [256,128], [512,128]]) {
    const resolved = resolveModelCapacity({}, { totalMemoryBytes: Math.floor(ramGiB! * GiB) });
    assert.equal(resolved.limits.compressedBytes, zipGiB! * GiB, `RAM ${ramGiB}`);
    assert.equal(resolved.limits.uncompressedBytes, Math.max(32, zipGiB! * 8) * GiB);
  }
  assert.equal(resolveModelCapacity().limits.compressedBytes, 16 * GiB);
  assert.equal(resolveModelCapacity().limits.uncompressedBytes, 128 * GiB);
});

test('5 GiB sparse ZIP64 with local offsets above 4 GiB parses the complete real model using tiny reads', async () => {
  const data = sparseZip64(); const model = await parseModelZip(data.source, 'large.zip');
  assert.equal(model.components[0]!.id, 'wall'); assert.equal(model.stats.triangles, 1);
  assert(data.reads.some(([start]) => start > 4 * GiB));
  assert(data.reads.reduce((sum, [a,b]) => sum + b - a, 0) < 100_000);
});

test('16 GiB default rejection happens without any read; explicit larger profile reads the same sparse model', async () => {
  const data = sparseZip64(17 * GiB);
  await assert.rejects(parseModelZip(data.source, 'large.zip'), /16 GiB/u); assert.equal(data.reads.length, 0);
  const capacity = resolveModelCapacity({ profile: 'custom', compressedGiB: 32 });
  assert.equal((await parseModelZip(data.source, 'large.zip', undefined, capacity.limits)).stats.triangles, 1);
});

test('unsafe ZIP64 offsets, extended-footer overlap and short range reads are rejected', async () => {
  const unsafe = sparseZip64(); const v = new DataView(unsafe.tail.buffer);
  v.setBigUint64(46 + v.getUint16(28, true) + 4, 9007199254740992n, true);
  await assert.rejects(new ModelArchive(unsafe.source, MODEL_LIMITS).inspect(), /ZIP64 数值/u);
  const overlap = sparseZip64(); new DataView(overlap.tail.buffer).setBigUint64(overlap.directoryLength + 4, 45n, true);
  await assert.rejects(new ModelArchive(overlap.source, MODEL_LIMITS).inspect(), /ZIP64 中央目录/u);
  const short: SliceSource = { size: 100, slice: () => ({ arrayBuffer: async () => new ArrayBuffer(1) }) };
  await assert.rejects(new ModelArchive(short, MODEL_LIMITS).inspect(), /分段读取不完整/u);
  assert.throws(() => new ModelArchive({ ...short, size: Number.MAX_SAFE_INTEGER + 1 }, MODEL_LIMITS), /安全整数/u);
});

test('direct parser resource limits are respected before allocation and include current budget in the error', async () => {
  const packed = zipSync(modelFiles());
  await assert.rejects(parseModelZip(packed, 'memory.zip', undefined, { ...MODEL_LIMITS, memoryBytes: 10 }), /中央目录预检.*10 bytes/u);
  await assert.rejects(parseModelZip(packed, 'heap.zip', undefined, { ...MODEL_LIMITS, heapBytes: 10 }), /对象与字符串内存.*10 bytes/u);
  const meter = new ImportMemoryBudget({ ...MODEL_LIMITS, memoryBytes: 100, heapBytes: 50 });
  meter.reserve(60, 'geometry'); assert.throws(() => meter.reserve(41, 'geometry'), /101 bytes.*100 bytes/u);
  meter.reserve(30, 'properties', 30); assert.throws(() => meter.check(0, 'properties', 21), /51 bytes.*50 bytes/u);
  await assert.rejects(parseModelZip(packed, 'invalid.zip', undefined, { ...MODEL_LIMITS, compressedBytes: NaN }), /安全整数/u);
});

test('record size is checked before yield even when delimiter is in the same chunk, and nested JSON is bounded', async () => {
  const collect = async (text: string, split: boolean, limit: number) => {
    async function* chunks() { if (split) { for (const b of strToU8(text)) yield new Uint8Array([b]); } else yield strToU8(text); }
    const result = []; for await (const row of jsonRecords(chunks(), true, 'record', { maxRecordCharacters: limit, maxDepth: 3 })) result.push(row);
    return result;
  };
  assert.equal((await collect('["1234"]', false, 6)).length, 1);
  for (const split of [false, true]) await assert.rejects(collect('["12345",0]', split, 6), /字符限制/u);
  await assert.rejects(collect('[[[[[0]]]]]', false, 100), /层限制/u);
  let yielded = false; let checked = 0;
  async function* payload() { yield strToU8('[{"long":"payload"}]'); }
  await assert.rejects(async () => {
    for await (const _value of jsonRecords(payload(), true, 'decode', { beforeParse: chars => { checked = chars; throw new Error('ZIP decode resource refusal'); } })) yielded = true;
  }, /resource refusal/u);
  assert(checked > 0); assert.equal(yielded, false);
});

test('nested selected model applies the same file budget and cannot unboundedly buffer a large member without OPFS', async () => {
  const outer = zipSync({ 'model.zip': zipSync(modelFiles()) });
  const { archive, choices } = await inspectPackage(outer);
  await assert.rejects(unpackZipMember(archive, choices[0]!.index, { ...MODEL_LIMITS, compressedBytes: 10 }), /当前 ZIP 上限/u);
  // Directory metadata only: rejection occurs before any member chunks are read or allocated.
  archive.entries[choices[0]!.index]!.originalSize = 257 * MiB;
  await assert.rejects(unpackZipMember(archive, choices[0]!.index), /无磁盘临时存储/u);
});
