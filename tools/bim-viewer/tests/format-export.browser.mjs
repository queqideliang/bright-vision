import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import path from 'node:path';
import { chromium } from 'playwright';
import { unzipSync, zipSync, strToU8 } from 'fflate';

const require = createRequire(import.meta.url);
const { resolveAssetPath, responseHeaders } = require('../electron/static-assets.cjs');
const root = path.resolve('dist');
const output = path.resolve('test-results', `format-export-${Date.now()}`);
await mkdir(output, { recursive: true });
const errors = [], outside = [], checks = [];
const server = createServer(async (req, res) => {
  const file = resolveAssetPath(root, new URL(req.url, 'http://localhost').pathname);
  if (!file) { res.writeHead(404).end(); return; }
  try { res.writeHead(200, responseHeaders(file)); res.end(await readFile(file)); }
  catch { res.writeHead(404).end(); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const origin = `http://127.0.0.1:${server.address().port}/`;
let browser;
function glb(bytes) {
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  assert.equal(view.getUint32(0, true), 0x46546c67);
  assert.equal(view.getUint32(4, true), 2);
  assert.equal(view.getUint32(8, true), bytes.length);
  assert.equal(view.getUint32(16, true), 0x4e4f534a);
  return JSON.parse(new TextDecoder().decode(bytes.subarray(20, 20 + view.getUint32(12, true))));
}
try {
  browser = await chromium.launch({ executablePath: process.env.BIM_TEST_BROWSER || 'C:/Program Files/Google/Chrome/Application/chrome.exe', headless: true, args: ['--enable-unsafe-swiftshader'] });
  const context = await browser.newContext({ viewport: { width: 1480, height: 940 }, acceptDownloads: true });
  await context.route('**/*', route => {
    const url = route.request().url();
    if (!url.startsWith(origin) && !url.startsWith('blob:')) { outside.push(url); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage();
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(origin);
  assert(await page.locator('#format-export-button').isDisabled());
  await page.locator('#demo-button').click();
  await page.waitForFunction(() => document.querySelector('#component-count')?.textContent === '4');
  await page.locator('#load-overlay').waitFor({ state: 'hidden' });
  await page.locator('#search').fill('示例墙');
  await page.waitForFunction(() => document.querySelectorAll('.component-row').length === 1);
  await page.locator('#format-export-button').click();
  await page.evaluate(() => { window.desktopApp = { getSystemCapacity: async () => ({ availableMemoryBytes: 1 }) }; });
  await page.locator('#format-generate').click();
  await page.waitForFunction(() => document.querySelector('#format-status').textContent.includes('内存预算'));
  assert.equal(await page.locator('#format-save').isVisible(), false);
  await page.evaluate(() => { delete window.desktopApp; });
  await page.locator('#format-close').click();
  checks.push('Insufficient available memory is rejected before cloning into the conversion worker');
  for (const format of ['glb', 'scv']) {
    await page.locator('#format-export-button').click();
    assert.match(await page.locator('#format-scope').textContent(), /全部 4/);
    await page.locator('#format-target').selectOption(format);
    await page.locator('#format-generate').click();
    await page.locator('#format-save').waitFor({ state: 'visible', timeout: 20000 });
    const promise = page.waitForEvent('download');
    await page.locator('#format-save').click();
    const download = await promise;
    assert(download.suggestedFilename().endsWith(`.${format}`));
    const destination = path.join(output, `demo.${format}`);
    await download.saveAs(destination);
    const bytes = await readFile(destination);
    if (format === 'glb') {
      const json = glb(bytes);
      assert.equal(json.nodes.filter(node => node.name?.startsWith('BV_')).length >= 4, true);
    } else {
      const entries = unzipSync(bytes);
      const dataName = Object.keys(entries).find(name => name.endsWith('_data.json'));
      const glbName = Object.keys(entries).find(name => name.endsWith('.glb'));
      assert(dataName && glbName);
      const data = JSON.parse(new TextDecoder().decode(entries[dataName]));
      assert.equal(Object.keys(data.elements).length, 4);
      const names = new Set(glb(entries[glbName]).nodes.map(node => node.name));
      for (const [name, id] of Object.entries(data.elementsByFbxName)) {
        assert(names.has(name)); assert(Object.hasOwn(data.elements, id));
      }
      assert.match(await page.locator('#format-description').textContent(), /尚未完成云端入库实测/);
    }
    await page.screenshot({ path: path.join(output, `${format}-ready.png`) });
    await page.locator('#format-close').click();
    checks.push(`${format} downloaded with all four components despite the UI filter`);
  }
  await page.locator('.component-name').click();
  assert.equal(await page.locator('.id-row code').textContent(), 'demo-wall');
  await page.locator('#language-toggle').click();
  assert.equal(await page.locator('#format-export-button').textContent(), 'Export GLB / SCV');
  await page.locator('#format-export-button').click();
  await page.evaluate(() => { document.querySelector('#format-generate').click(); document.querySelector('#format-cancel').click(); });
  assert.match(await page.locator('#format-status').textContent(), /cancelled/);
  assert.equal(await page.locator('#format-save').isVisible(), false);
  await page.locator('#format-close').click();
  await page.locator('#close-model').click();
  assert(await page.locator('#format-export-button').isDisabled());
  checks.push('Viewer properties survive export; language switch, cancellation and close reset work');
  const matrix = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
  const fixture = { 'components/components.json': [{ Id: 'legacy', name: 'Unknown unit', matrix, Nodes: ['n'] }],
    'nodes/n.json': { n: { geometry: 'g', material: 'm', matrix } }, 'materials/m.json': { m: { color: '#ff0000' } },
    'geometries/g.json': { g: { type: 'MESH', positions: [0, 0, 0, 1000, 0, 0, 0, 0, 1000], indices: [0, 1, 2] } } };
  await page.locator('#file-input').setInputFiles({ name: 'unknown-unit.zip', mimeType: 'application/zip', buffer: Buffer.from(zipSync(Object.fromEntries(Object.entries(fixture).map(([key, value]) => [key, strToU8(JSON.stringify(value))])))) });
  await page.locator('#load-overlay').waitFor({ state: 'hidden' });
  await page.waitForFunction(() => document.querySelector('#component-count')?.textContent === '1');
  await page.locator('#format-export-button').click();
  assert(await page.locator('#format-generate').isDisabled());
  await page.locator('#format-target').selectOption('glb');
  await page.locator('#format-unit').selectOption('mm');
  await page.locator('#format-generate').click();
  await page.locator('#format-save').waitFor({ state: 'visible' });
  await page.setViewportSize({ width: 960, height: 640 });
  await page.locator('#format-save').scrollIntoViewIfNeeded();
  const box = await page.locator('#format-save').boundingBox();
  assert(box && box.y >= 0 && box.y + box.height <= 640);
  await page.screenshot({ path: path.join(output, 'compact.png') });
  checks.push('Unknown units require confirmation; compact dialog keeps save reachable');
  await page.locator('#format-close').click();
  await page.setViewportSize({ width: 390, height: 720 });
  await page.locator('#format-export-button').scrollIntoViewIfNeeded();
  const toolbar = await page.locator('.workflow-nav').boundingBox();
  const exportButton = await page.locator('#format-export-button').boundingBox();
  assert(toolbar && exportButton && exportButton.x >= toolbar.x && exportButton.x + exportButton.width <= toolbar.x + toolbar.width + 1);
  await page.locator('#format-export-button').click();
  assert(await page.locator('#format-export-dialog').isVisible());
  await page.screenshot({ path: path.join(output, 'mobile.png') });
  checks.push('Narrow workflow navigation keeps the active export group and its export entry reachable');
  assert.deepEqual(errors, []); assert.deepEqual(outside, []);
  await writeFile(path.join(output, 'report.json'), JSON.stringify({ result: 'PASS', checks, errors, outside }, null, 2));
  console.log(JSON.stringify({ result: 'PASS', checks, output }));
} catch (error) {
  await writeFile(path.join(output, 'failure.json'), JSON.stringify({ error: String(error), errors, outside }, null, 2));
  throw error;
} finally { await browser?.close(); await new Promise(resolve => server.close(resolve)); }
