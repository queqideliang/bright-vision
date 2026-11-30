import test from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdtemp, writeFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
const require = createRequire(import.meta.url);
const { transportLimits, requestedRendererHeapBytes, systemCapacity, HARD_TRANSPORT_BYTES } = require('../electron/system-capacity.cjs');
const { byteRange, modelRangeResponse } = require('../electron/local-model-range.cjs');
const { inspectLocalModel } = require('../electron/local-model-open.cjs');
const GiB = 1024 ** 3;

test('native transport defaults and custom limits remain independent of physical memory', () => {
  assert.deepEqual(transportLimits(), { maxModelBytes: 16 * GiB, maxArchiveBytes: 128 * GiB });
  assert.equal(transportLimits({ maxModelBytes: HARD_TRANSPORT_BYTES }).maxModelBytes, 1024 ** 4);
  for (const value of [null, '17179869184', 2.5, 21, -1, Infinity, NaN, 1024 ** 4 + 1])
    assert.throws(() => transportLimits({ maxModelBytes: value }));
});

test('reported observed heap never becomes the requested heap; unknown observed limit is omitted', () => {
  assert.equal(requestedRendererHeapBytes(32 * GiB), 8 * GiB);
  const measured = systemCapacity({ totalMemoryBytes: 32 * GiB, availableMemoryBytes: 10 * GiB,
    rendererHeapLimitBytes: 3760000000, requestedHeapBytes: 8 * GiB });
  assert.equal(measured.rendererHeapLimitBytes, 3760000000);
  assert.equal(measured.requestedRendererHeapBytes, 8 * GiB);
  assert(measured.recommendedHeapBudgetBytes <= 3760000000 * 0.65);
  assert.equal(measured.availableMemoryBytes, measured.freeMemoryBytes);
  const unknown = systemCapacity({ totalMemoryBytes: 32 * GiB, availableMemoryBytes: GiB });
  assert.equal('rendererHeapLimitBytes' in unknown, false);
  assert.equal(unknown.rendererHeapMeasurement, 'unavailable');
  assert(unknown.recommendedHeapBudgetBytes <= GiB / 2 * 0.65);
});

test('Range arithmetic preserves offsets above 32 bits without oversized chunks', () => {
  const start = 9 * GiB + 17;
  assert.deepEqual(byteRange(`bytes=${start}-${start + 31}`, 16 * GiB), { start, end: start + 31, length: 32 });
  assert.deepEqual(byteRange(`bytes=${1024 ** 4 - 1}-${1024 ** 4 - 1}`, 1024 ** 4), { start: 1024 ** 4 - 1, end: 1024 ** 4 - 1, length: 1 });
  for (const header of ['bytes=0-', 'bytes=-1-5', 'bytes=3-2', 'bytes=0-134217728', 'bytes=9007199254740992-9007199254740993', 'bytes=0-2,4-5'])
    assert.equal(byteRange(header, 16 * GiB), null);
  assert.equal(byteRange('bytes=0-1', Number.MAX_SAFE_INTEGER), null);
});

test('opaque model range reads exact bytes, HEAD returns no body, changed files are rejected', async t => {
  const parent = path.resolve(tmpdir());
  const root = await mkdtemp(path.join(parent, 'bv-range-'));
  t.after(async () => { assert.equal(path.dirname(root), parent); await rm(root, { recursive: true, force: true }); });
  const file = path.join(root, 'model.zip');
  const bytes = Buffer.alloc(128); bytes.writeUInt32LE(0x04034b50); Buffer.from('range-expected').copy(bytes, 32);
  await writeFile(file, bytes);
  const model = await inspectLocalModel(file);
  const request = (method = 'GET') => new Request('app://viewer/models/opaque', { method, headers: { Range: 'bytes=32-45' } });
  const response = await modelRangeResponse(model, request());
  assert.equal(response.status, 206);
  assert.equal(Buffer.from(await response.arrayBuffer()).toString(), 'range-expected');
  assert.equal(response.headers.get('Content-Range'), 'bytes 32-45/128');
  const head = await modelRangeResponse(model, request('HEAD'));
  assert.equal(head.status, 206); assert.equal((await head.arrayBuffer()).byteLength, 0);
  await writeFile(file, Buffer.alloc(129));
  assert.equal((await modelRangeResponse(model, request())).status, 409);
});
