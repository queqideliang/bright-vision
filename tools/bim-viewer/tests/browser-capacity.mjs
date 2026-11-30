import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { createRequire } from 'node:module';
import { chromium } from 'playwright';

const require = createRequire(import.meta.url);
const { resolveAssetPath, responseHeaders } = require('../electron/static-assets.cjs');
const root = path.resolve('dist');
const output = path.resolve('test-results/capacity-ui-0.9.1');
await mkdir(output, { recursive: true });
const errors = [];
const outside = [];
const server = createServer(async (request, response) => {
  const file = resolveAssetPath(root, new URL(request.url, 'http://localhost').pathname);
  if (!file) { response.writeHead(404).end(); return; }
  try { const bytes = await readFile(file); response.writeHead(200, responseHeaders(file)).end(bytes); }
  catch { response.writeHead(404).end(); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const origin = `http://127.0.0.1:${server.address().port}/`;
let browser;
const checks = [];
try {
  browser = await chromium.launch({ executablePath: process.env.BIM_TEST_BROWSER || 'C:/Program Files/Google/Chrome/Application/chrome.exe', headless: true, args: ['--enable-unsafe-swiftshader'] });
  const context = await browser.newContext({ viewport: { width: 1480, height: 940 } });
  await context.route('**/*', route => {
    if (!route.request().url().startsWith(origin) && !route.request().url().startsWith('blob:')) { outside.push(route.request().url()); return route.abort(); }
    return route.continue();
  });
  await context.addInitScript(() => {
    window.__capacityMessages = [];
    const post = Worker.prototype.postMessage;
    Worker.prototype.postMessage = function (data, ...args) {
      if (data?.capacity) window.__capacityMessages.push(data.capacity);
      return post.call(this, data, ...args);
    };
  });
  const page = await context.newPage();
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(origin);
  await page.locator('#capacity-button').click();
  await page.locator('#capacity-profile:enabled').waitFor();
  assert.equal(await page.locator('#capacity-profile').inputValue(), 'auto');
  assert.equal(await page.locator('#capacity-zip').isDisabled(), true);
  assert.match(await page.locator('#capacity-summary').textContent(), /16 GiB/);
  assert.match(await page.locator('#capacity-summary').textContent(), /128 GiB/);
  checks.push('browser automatic fallback uses 16/128 GiB without inventing precise physical memory');

  await page.locator('#capacity-profile').selectOption('custom');
  await page.locator('#capacity-zip').fill('0');
  await page.locator('#capacity-apply').click();
  assert.equal(await page.locator('#capacity-error').isVisible(), true);
  assert.equal(await page.locator('#capacity-dialog').isVisible(), true);
  assert.equal(await page.evaluate(() => localStorage.getItem('bright-vision.model-capacity.v1')), null);
  await page.locator('#capacity-zip').fill('1025');
  await page.locator('#capacity-apply').click();
  assert.equal(await page.locator('#capacity-error').isVisible(), true);
  checks.push('invalid zero/above-hard-limit capacities do not apply or persist');

  await page.locator('#capacity-zip').fill('32');
  await page.locator('#capacity-raw').fill('256');
  await page.locator('#capacity-memory').fill('4');
  await page.screenshot({ path: path.join(output, 'custom-desktop.png') });
  await page.locator('#capacity-apply').click();
  await page.locator('#capacity-dialog').waitFor({ state: 'hidden' });
  const stored = await page.evaluate(() => JSON.parse(localStorage.getItem('bright-vision.model-capacity.v1')));
  assert.deepEqual(stored, { profile: 'custom', compressedGiB: 32, uncompressedGiB: 256, memoryMiB: 4096 });
  await page.reload();
  await page.locator('#capacity-button').click();
  await page.locator('#capacity-profile:enabled').waitFor();
  assert.equal(await page.locator('#capacity-zip').inputValue(), '32');
  assert.equal(await page.locator('#capacity-raw').inputValue(), '256');
  await page.locator('[data-capacity-close]').first().click();
  checks.push('custom capacity survives page restart');

  const model = path.resolve('../../test/BRIGHT-VISION-1.13.0-大模型修复/验收样例-Revit2018-BV1.13.0.zip');
  await page.locator('#file-input').setInputFiles(model);
  await page.waitForFunction(() => document.querySelector('#component-count')?.textContent === '893', undefined, { timeout: 120000 });
  await page.locator('#load-overlay').waitFor({ state: 'hidden' });
  const messages = await page.evaluate(() => window.__capacityMessages);
  assert.deepEqual(messages[0].settings, stored);
  assert.equal(await page.locator('#capacity-button').isDisabled(), false);
  assert.equal(await page.locator('#load-error').isVisible(), false);
  assert.ok(await page.locator('#model-stats').getAttribute('title'));
  checks.push('persisted settings reach actual import Worker; real Revit sample imports and renders 893 components');

  await page.locator('#language-toggle').click();
  await page.locator('#capacity-button').click();
  await page.locator('#capacity-profile:enabled').waitFor();
  assert.doesNotMatch(await page.locator('#capacity-dialog').textContent(), /[\u3400-\u9fff]/u);
  await page.screenshot({ path: path.join(output, 'custom-english.png') });
  await page.setViewportSize({ width: 390, height: 844 });
  const box = await page.locator('#capacity-dialog').boundingBox();
  assert.ok(box.x >= 0 && box.x + box.width <= 390 && box.y >= 0 && box.y + box.height <= 844);
  await page.screenshot({ path: path.join(output, 'custom-mobile.png') });
  checks.push('English labels and narrow viewport dialog remain readable');
  await page.locator('#capacity-profile').selectOption('auto');
  await page.locator('#capacity-apply').click();
  assert.deepEqual(await page.evaluate(() => JSON.parse(localStorage.getItem('bright-vision.model-capacity.v1'))), { profile: 'auto' });

  const beforePending = await page.evaluate(() => {
    window.desktopApp = { getSystemCapacity: () => new Promise(resolve => { window.__resolveHardware = resolve; }) };
    return window.__capacityMessages.length;
  });
  await page.locator('#file-input').setInputFiles(model);
  await page.waitForFunction(() => typeof window.__resolveHardware === 'function');
  await page.locator('#file-input').setInputFiles({ name: 'unsupported.rvt', mimeType: 'application/octet-stream', buffer: Buffer.from('fixture') });
  await page.locator('#load-error').waitFor({ state: 'visible' });
  await page.evaluate(async () => {
    window.__resolveHardware({ totalMemoryBytes: 32 * 1024 ** 3, availableMemoryBytes: 16 * 1024 ** 3, rendererHeapLimitBytes: 4 * 1024 ** 3 });
    await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
  });
  assert.equal(await page.evaluate(() => window.__capacityMessages.length), beforePending, 'a newer invalid file choice must cancel an older import waiting for hardware information');
  assert.equal(await page.locator('#component-count').textContent(), '893');
  checks.push('newer unsupported file choice cancels an older import still awaiting hardware information');
  assert.deepEqual(errors, []);
  assert.deepEqual(outside, []);
  checks.push('return to automatic clears custom values; no page errors or external requests');
  const report = { result: 'PASS', checks, errors, outside, realModelComponents: 893, testedAbove2GiBModelRendering: false, screenshots: ['custom-desktop.png', 'custom-english.png', 'custom-mobile.png'] };
  await writeFile(path.join(output, 'report.json'), JSON.stringify(report, null, 2));
  console.log(JSON.stringify(report));
} finally {
  await browser?.close();
  await new Promise(resolve => server.close(resolve));
}
