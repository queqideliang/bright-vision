import assert from 'node:assert/strict';
import { createHash, randomUUID } from 'node:crypto';
import { createRequire } from 'node:module';
import { mkdir, readFile, readdir, stat, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { zipSync, strToU8 } from 'fflate';

// A genuine execution test of this project's fixed build-time helper only.
// No compiler is invoked here; no antivirus setting or blocked fixture changes.
const require = createRequire(import.meta.url);
const { version } = require('../package.json');
const { extractArchiveEntry } = require('../electron/archive-extractor.cjs');
const helperDirectory = path.resolve('native/generated');
const helper = path.join(helperDirectory, 'ArchiveExtractor.exe');
const digest = bytes => createHash('sha256').update(bytes).digest('hex');
const before = await readFile(helper), manifest = JSON.parse(await readFile(path.join(helperDirectory, 'manifest.json'), 'utf8'));
assert.equal(manifest.productVersion, version); assert.equal(manifest.executable.sha256, digest(before));
const directory = path.resolve('test-results', `native-helper-${version}-${randomUUID()}`), cache = path.join(directory, 'cache');
await mkdir(directory, { recursive: true });
const nested = zipSync({ 'fixture.json': strToU8('{"synthetic":true,"company":"Bright Vision"}') });
const input = path.join(directory, 'owned-test-package.zip');
await writeFile(input, zipSync({ 'nested/model.zip': nested, 'readme.txt': strToU8('inert source data') }));
const selected = { input, index: 0, kind: 'zip', name: 'model.zip', root: cache, helperDirectory };
const first = await extractArchiveEntry({ ...selected, maxModelBytes: 24 * 1024 ** 3, maxArchiveBytes: 256 * 1024 ** 3 }); // Real Int64 request parsing, without allocating that capacity.
assert.deepEqual(await readFile(first.path), Buffer.from(nested));
assert.equal(first.size, nested.length); assert.ok(first.path.startsWith(cache + path.sep));
const ownedCount = (await readdir(cache)).length; assert.equal(ownedCount, 1);
await assert.rejects(extractArchiveEntry({ ...selected, index: 1 }), /无法读取包内模型/u);
assert.equal((await readdir(cache)).length, ownedCount, 'Failed non-ZIP selection must remove only its own request data.');
await assert.rejects(extractArchiveEntry({ ...selected, index: 100 }), /无法读取包内模型/u);
assert.equal((await readdir(cache)).length, ownedCount, 'Invalid entry must leave no partial output.');
await assert.rejects(extractArchiveEntry({ ...selected, kind: 'rvt' }), /RVT.*独立读取/u);
const aborted = new AbortController(); aborted.abort();
await assert.rejects(extractArchiveEntry({ ...selected, signal: aborted.signal }), /取消/u);
assert.equal((await readdir(cache)).length, ownedCount);
await assert.rejects(extractArchiveEntry({ ...selected, maxModelBytes: nested.length - 1 }), /容量上限/u);
assert.equal((await readdir(cache)).length, ownedCount, 'Native per-entry limit failure removes only its own partial data.');
await assert.rejects(extractArchiveEntry({ ...selected, maxArchiveBytes: (await stat(input)).size - 1 }), /模型包大小/u);
assert.equal(digest(await readFile(helper)), digest(before));
const report = { result: 'PASS', productVersion: version, source: 'Synthetic ZIP created by this test; no user models',
  helper: { bytes: (await stat(helper)).size, sha256: digest(before) },
  checks: ['actual fixed helper executed for valid nested ZIP with Int64 capacities above 2 GiB', 'extracted exact expected bytes', 'unsupported entry rejected with owned data cleanup', 'invalid index rejected with cleanup', 'raw RVT rejected before launching helper', 'pre-cancel rejected', 'native custom entry limit enforced with cleanup', 'custom outer archive limit enforced', 'fixed helper bytes unchanged'],
  helperWasCompiledByTest: false, blockedLegacyFixtureExecuted: false, securitySettingsChanged: false };
await writeFile(path.join(directory, 'report.json'), JSON.stringify(report, null, 2) + '\n');
console.log(JSON.stringify({ ...report, directory }));
