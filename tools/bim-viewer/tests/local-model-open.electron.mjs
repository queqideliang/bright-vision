import assert from 'node:assert/strict';
import { _electron } from 'playwright';
import { createRequire } from 'node:module';
import { mkdir, writeFile, readFile } from 'node:fs/promises';
import { spawn } from 'node:child_process';
import path from 'node:path';
import { strToU8, zipSync } from 'fflate';
const require = createRequire(import.meta.url);
const run = path.resolve('test-results', `local-model-open-${Date.now()}`);
const profile = path.join(run, 'profile');
await mkdir(profile, { recursive: true });
await writeFile(path.join(profile, 'desktop-settings.json'), JSON.stringify({ sourceKind: 'local', feedDirectory: path.join(run, 'no-online-feed'), language: 'zh' }));
function fixture(id) {
  const matrix = [1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1];
  const files = {
    'components/components-0-0.json': [{ Id: id, name: id, BuildInCategory: '墙', familyName: '基本墙', familySymbol: '测试类型', matrix, Nodes: [0] }],
    'nodes/nodes-0-0.json': { 0: { geometry: 0, material: 'm', matrix } },
    'geometries/geometries-0-0.json': { 0: { type: 'MESH', positions: [-1,0,0,1,0,0,0,0,2], indices: [0,1,2], uv: [], normals: [] } },
    'materials/materials-0-0.json': { m: { color: [80,140,210], opacity: 1 } },
  };
  return zipSync(Object.fromEntries(Object.entries(files).map(([name, value]) => [name, strToU8(JSON.stringify(value))])));
}
const first = path.join(run, '首个 模型 & 甲.zip'), second = path.join(run, '第二个 模型.zip');
await writeFile(first, fixture('first-handoff-wall')); await writeFile(second, fixture('second-handoff-wall'));
const env = { ...process.env, BIM_TEST_USER_DATA: profile }; delete env.ELECTRON_RUN_AS_NODE;
const executablePath = process.env.BIM_TEST_PACKAGED || require('electron');
const prefix = process.env.BIM_TEST_PACKAGED ? [] : ['.'];
let desktop;
try {
  desktop = await _electron.launch({ executablePath, cwd: process.cwd(), args: [...prefix, '--test-hidden', '--open-model', first], env, timeout: 60000 });
  const page = await desktop.firstWindow();
  const errors = []; page.on('pageerror', error => errors.push(error.message));
  await page.waitForFunction(() => document.querySelector('#component-count')?.textContent === '1', { timeout: 60000 });
  await page.waitForFunction(() => document.querySelector('#model-label')?.textContent?.includes('首个'));
  assert.equal(await page.locator('#load-error').isVisible(), false);
  assert.equal(await desktop.evaluate(({ BrowserWindow }) => BrowserWindow.getAllWindows()[0].isVisible()), false);
  const applicationVersion = await desktop.evaluate(({ app }) => app.getVersion());
  assert.equal(applicationVersion, JSON.parse(await readFile('package.json', 'utf8')).version);
  const capacity = await page.evaluate(() => window.desktopApp.getSystemCapacity());
  assert(Number.isSafeInteger(capacity.totalMemoryBytes) && capacity.totalMemoryBytes > 0);
  assert(Number.isSafeInteger(capacity.availableMemoryBytes) && capacity.availableMemoryBytes >= 0);
  assert(capacity.availableMemoryBytes <= capacity.totalMemoryBytes);
  assert(Number.isSafeInteger(capacity.requestedRendererHeapBytes));
  assert.equal(capacity.transport.defaultModelBytes, 16 * 1024 ** 3);
  assert.equal(capacity.transport.hardModelBytes, 1024 ** 4);
  if (capacity.rendererHeapLimitBytes !== undefined) {
    assert(Number.isSafeInteger(capacity.rendererHeapLimitBytes) && capacity.rendererHeapLimitBytes > 0);
    assert(capacity.recommendedHeapBudgetBytes <= capacity.rendererHeapLimitBytes * 0.65);
  }
  assert.equal(await page.evaluate(async () => (await fetch('app://viewer/models/not-authorized', { headers: { Range: 'bytes=0-3' } })).status), 404);
  assert.equal(await page.evaluate(async () => {
    try { await window.localBim.openArchiveEntry('C:\\arbitrary-user-file.zip', { index: 0, kind: 'zip', name: 'model.zip' }); return false; }
    catch { return true; }
  }), true, 'A renderer string must not authorize a native file path.');
  const raw = await page.evaluate(() => window.localBim.takeLaunchModel()); assert.equal(raw, null);
  await desktop.evaluate(({ app, dialog }) => {
    globalThis.__bvLaunchDiagnostics = { argv: [], dialogs: [] };
    app.on('second-instance', (_event, argv) => globalThis.__bvLaunchDiagnostics.argv.push(argv));
    dialog.showMessageBox = async (...args) => { globalThis.__bvLaunchDiagnostics.dialogs.push(args.at(-1)); return { response: 0 }; };
  });
  await new Promise((resolve, reject) => {
    const child = spawn(executablePath, [...prefix, '--test-hidden', '--open-model', second], { cwd: process.cwd(), env, windowsHide: true, stdio: 'ignore' });
    child.once('error', reject); child.once('close', code => code === 0 ? resolve() : reject(new Error(`Secondary instance exited ${code}`)));
  });
  try { await page.waitForFunction(() => document.querySelector('#model-label')?.textContent?.includes('第二个'), null, { timeout: 15000 }); }
  catch (error) {
    const diagnostics = await desktop.evaluate(() => globalThis.__bvLaunchDiagnostics);
    await writeFile(path.join(run, 'failure.json'), JSON.stringify({ diagnostics, label: await page.locator('#model-label').textContent(), errors }, null, 2));
    console.log(JSON.stringify(diagnostics)); throw error;
  }
  assert.equal(await page.locator('#component-count').textContent(), '1');
  const state = await desktop.evaluate(({ BrowserWindow }) => ({ windows: BrowserWindow.getAllWindows().length, visible: BrowserWindow.getAllWindows().some(window => window.isVisible()) }));
  assert.deepEqual(state, { windows: 1, visible: false });
  // The actual packaged preload and IPC supply the hardware values. No mocked
  // bridge or ordinary user profile is used for this capacity UI acceptance.
  await page.locator('#load-overlay').waitFor({ state: 'hidden' });
  await page.locator('#capacity-button').click();
  await page.locator('#capacity-profile:enabled').waitFor();
  assert.equal(await page.locator('#capacity-profile').inputValue(), 'auto');
  assert.equal(await page.locator('#capacity-zip').isDisabled(), true);
  const autoSummary = await page.locator('#capacity-summary').textContent();
  assert.match(autoSummary, /16 GiB/); assert.match(autoSummary, /128 GiB/);
  assert.match(autoSummary, /本机内存：/u); assert.match(autoSummary, /当前可用：/u);
  assert(autoSummary.includes(`${Number((capacity.totalMemoryBytes / 1024 ** 3).toFixed(2))} GiB`));
  if (capacity.rendererHeapLimitBytes !== undefined) {
    assert.match(autoSummary, /对象运行时上限：/u);
    assert(autoSummary.includes(`${Number((capacity.rendererHeapLimitBytes / 1024 ** 3).toFixed(2))} GiB`));
  }
  await page.screenshot({ path: path.join(run, 'capacity-auto.png') });
  await page.locator('#capacity-profile').selectOption('custom');
  await page.locator('#capacity-zip').fill('32');
  await page.locator('#capacity-raw').fill('256');
  await page.locator('#capacity-memory').fill('4');
  await page.screenshot({ path: path.join(run, 'capacity-custom.png') });
  await page.locator('#capacity-apply').click();
  await page.locator('#capacity-dialog').waitFor({ state: 'hidden' });
  const customSettings = await page.evaluate(() => JSON.parse(localStorage.getItem('bright-vision.model-capacity.v1')));
  assert.deepEqual(customSettings, { profile: 'custom', compressedGiB: 32, uncompressedGiB: 256, memoryMiB: 4096 });
  await page.evaluate(() => {
    window.__capacityMessages = [];
    const post = Worker.prototype.postMessage;
    Worker.prototype.postMessage = function(data, ...args) {
      if (data?.capacity) window.__capacityMessages.push(data.capacity);
      return post.call(this, data, ...args);
    };
  });
  const realSample = path.resolve('../../test/BRIGHT-VISION-1.13.0-大模型修复/验收样例-Revit2018-BV1.13.0.zip');
  await page.locator('#file-input').setInputFiles(realSample);
  await page.waitForFunction(() => document.querySelector('#component-count')?.textContent === '893', undefined, { timeout: 120000 });
  await page.locator('#load-overlay').waitFor({ state: 'hidden' });
  assert.equal(await page.locator('#load-error').isVisible(), false);
  const workerCapacity = await page.evaluate(() => window.__capacityMessages);
  assert.equal(workerCapacity.length, 1);
  assert.deepEqual(workerCapacity[0].settings, customSettings);
  assert.equal(workerCapacity[0].hardware.totalMemoryBytes, capacity.totalMemoryBytes);
  assert(Number.isSafeInteger(workerCapacity[0].hardware.availableMemoryBytes));
  if (capacity.rendererHeapLimitBytes !== undefined) assert.equal(workerCapacity[0].hardware.heapLimitBytes, capacity.rendererHeapLimitBytes);
  await page.screenshot({ path: path.join(run, 'capacity-real-sample.png') });
  await page.locator('#capacity-button').click();
  await page.locator('#capacity-profile:enabled').waitFor();
  assert.equal(await page.locator('#capacity-zip').inputValue(), '32');
  assert.equal(await page.locator('#capacity-raw').inputValue(), '256');
  await page.locator('#capacity-profile').selectOption('auto');
  await page.locator('#capacity-apply').click();
  assert.deepEqual(await page.evaluate(() => JSON.parse(localStorage.getItem('bright-vision.model-capacity.v1'))), { profile: 'auto' });
  assert.equal(await desktop.evaluate(({ BrowserWindow }) => BrowserWindow.getAllWindows().some(window => window.isVisible())), false);
  assert.deepEqual(errors, []);
  await writeFile(path.join(run, 'report.json'), JSON.stringify({ result: 'PASS', applicationVersion, firstModelLoaded: true, secondInstanceLoaded: true, chineseAndSpacedPaths: true, singleWindow: true, windowShown: false, nativeDesktopInput: false, systemCapacity: capacity, arbitraryRendererPathRejected: true, opaqueModelAuthorizationRequired: true, fixture: 'synthetic handoff ZIPs and real 893-component Revit sample', packaged: !!process.env.BIM_TEST_PACKAGED,
    capacityUi: { actualNativeHardware: true, autoSummary, customSettings, workerCapacity: workerCapacity[0], realSampleComponents: 893, restoredAutomatic: true, isolatedUserData: profile, screenshots: ['capacity-auto.png', 'capacity-custom.png', 'capacity-real-sample.png'] }, errors }, null, 2));
  console.log(`PASS: cold launch and existing-instance ZIP handoff, hidden window. ${run}`);
} catch (error) {
  await writeFile(path.join(run, 'test-failure.json'), JSON.stringify({ result: 'FAIL', error: error.stack || String(error), packaged: !!process.env.BIM_TEST_PACKAGED }, null, 2));
  throw error;
} finally { await desktop?.close(); }
