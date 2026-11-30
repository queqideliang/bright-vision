import assert from 'node:assert/strict';
import { existsSync } from 'node:fs';
import { readFile, mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';
import test, { type TestContext } from 'node:test';
import { unzipSync } from 'fflate';
import { convertBvPackage, exportBasename, exportModelFormat } from '../src/export/index.ts';
import { createDemoModel } from '../src/demo.ts';

const fixture = new URL('../../../test/models/BV-1.4.0-export-fixture.zip', import.meta.url);
const fixturePresent = existsSync(fileURLToPath(fixture));
const fixtureTest = (name: string, fn: (context: TestContext) => Promise<void>) =>
  test(name, { skip: fixturePresent ? false : 'Local test/models/BV-1.4.0-export-fixture.zip is not distributed in public source CI.' }, fn);

fixtureTest('public conversion API reads a real BV package into GLB and SCV without changing input', async () => {
  const input = new Uint8Array(await readFile(fixture)), original = input.slice();
  const events: number[] = [];
  const glb = await convertBvPackage(input, 'fixture.zip', { format: 'glb', onProgress: p => events.push(p.progress) });
  assert.equal(glb.filename, 'fixture.glb');
  assert.equal(glb.mimeType, 'model/gltf-binary');
  assert.equal(glb.parts.reduce((sum, part) => sum + part.length, 0), glb.byteLength);
  assert.equal(new DataView(glb.parts[0].buffer).getUint32(0, true), 0x46546c67);
  assert.equal(events.at(-1), 1);
  const scv = await convertBvPackage(input, 'fixture.zip', { format: 'scv' });
  const entries = unzipSync(scv.parts[0]);
  const data = JSON.parse(new TextDecoder().decode(entries['fixture_data.json']));
  assert.equal(Object.keys(data.elements).length, 2);
  assert.equal(scv.mimeType, 'application/zip');
  assert.deepEqual(input, original);
  await assert.rejects(convertBvPackage(input, 'fixture.zip', { format: 'glb', memoryBytes: 1 }), /memory|内存|预算/iu);
});

test('source units must be known; an explicit verified unit leaves the live model unchanged', async () => {
  const model = createDemoModel(); model.units = { length: 'unknown' };
  await assert.rejects(exportModelFormat(model, { format: 'glb' }), /unit|单位/iu);
  await exportModelFormat(model, { format: 'glb', unit: 'mm' });
  assert.equal(model.units.length, 'unknown');
  await assert.rejects(exportModelFormat(model, { format: 'scv', unit: 'm', maxBytes: 128 }), /limit|exceed|上限/iu);
  assert.equal(exportBasename('a:/x?y.zip'), 'a__x_y');
});

fixtureTest('CLI writes a valid file and refuses to overwrite an existing output', async () => {
  const directory = await mkdtemp(path.join(tmpdir(), 'bv-format-cli-'));
  try {
    const input = fileURLToPath(fixture);
    const output = path.join(directory, 'model.glb');
    const command = [ '--experimental-strip-types', fileURLToPath(new URL('../scripts/convert-model.mjs', import.meta.url)), input, output ];
    const first = spawnSync(process.execPath, command, { encoding: 'utf8' });
    assert.equal(first.status, 0, first.stderr);
    const bytes = await readFile(output);
    assert.equal(bytes.readUInt32LE(0), 0x46546c67);
    assert.equal(bytes.readUInt32LE(8), bytes.length);
    const second = spawnSync(process.execPath, command, { encoding: 'utf8' });
    assert.notEqual(second.status, 0);
    assert.match(second.stderr, /already exists/);
    assert.deepEqual(await readFile(output), bytes);
  } finally {
    assert.equal(path.dirname(path.resolve(directory)), path.resolve(tmpdir()));
    assert(path.basename(directory).startsWith('bv-format-cli-'));
    await rm(directory, { recursive: true, force: true });
  }
});
