import assert from 'node:assert/strict';
import { createHash, randomUUID } from 'node:crypto';
import { createReadStream } from 'node:fs';
import { mkdir, readFile, stat, unlink, writeFile } from 'node:fs/promises';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { createRequire } from 'node:module';
import path from 'node:path';
const require = createRequire(import.meta.url);
const { extractArchiveEntry } = require('../electron/archive-extractor.cjs');
const { inspectLocalModel } = require('../electron/local-model-open.cjs');
const { modelRangeResponse } = require('../electron/local-model-range.cjs');
const execute = promisify(execFile);
const directory = path.resolve('test-results', `native-large-capacity-${randomUUID()}`);
const cache = path.join(directory, 'cache');
await mkdir(directory, { recursive: true });
await execute('python', [path.resolve('tests/make-large-native-fixture.py'), directory], { windowsHide: true, maxBuffer: 1024 ** 2 });
const fixture = JSON.parse(await readFile(path.join(directory, 'fixture.json'), 'utf8'));
assert(fixture.entryBytes > 2 * 1024 ** 3);
const selected = { input: path.join(directory, 'large-outer.zip'), index: 0, kind: 'zip', name: 'large-model.zip',
  root: cache, helperDirectory: path.resolve('native/generated'), maxModelBytes: 3 * 1024 ** 3 };
const started = performance.now();
const extracted = await extractArchiveEntry(selected);
assert.equal(extracted.size, fixture.entryBytes);
const hash = createHash('sha256');
for await (const block of createReadStream(extracted.path)) hash.update(block);
assert.equal(hash.digest('hex'), fixture.entrySha256);
const model = await inspectLocalModel(extracted.path);
const start = 2 * 1024 ** 3 + 1;
const response = await modelRangeResponse(model, new Request('app://viewer/models/owned', { headers: { Range: `bytes=${start}-${start + 15}` } }));
assert.equal(response.status, 206);
assert.equal(response.headers.get('Content-Range'), `bytes ${start}-${start + 15}/${fixture.entryBytes}`);
assert.deepEqual(Buffer.from(await response.arrayBuffer()), Buffer.alloc(16));
const report = { result: 'PASS', fixture, extractedBytes: (await stat(extracted.path)).size,
  checks: ['actual fixed native helper extracted one ZIP64 entry above 2 GiB', 'full extracted SHA256 matches streamed source',
    'native handoff accepted actual file above 2 GiB', 'opaque Range read above 2 GiB returned exact bytes'],
  elapsedSeconds: (performance.now() - started) / 1000,
  peakMemoryMeasured: false, largeBufferAllocated: false, fixtureIsBimModel: false, revitUsed: false,
  extractedPayloadRemovedAfterVerification: true };
const resolvedOutput = path.resolve(extracted.path);
assert(resolvedOutput.startsWith(path.resolve(cache) + path.sep) && path.basename(resolvedOutput) === 'model.zip');
await unlink(resolvedOutput); // Only the owned 2 GiB test output; retain compact source and evidence.
await writeFile(path.join(directory, 'report.json'), JSON.stringify(report, null, 2));
console.log(JSON.stringify({ result: report.result, extractedBytes: report.extractedBytes, elapsedSeconds: report.elapsedSeconds, directory }));
