import assert from 'node:assert/strict';
import test from 'node:test';
import { mkdtemp, readFile, writeFile, readdir, rm, stat } from 'node:fs/promises';
import { existsSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { unzipSync } from 'fflate';
import { createDemoModel } from '../src/demo.ts';
import { exportScv } from '../src/export/scv.ts';
import { exportGlbParts, estimateGlbPartsBuffers } from '../src/export/glb.ts';
import { estimateFormatExportMemory } from '../src/export/memory.ts';
const { streamScvToFile, resolveConversionLimits, zipFilesToFile, convertBvPackageToScvFile, SCV_ZIP32_ENTRY_MAX_BYTES } = await import(new URL('../scripts/stream-scv.mjs', import.meta.url).href);
const MiB = 1024 ** 2, date = new Date('2026-11-13T00:00:00Z');
const hash = (bytes: Uint8Array) => createHash('sha256').update(bytes).digest('hex');
const text = (bytes: Uint8Array) => new TextDecoder().decode(bytes);
async function temp(t: { after(callback: () => Promise<void>): void }) {
  const root = await mkdtemp(path.join(tmpdir(), 'bv-stream-scv-'));
  t.after(async () => { assert.equal(path.dirname(root), path.resolve(tmpdir())); assert(path.basename(root).startsWith('bv-stream-scv-')); await rm(root, { recursive: true, force: true }); });
  return root;
}

test('disk streamed SCV preserves every GLB byte and every schema field of the existing exporter', async t => {
  const root = await temp(t), model = createDemoModel();
  model.components[0].properties['特殊字符'] = { value: '广州\n"\\😀', zero: 0, nil: null };
  const options = { createdAt: date, maxBytes: 16 * MiB, memoryBytes: 4096 * MiB };
  const previous = await exportScv(model, options), file = path.join(root, 'streamed.scv');
  const streamed = await streamScvToFile(model, file, options), bytes = await readFile(file);
  assert.equal(streamed.sha256, hash(bytes)); assert.equal(streamed.byteLength, bytes.length);
  const expected = unzipSync(previous.bytes), actual = unzipSync(bytes);
  assert.deepEqual(Object.keys(actual).sort(), Object.keys(expected).sort());
  for (const name of Object.keys(expected)) {
    if (name.endsWith('.json')) assert.deepEqual(JSON.parse(text(actual[name])), JSON.parse(text(expected[name])), name);
    else assert.deepEqual(actual[name], expected[name], name);
  }
  assert.equal(bytes.readUInt16LE(6) & 0x0808, 0x0808, 'Streaming ZIP declares descriptors and UTF-8 names');
  assert.equal(streamed.stats.elements, model.components.length);
  assert.deepEqual((await readdir(root)).filter(name => name.startsWith('.bv-scv-stream-')), []);
});

test('repeated attributes stream completely while final compressed budget is smaller than raw JSON and geometry stay shared', async t => {
  const root = await temp(t), model = createDemoModel(), first = model.components[0];
  const shared = { Memo: { description: '重复属性 with complete values '.repeat(2048) } };
  model.components = Array.from({ length: 40 }, (_, i) => ({ ...first, id: `instance-${i}`, properties: shared, typeProperties: shared, familyProperties: shared }));
  const estimate = estimateFormatExportMemory(model, 'glb', 0xffffffff, { includeProperties: false });
  assert.equal(estimate.expandedPropertyBytes, 0, 'Geometry phase does not budget a nonexistent full properties tree');
  assert(estimate.clonedModelBytes > 0, 'Retained model still counts');
  const file = path.join(root, 'repeated.scv'), budget = 512 * 1024;
  const result = await streamScvToFile(model, file, { createdAt: date, maxBytes: budget, memoryBytes: 4096 * MiB });
  assert(result.byteLength < budget); assert(result.stats.dataBytes > budget * 5);
  assert.equal(result.stats.meshes, 1, 'Forty ordinary instances reuse one mesh');
  const entries = unzipSync(await readFile(file)), data = JSON.parse(text(entries[Object.keys(entries).find(name => name.endsWith('_data.json'))!]));
  assert.equal(Object.keys(data.elements).length, 40);
  for (const component of model.components) {
    const row = data.elements[component.id]; assert.equal(row.parameters.description, shared.Memo.description);
    assert.equal(row.param_details.filter((detail: { n: string }) => detail.n === 'description').length, 3, 'All family/type/instance scopes retained');
    assert.equal(row.bv_source.componentId, component.id);
  }
});

test('bridge streams fast and compact SCVs to an exclusive private path without raw staging files', async t => {
  const root = await temp(t), model = createDemoModel();
  model.components[0].properties['Memo'] = { text: '换层，😀'.repeat(120000) };
  let compact: Record<string, Uint8Array> | undefined;
  for (const fastCompression of [false, true]) {
    const job = await mkdtemp(path.join(root, 'private-'));
    const file = path.join(job, 'converted.scv');
    const stages: string[] = [];
    const result = await streamScvToFile(model, file, { stagedForBridge: true, maxBytes: 0xfffffffe, createdAt: date, fastCompression,
      onProgress: ({ phase }: { phase: string }) => stages.push(phase) });
    assert.deepEqual(await readdir(job), ['converted.scv']);
    assert(stages.indexOf('Streaming SCV ZIP compression') < stages.indexOf('Streaming complete SCV properties to disk'));
    const bytes = await readFile(file), content = unzipSync(bytes);
    assert.equal(hash(bytes), result.sha256);
    assert(result.stats.dataBytes > MiB);
    if (compact) assert.deepEqual(content, compact); else compact = content;
    await assert.rejects(streamScvToFile(model, file, { stagedForBridge: true }), /already exists/);
    assert.equal(hash(await readFile(file)), result.sha256);
  }
  await assert.rejects(streamScvToFile(model, path.join(root, 'invalid.scv'), { maxBytes: 0xffffffff }), /compressed SCV size/);
});

test('streaming shared indexed type records preserves provenance, raw units and distinct type values', async t => {
  const root = await temp(t), model = createDemoModel(), first = model.components[0];
  model.components = Array.from({ length: 3 }, (_, i) => ({ ...first, id: `indexed-${i}`, properties: {}, typeProperties: {}, familyProperties: {},
    quantitySnapshot: undefined, propertyRefs: [i === 1 ? 'instance-b' : 'instance-a', i === 2 ? 'type-b' : 'type-a', null] as [string, string, null] }));
  model.parameterDictionary = { names: ['Length', 'Type Code'], groups: ['Dimensions', 'Identity'], units: ['mm', ''],
    strings: ['1000 mm', 'T-1', 'T-2', 'unique-a', '100', 'document', 'link', 'unique-b', '101'], numbers: [3.280839895013123],
    definitions: [[0, 0, 0, 0, 2, 0], [1, 1, 1, 1, 3, 1]] };
  model.indexedProperties = { records: {
    'instance-a': { rows: new Int32Array([0, 1, 0, 0]), source: new Int32Array([3, 4, 5, 6]) },
    'instance-b': { rows: new Int32Array([0, 1, 0, 0]), source: new Int32Array([7, 8, 5, 6]) },
    'type-a': { rows: new Int32Array([1, 1, 1, -1]) }, 'type-b': { rows: new Int32Array([1, 1, 2, -1]) },
  } };
  const previous = await exportScv(model, { createdAt: date }), output = path.join(root, 'indexed.scv');
  await streamScvToFile(model, output, { createdAt: date });
  const readData = (bytes: Uint8Array) => { const entries = unzipSync(bytes); return JSON.parse(text(entries[Object.keys(entries).find(name => name.endsWith('_data.json'))!])); };
  const data = readData(await readFile(output)); assert.deepEqual(data, readData(previous.bytes));
  assert.equal(data.elements['indexed-0'].typeId, data.elements['indexed-1'].typeId);
  assert.notEqual(data.elements['indexed-0'].typeId, data.elements['indexed-2'].typeId);
  assert.equal(data.elements['indexed-1'].uniqueId, 'unique-b');
  assert.equal(data.elements['indexed-1'].bv_source.elementId, '101');
  assert.equal(data.elements['indexed-2'].parameters['Type Code'], 'T-2');
  assert.equal(data.elements['indexed-0'].parameters.Length, '1000 mm');
  assert(data.elements['indexed-0'].param_details.some((detail: { n: string; v: string; g: string }) => detail.n === 'Length' && detail.v === '3.280839895013123' && detail.g === '数值原始值（Revit 内部单位）'));
});

test('compressed/raw budgets and cancellation fail without publishing partial files or leaving owned jobs', async t => {
  const root = await temp(t), model = createDemoModel();
  for (const [name, options, pattern] of [
    ['compressed', { maxBytes: 128 }, /Compressed SCV/],
    ['raw-json', { maxBytes: MiB, maxDataBytes: 32 }, /limit|raw JSON/],
    ['raw-glb', { maxBytes: MiB, maxGlbBytes: 28 }, /GLB output/],
    ['glb-hard-limit', { maxGlbBytes: 0x100000000 }, /single GLB/],
  ] as const) {
    const file = path.join(root, `${name}.scv`);
    await assert.rejects(streamScvToFile(model, file, { ...options, memoryBytes: 4096 * MiB }), pattern);
    await assert.rejects(stat(file), { code: 'ENOENT' });
  }
  const controller = new AbortController(), file = path.join(root, 'cancelled.scv');
  await assert.rejects(streamScvToFile(model, file, { memoryBytes: 4096 * MiB, signal: controller.signal,
    onProgress: (progress: { phase: string }) => { if (progress.phase === 'Streaming complete SCV properties to disk') controller.abort(new Error('test cancellation')); } }), /test cancellation/);
  await assert.rejects(stat(file), { code: 'ENOENT' });
  assert.deepEqual((await readdir(root)).filter(name => name.startsWith('.bv-scv-stream-')), []);
});

test('an existing or concurrently created output is never replaced', async t => {
  const root = await temp(t), file = path.join(root, 'owned.scv');
  await writeFile(file, 'owner');
  await assert.rejects(streamScvToFile(createDemoModel(), file), /already exists/); assert.equal(await readFile(file, 'utf8'), 'owner');
  const race = path.join(root, 'race.scv');
  await assert.rejects(streamScvToFile(createDemoModel(), race, { memoryBytes: 4096 * MiB,
    onProgress: (progress: { phase: string }) => { if (progress.phase === 'Streaming SCV ZIP compression') writeFileSync(race, 'concurrent owner'); } }), { code: 'EEXIST' });
  assert.equal(await readFile(race, 'utf8'), 'concurrent owner');
  assert.deepEqual((await readdir(root)).filter(name => name.startsWith('.bv-scv-stream-')), []);
});

test('ordinary ZIP rejects the ZIP64 sentinel without allocating or reading a huge entry', async t => {
  const root = await temp(t), file = path.join(root, 'small.txt'); await writeFile(file, 'small entry');
  assert.equal(SCV_ZIP32_ENTRY_MAX_BYTES, 0xfffffffe);
  await assert.rejects(zipFilesToFile([{ name: 'small.txt', path: file }], path.join(root, 'invalid.scv'), { maxEntryBytes: 0xffffffff }), /raw ZIP entry size/);
  await assert.rejects(stat(path.join(root, 'invalid.scv')), { code: 'ENOENT' });
  await zipFilesToFile([{ name: 'small.txt', path: file }], path.join(root, 'valid.scv'), { maxEntryBytes: 0xfffffffe });
  assert.equal(text(unzipSync(await readFile(path.join(root, 'valid.scv')))['small.txt']), 'small entry');
});

test('parts capacity distinguishes new geometry buffers from borrowed indices and chunks JSON byte-identically', () => {
  const model = createDemoModel(), first = model.components[0];
  model.components = Array.from({ length: 900 }, (_, i) => ({ ...first, id: `part-${i}`, name: `Unicode 墙 ${i}` }));
  const geometry = model.geometries[model.nodes[first.nodeIds[0]].geometryId], estimate = estimateGlbPartsBuffers(model);
  assert.equal(estimate.uniqueGeometryBuffers, 1);
  assert.equal(estimate.allocatedBinaryBytes, geometry.positions.byteLength * 2 + (geometry.uv?.byteLength ?? 0));
  assert.equal(estimate.outputBinaryBytes - estimate.allocatedBinaryBytes, geometry.indices.byteLength, 'Original index buffer is borrowed');
  const regular = exportGlbParts(model, { includeProperties: false }); let guardCalls = 0;
  const segmented = exportGlbParts(model, { includeProperties: false, segmentedJson: true, allocationGuard: (bytes, phase) => { assert(bytes >= 0); assert(phase.startsWith('GLB')); guardCalls++; } });
  assert(segmented.parts.length > regular.parts.length); assert(guardCalls > 100);
  assert.deepEqual(Buffer.concat(segmented.parts), Buffer.concat(regular.parts));
  assert.throws(() => exportGlbParts(model, { allocationGuard: (_bytes, phase) => { if (phase === 'GLB transformed geometry buffers') throw new Error('allocation declined'); } }), /allocation declined/);
  model.components = [{ ...first, nodeIds: Array.from({ length: 900 }, () => first.nodeIds[0]) }];
  const checkpoints: string[] = [];
  exportGlbParts(model, { includeProperties: false, segmentedJson: true, allocationGuard: (_bytes, phase) => { if (phase.startsWith('GLB node metadata')) checkpoints.push(phase); } });
  assert(checkpoints.includes('GLB node metadata 128')); assert(checkpoints.includes('GLB node metadata 896'));
});

test('completion listener failure after atomic publication returns success with a warning', async t => {
  const root = await temp(t), file = path.join(root, 'committed.scv');
  const result = await streamScvToFile(createDemoModel(), file, { onProgress: (progress: { phase: string }) => { if (progress.phase === 'SCV ready') throw new Error('terminal listener failed'); } });
  assert(result.warnings.some((warning: string) => warning.includes('terminal listener failed')));
  assert.equal(result.sha256, hash(await readFile(file))); assert.equal(Object.keys(unzipSync(await readFile(file))).length, 3);
  assert.deepEqual((await readdir(root)).filter(name => name.startsWith('.bv-scv-stream-')), []);
  const nullError = await streamScvToFile(createDemoModel(), path.join(root, 'null-error.scv'), { onProgress: (progress: { phase: string }) => { if (progress.phase === 'SCV ready') throw null; } });
  assert(nullError.warnings.some((warning: string) => warning.endsWith('listener failed: null')));
});

test('cancelled conversion performs no archive read and cancellation from parser progress stops before output', async t => {
  const root = await temp(t), cancelled = new AbortController(); cancelled.abort(new Error('cancel before archive'));
  let reads = 0;
  await assert.rejects(convertBvPackageToScvFile({ size: 22, slice() { reads++; throw new Error('Unexpected archive read'); } }, 'source.zip', path.join(root, 'cancelled.scv'), { signal: cancelled.signal }), /cancel before archive/);
  assert.equal(reads, 0);
  const fixturePath = fileURLToPath(new URL('../../../test/models/BV-1.4.0-export-fixture.zip', import.meta.url));
  if (!existsSync(fixturePath)) return;
  const controller = new AbortController(), input = new Uint8Array(await readFile(fixturePath));
  await assert.rejects(convertBvPackageToScvFile(input, 'source.zip', path.join(root, 'progress.scv'), { signal: controller.signal,
    onProgress: () => controller.abort(new Error('cancel parser progress')) }), /cancel parser progress/);
  await assert.rejects(stat(path.join(root, 'progress.scv')), { code: 'ENOENT' });
});

test('CLI memory setting reaches parser capacity and is bounded by actual heap and available RAM', async t => {
  const resolved = resolveConversionLimits(128 * MiB, { totalMemoryBytes: 16 * 1024 ** 3, availableMemoryBytes: 8 * 1024 ** 3, heapLimitBytes: 4 * 1024 ** 3 });
  assert.equal(resolved.memoryBytes, 128 * MiB); assert.equal(resolved.heapBytes, Math.floor(128 * MiB * .65));
  const root = await temp(t), file = path.join(root, 'cli.scv'), input = fileURLToPath(new URL('../../../test/models/BV-1.4.0-export-fixture.zip', import.meta.url));
  if (!existsSync(input)) return;
  const cli = fileURLToPath(new URL('../scripts/convert-model.mjs', import.meta.url)), before = hash(await readFile(input));
  const accepted = spawnSync(process.execPath, ['--experimental-strip-types', cli, input, file, '--memory-mib', '512'], { encoding: 'utf8' });
  assert.equal(accepted.status, 0, accepted.stderr); assert.equal(Object.keys(unzipSync(await readFile(file))).length, 3);
  const refused = spawnSync(process.execPath, ['--experimental-strip-types', cli, input, path.join(root, 'low.glb'), '--memory-mib', '0.00001'], { encoding: 'utf8' });
  assert.notEqual(refused.status, 0); assert.match(refused.stderr, /内存|预算|byte budget|memory/);
  assert.equal(hash(await readFile(input)), before);
});
