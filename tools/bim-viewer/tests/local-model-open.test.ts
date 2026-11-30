import test from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdtemp, writeFile, mkdir, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import vm from 'node:vm';
import { readFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
const require = createRequire(import.meta.url);
const { modelArgument, inspectLocalModel, createModelHandoff, MAX_MODEL_BYTES } = require('../electron/local-model-open.cjs');

test('native handoff accepts one explicit absolute ZIP path with spaces and Chinese', () => {
  const file = path.resolve('test-results/模型 甲 & 乙.zip');
  assert.equal(modelArgument(['viewer', '--open-model', file]), file);
  assert.equal(modelArgument(['viewer']), null);
  for (const args of [['viewer', '--open-model'], ['viewer', '--open-model', 'relative.zip'], ['viewer', '--open-model', path.resolve('model.rvt')], ['viewer', '--open-model', file, '--another'], ['viewer', '--open-model', file, '--open-model', file]]) assert.throws(() => modelArgument(args));
});
test('only bounded actual ZIP files are handed to the existing model parser', async t => {
  const root = await mkdtemp(path.join(tmpdir(), 'bv-open-')); t.after(() => rm(root, { recursive: true, force: true }));
  const good = path.join(root, '模型 test.zip');
  const bytes = Buffer.alloc(22); bytes.writeUInt32LE(0x06054b50); await writeFile(good, bytes);
  const model = await inspectLocalModel(good);
  assert.equal(model.path, good); assert.equal(model.name, '模型 test.zip'); assert.equal(model.size, 22); assert(model.id);
  const bad = path.join(root, 'bad.zip'); await writeFile(bad, Buffer.alloc(22)); await assert.rejects(inspectLocalModel(bad), /ZIP/);
  await assert.rejects(inspectLocalModel(path.join(root, 'missing.zip')));
  const directory = path.join(root, 'directory.zip'); await mkdir(directory); await assert.rejects(inspectLocalModel(directory));
  assert.equal(MAX_MODEL_BYTES, 16 * 1024 ** 3);
  const oversized = path.join(root, 'large.zip');
  const over = Buffer.alloc(65); over.writeUInt32LE(0x04034b50); await writeFile(oversized, over);
  await assert.rejects(inspectLocalModel(oversized, { maxModelBytes: 64 }), /容量上限/);
  assert.equal((await inspectLocalModel(oversized, { maxModelBytes: 65 })).size, 65);
  for (const maxModelBytes of [21, -1, 1.5, NaN, Infinity, Number.MAX_SAFE_INTEGER, 1024 ** 4 + 1])
    await assert.rejects(inspectLocalModel(good, { maxModelBytes }), /安全整数/);
});
test('initial and repeated requests are delivered once without exposing a filesystem path', async () => {
  const notices: string[] = [], errors: string[] = [];
  const handoff = createModelHandoff({ inspect: async (file: string) => ({ path: file, id: 'id', name: path.basename(file), size: 30 }), publish: (model: any) => ({ name: model.name, cacheId: model.id, url: 'app://viewer/models/id', size: model.size }), notify: () => notices.push('ready'), reportError: (error: string) => errors.push(error) });
  for (const name of ['first.zip', '第二个 模型.zip']) {
    await handoff.accept(['viewer', '--open-model', path.resolve(name)]);
    const reference = handoff.take(); assert.equal(reference.name, name); assert.equal(reference.path, undefined); assert.equal(handoff.take(), null);
  }
  await handoff.accept(['viewer', '--open-model', 'relative.zip']); assert.equal(errors.length, 1); assert.equal(notices.length, 2);
});
test('a slower superseded request cannot replace the latest model', async () => {
  let release: (value: any) => void = () => {};
  const handoff = createModelHandoff({ inspect: (file: string) => file.endsWith('first.zip') ? new Promise(resolve => { release = resolve; }) : Promise.resolve({ name: 'second' }), publish: (model: any) => model, notify() {}, reportError() {} });
  const first = handoff.accept(['viewer', '--open-model', path.resolve('first.zip')]);
  await handoff.accept(['viewer', '--open-model', path.resolve('second.zip')]); release({ name: 'first' }); await first;
  assert.equal(handoff.take().name, 'second');
});

test('launch handoff grants a 32 GiB file to the renderer while ordinary inspection keeps its 16 GiB default', async () => {
  const modulePath = fileURLToPath(new URL('../electron/local-model-open.cjs', import.meta.url));
  const localRequire = createRequire(modulePath);
  let requestedBytes = 0, closed = 0;
  const loaded: any = { exports: {} };
  const wrapper = new vm.Script(`(function(require,module,exports){\n${await readFile(modulePath, 'utf8')}\n})`).runInNewContext({ Buffer });
  wrapper((name: string) => name === 'node:fs/promises' ? { open: async () => ({
    stat: async () => ({ isFile: () => true, size: 32 * 1024 ** 3, mtimeMs: 1, dev: 1, ino: 2 }),
    read: async (buffer: Buffer, _offset: number, length: number, position: number) => {
      requestedBytes += length; assert.equal(position, 0); buffer.writeUInt32LE(0x04034b50); return { bytesRead: 4 };
    }, close: async () => { closed++; },
  }) } : localRequire(name), loaded, loaded.exports);
  const api = loaded.exports;
  const file = path.resolve('owned-launch-32-gib.zip');
  await assert.rejects(api.inspectLocalModel(file), /容量上限/);
  const errors: string[] = [];
  const handoff = api.createModelHandoff({ inspect: api.inspectLaunchModel,
    publish: (model: any) => ({ size: model.size, cacheId: model.id }), notify() {}, reportError: (message: string) => errors.push(message) });
  await handoff.accept(['viewer', '--open-model', file]);
  assert.equal(handoff.take().size, 32 * 1024 ** 3);
  assert.deepEqual(errors, []); assert.equal(requestedBytes, 4); assert.equal(closed, 2);
});
