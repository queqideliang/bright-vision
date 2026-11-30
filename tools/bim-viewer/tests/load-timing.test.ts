import assert from 'node:assert/strict';
import test from 'node:test';
import { strToU8, zipSync } from 'fflate';
import { ImportTimings } from '../src/import/load-timing.ts';
import { ModelOpenTiming } from '../src/open-timing.ts';
import { ModelArchive } from '../src/import/zip.ts';
import { jsonRecords } from '../src/import/json-stream.ts';
import { parseModelZip, MODEL_LIMITS } from '../src/import/parse.ts';

const identity = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
function fixture(): Uint8Array {
  const data = {
    'components/components00001.json': [{ Id: 'e', name: '墙', Nodes: ['n'], Property: 'p', matrix: identity }],
    'nodes/n00001.json': { n: { geometry: 'g', material: 'm', matrix: identity } },
    'geometries/g00001.json': { g: { type: 'MESH', positions: [0, 0, 0, 1, 0, 0, 0, 1, 0], indices: [0, 1, 2] } },
    'materials/m00001.json': { m: { color: '#abcdef' } },
    'properties/p00001.json': { p: { 参数: { 文本: '中文', 原始值: 1.23456789012345 } } },
    'manifest.json': { schema: 'Bright.Vision.Model/1', lengthUnit: 'm' },
  };
  return zipSync(Object.fromEntries(Object.entries(data).map(([name, value]) => [name, strToU8(JSON.stringify(value))])));
}

test('sequential wall phases partition elapsed; nested operations are separate and snapshots cannot mutate the collector', () => {
  let now = 10;
  const timing = new ImportTimings(() => now);
  now = 20; timing.phase('geometry'); timing.operation('archiveRead', 4); timing.count('archiveReadBytes', 20);
  now = 55; timing.phase('properties'); timing.operation('archiveCrc', 3);
  now = 80; timing.finish(); now = 1000;
  const snapshot = timing.snapshot();
  assert.equal(snapshot.elapsedMilliseconds, 70);
  assert.equal(Object.values(snapshot.phaseMilliseconds).reduce((a, b) => a + b, 0), 70);
  assert.equal(snapshot.phaseMilliseconds.geometry, 35);
  assert.equal(snapshot.operationMilliseconds.archiveRead, 4);
  snapshot.phaseMilliseconds.geometry = 900; snapshot.counters.archiveReadBytes = 0;
  assert.equal(timing.snapshot().phaseMilliseconds.geometry, 35);
  assert.equal(timing.snapshot().counters.archiveReadBytes, 20);
});

test('JSON processing timing excludes upstream waits and downstream model conversion between yielded records', async () => {
  let time = 0;
  const timing = new ImportTimings(() => ++time);
  async function* source() {
    time += 1000; yield strToU8('{"a":"中文",');
    time += 2000; yield strToU8('"b":[1,2,3]}');
  }
  const rows: [string, unknown][] = [];
  for await (const row of jsonRecords(source(), false, 'fixture', { timings: timing })) {
    rows.push(row); time += 5000;
  }
  timing.finish();
  assert.deepEqual(rows, [['a', '中文'], ['b', [1, 2, 3]]]);
  const measured = timing.snapshot();
  assert.ok(measured.elapsedMilliseconds >= 13000);
  assert.ok(measured.operationMilliseconds.jsonRecordProcessing! < 100, 'Generator consumer/upstream delay was charged as JSON CPU work');
  assert.equal(measured.counters.jsonRecords, 2);
  assert.equal(measured.counters.jsonBytes, strToU8('{"a":"中文","b":[1,2,3]}').length);
});

test('instrumented ZIP still validates payload and distinguishes source reads, inflate and CRC', async () => {
  const payload = strToU8('abcdef 中文 '.repeat(200));
  const bytes = zipSync({ 'data.txt': payload });
  let now = 0;
  const timings = new ImportTimings(() => ++now);
  const source = { size: bytes.length, slice: (start: number, end: number) => ({ arrayBuffer: async () => {
    now += 50; return bytes.slice(start, end).buffer;
  } }) };
  const archive = new ModelArchive(source, MODEL_LIMITS, timings);
  const entries = await archive.inspect(); const parts: Uint8Array[] = [];
  for await (const part of archive.chunks(entries[0]!)) parts.push(part);
  assert.deepEqual(Buffer.concat(parts), Buffer.from(payload));
  const snapshot = timings.snapshot();
  assert.ok(snapshot.operationMilliseconds.archiveRead! >= snapshot.counters.archiveReadCalls! * 50);
  assert.ok(snapshot.operationMilliseconds.archiveCrc! > 0);
  assert.ok(snapshot.operationMilliseconds.archiveInflate! >= 0);
  assert.equal(snapshot.counters.archiveDecodedBytes, payload.length);
  const wrong = { ...entries[0]!, crc: entries[0]!.crc ^ 0xff };
  await assert.rejects(async () => { for await (const _ of archive.chunks(wrong)) { /* fully consume */ } }, /校验/);
});

test('production parse instrumentation preserves all model data and measures nonoverlapping content phases', async () => {
  const bytes = fixture(); const plain = await parseModelZip(bytes, 'fixture.zip');
  const timing = new ImportTimings();
  const measured = await parseModelZip(bytes, 'fixture.zip', undefined, undefined, undefined, { timings: timing });
  assert.deepEqual(measured, plain);
  const snapshot = timing.snapshot();
  for (const phase of ['archiveInspect', 'manifest', 'geometries', 'properties', 'components', 'modelAssembly'])
    assert.ok(Number.isFinite(snapshot.phaseMilliseconds[phase]), `Missing phase ${phase}`);
  assert.ok(Math.abs(Object.values(snapshot.phaseMilliseconds).reduce((a, b) => a + b, 0) - snapshot.elapsedMilliseconds) < 0.001);
  assert.ok(snapshot.counters.jsonRecords! >= 7);
  assert.ok(snapshot.operationMilliseconds.jsonRecordProcessing! >= 0);
  assert.ok(snapshot.operationMilliseconds.archiveRead! >= 0);
});

test('open milestones include parsing and handoff while retaining separately labelled presentation times', () => {
  let now = 1000;
  const timing = new ModelOpenTiming(7, now, () => now);
  now = 1500; timing.mark('capacityValidated'); const ordinal = timing.dispatchWorker();
  now = 5000; timing.workerReceived(ordinal, { worker: { elapsedMilliseconds: 3000, phaseMilliseconds: { parseModel: 3000 }, operationMilliseconds: {}, counters: {} } });
  now = 5100; timing.beginPresentation();
  timing.viewerChanged({ startedAt: 5200, boundsReady: 100, firstBatchAttached: 150, firstModelDraw: 200, firstModelDrawBatches: 1, sceneReady: null, batchesAttached: 1 });
  now = 8000; timing.interactive();
  const snapshot = timing.snapshot();
  assert.equal(snapshot.version, 2);
  assert.equal(snapshot.firstModelDraw, 4400);
  assert.equal(snapshot.presentationFirstModelDraw, 300);
  assert.equal(snapshot.fullyInteractive, 7000);
  assert.equal(snapshot.presentationFullyInteractive, 2900);
  assert.equal(snapshot.milestones.modelReceived, 4000);
  assert.equal(snapshot.workerSegments[0]!.dispatched, 500);
  assert.equal(snapshot.workerSegments[0]!.received, 4000);
});

test('archive selection waiting and multiple Worker segments remain explicit rather than counted as decode', () => {
  let now = 0;
  const timing = new ModelOpenTiming(1, now, () => now);
  const first = timing.dispatchWorker(); now = 20; timing.workerReceived(first, undefined, false); timing.beginChoice();
  now = 500; assert.equal(timing.snapshot().choiceWaitMilliseconds, 480);
  assert.equal(timing.snapshot().choiceWaitMilliseconds, 480);
  now = 1000; timing.endChoice(); timing.endChoice(); const second = timing.dispatchWorker();
  now = 1100; timing.workerReceived(second);
  const snapshot = timing.snapshot();
  assert.equal(snapshot.choiceWaitMilliseconds, 980);
  assert.equal(snapshot.workerSegments.length, 2);
  assert.equal(snapshot.workerSegments[0]!.received, null);
  assert.equal(snapshot.workerSegments[1]!.received, 1100);
  assert.equal(snapshot.firstModelDraw, null);
  assert.equal(snapshot.fullyInteractive, null);
});

test('JSON rejection and per-record limits remain enforced when timing is enabled', async () => {
  const timing = new ImportTimings();
  async function* source() { yield strToU8('{"tooLong":"123456789"}'); }
  await assert.rejects(async () => { for await (const _ of jsonRecords(source(), false, 'bad', { maxRecordCharacters: 8, timings: timing })) { /* consume */ } }, /字符限制/);
  assert.ok(timing.snapshot().operationMilliseconds.jsonRecordProcessing! >= 0);
});
