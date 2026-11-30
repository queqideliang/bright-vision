import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import path from 'node:path';
import { chromium } from 'playwright';
import { zipSync, strToU8 } from 'fflate';

const require = createRequire(import.meta.url);
const { resolveAssetPath, responseHeaders } = require('../electron/static-assets.cjs');
const root = path.resolve('dist');
const output = path.resolve('test-results', `vim-export-${Date.now()}`);
await mkdir(output, { recursive: true });
const checks = []; const errors = []; const outside = [];
const server = createServer(async (req, res) => {
  const file = resolveAssetPath(root, new URL(req.url, 'http://localhost').pathname);
  if (!file) { res.writeHead(404).end(); return; }
  try { res.writeHead(200, responseHeaders(file)); res.end(await readFile(file)); }
  catch { res.writeHead(404).end(); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const origin = `http://127.0.0.1:${server.address().port}/`;
let browser;
function bfast(bytes) {
  assert.equal(bytes.readBigUInt64LE(0), 0xbfa5n);
  const count = Number(bytes.readBigUInt64LE(24));
  const buffers = Array.from({ length: count }, (_, i) => bytes.subarray(Number(bytes.readBigUInt64LE(32 + i * 16)), Number(bytes.readBigUInt64LE(40 + i * 16))));
  const names = buffers[0].toString('utf8').split('\0').filter(Boolean);
  assert.equal(names.length, count - 1);
  return Object.fromEntries(names.map((name, i) => [name, buffers[i + 1]]));
}
async function verifyCompactSave(page, screenshot) {
  const layout = await page.evaluate(async () => {
    const content = document.querySelector('.vim-export-content');
    content.scrollTop = content.scrollHeight;
    await new Promise(resolve => requestAnimationFrame(resolve));
    const rect = element => {
      const box = element.getBoundingClientRect();
      return { top: box.top, bottom: box.bottom, left: box.left, right: box.right, height: box.height };
    };
    return { scrollHeight: content.scrollHeight, clientHeight: content.clientHeight, scrollTop: content.scrollTop,
      content: rect(content), dialog: rect(document.querySelector('#vim-export-dialog')), save: rect(document.querySelector('#vim-save')), viewportHeight: innerHeight };
  });
  assert(layout.clientHeight > 0, 'export content must have a visible scroll viewport');
  assert(layout.dialog.height <= layout.viewportHeight * 0.85 + 1, 'compact dialog stays within its viewport height budget');
  if (layout.scrollHeight > layout.clientHeight) {
    assert(layout.scrollTop > 0, 'overflowing content can scroll');
    assert(Math.abs(layout.scrollHeight - layout.clientHeight - layout.scrollTop) <= 1, 'content can reach its bottom');
  }
  assert(layout.save.top >= Math.max(layout.content.top, layout.dialog.top) - 1, 'save button is fully below the visible content top');
  assert(layout.save.bottom <= Math.min(layout.content.bottom, layout.dialog.bottom) + 1, 'save button is fully above the visible content bottom');
  assert(layout.save.left >= layout.dialog.left && layout.save.right <= layout.dialog.right, 'save button is fully inside the dialog horizontally');
  await page.screenshot({ path: path.join(output, screenshot) });
  return layout;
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
  await page.addInitScript(() => {
    window.__vimLimits = [];
    const NativeWorker = window.Worker;
    window.Worker = class extends NativeWorker {
      postMessage(message, ...rest) {
        if (message.model && message.options) window.__vimLimits.push(message.options.maxBytes);
        return super.postMessage(message, ...rest);
      }
    };
  });
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(origin);
  assert.equal(await page.locator('#vim-export-button').isDisabled(), true);
  await page.locator('#demo-button').click();
  await page.locator('#load-overlay').waitFor({ state: 'hidden' });
  await page.waitForFunction(() => document.querySelector('#component-count')?.textContent === '4');
  await page.locator('#search').fill('示例墙');
  await page.waitForFunction(() => document.querySelectorAll('.component-row').length === 1);
  await page.locator('#vim-export-button').click();
  assert.match(await page.locator('#vim-scope').textContent(), /全部 4/);
  assert.equal(await page.locator('#vim-capacity').inputValue(), String(8 * 1024 ** 3));
  await page.locator('#vim-capacity').selectOption(String(1024 ** 3));
  assert.match(await page.locator('#vim-memory').textContent(), /1 GiB/u);
  await page.evaluate(() => { window.desktopApp = { getSystemCapacity: async () => ({ availableMemoryBytes: 1 }) }; });
  await page.locator('#vim-generate').click();
  await page.waitForFunction(() => document.querySelector('#vim-status').textContent.includes('请释放内存'));
  assert.equal(await page.locator('#vim-save').isVisible(), false);
  assert.deepEqual(await page.evaluate(() => window.__vimLimits), []);
  await page.evaluate(() => { delete window.desktopApp; });
  checks.push('selected limit persists and insufficient RAM is refused before cloning the model into a Worker');
  await page.locator('#vim-generate').click();
  try { await page.locator('#vim-save').waitFor({ state: 'visible', timeout: 15000 }); }
  catch (error) {
    const diagnostics = { status: await page.locator('#vim-status').textContent(), unit: await page.locator('#vim-unit').inputValue(), errors, outside };
    await writeFile(path.join(output, 'failure.json'), JSON.stringify(diagnostics, null, 2));
    await page.screenshot({ path: path.join(output, 'failure.png') });
    console.error(JSON.stringify({ ...diagnostics, output })); throw error;
  }
  const chineseWarnings = await page.locator('#vim-warnings').textContent();
  assert.match(chineseWarnings, /本文件包含全部已加载的 BV 快照/);
  assert.doesNotMatch(chineseWarnings, /This VIM contains|Some components have|Family and type organizational/);
  assert.match(await page.locator('#vim-memory').textContent(), /1 GiB.*内存/u);
  assert.deepEqual(await page.evaluate(() => window.__vimLimits), [1024 ** 3]);
  assert.equal(await page.evaluate(() => localStorage.getItem('bright-vision.vim-output-capacity.v1')), String(1024 ** 3));
  checks.push('Chinese export warnings and the output-size/memory note are localized');
  const downloading = page.waitForEvent('download');
  await page.locator('#vim-save').click();
  const download = await downloading;
  assert.match(download.suggestedFilename(), /\.vim$/);
  await download.saveAs(path.join(output, 'demo.vim'));
  const buffers = bfast(await readFile(path.join(output, 'demo.vim')));
  const entities = bfast(buffers.entities);
  assert.ok(bfast(entities['Vim.Element'])['string:Name'].length >= 4 * 4);
  assert.match(buffers.header.toString('utf8'), /vim=1\.0\.0/);
  checks.push('Web Worker creates downloadable VIM with all four records despite a one-record UI filter');
  await page.screenshot({ path: path.join(output, 'export-ready.png') });
  await page.locator('#vim-close').click();
  await page.locator('.component-name').click();
  assert.equal(await page.locator('.id-row code').textContent(), 'demo-wall');
  checks.push('Live model selection and properties remain available after export');
  await page.locator('#language-toggle').click();
  assert.equal(await page.locator('#vim-export-button').textContent(), 'Export VIM');
  await page.locator('#vim-export-button').click();
  assert.match(await page.locator('#vim-scope').textContent(), /all 4/);
  assert.equal(await page.locator('#vim-capacity').inputValue(), String(1024 ** 3));
  await page.evaluate(() => { document.querySelector('#vim-generate').click(); document.querySelector('#vim-cancel').click(); });
  assert.match(await page.locator('#vim-status').textContent(), /cancelled/);
  assert.equal(await page.locator('#vim-save').isVisible(), false);
  checks.push('Cancellation terminates conversion without generating a stale download; English UI available');
  await page.locator('#vim-close').click();
  await page.locator('#close-model').click();
  assert.equal(await page.locator('#vim-export-button').isDisabled(), true);
  const matrix = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
  const fixture = { 'components/components.json': [{ Id: 'unknown', name: 'Unknown unit', matrix, Nodes: ['n'] }],
    'nodes/n.json': { n: { geometry: 'g', material: 'm', matrix } }, 'materials/m.json': { m: { color: '#ff0000' } },
    'geometries/g.json': { g: { type: 'MESH', positions: [0, 0, 0, 1, 0, 0, 0, 0, 1], indices: [0, 1, 2] } } };
  await page.locator('#file-input').setInputFiles({ name: 'unknown-unit.zip', mimeType: 'application/zip', buffer: Buffer.from(zipSync(Object.fromEntries(Object.entries(fixture).map(([key, value]) => [key, strToU8(JSON.stringify(value))])))) });
  await page.locator('#load-overlay').waitFor({ state: 'hidden' });
  await page.waitForFunction(() => document.querySelector('#component-count')?.textContent === '1');
  await page.locator('#vim-export-button').click();
  assert.equal(await page.locator('#vim-generate').isDisabled(), true);
  await page.locator('#vim-unit').selectOption('mm');
  assert.equal(await page.locator('#vim-generate').isDisabled(), false);
  await page.locator('#vim-generate').click();
  await page.locator('#vim-save').waitFor({ state: 'visible' });
  const englishWarnings = await page.locator('#vim-warnings').textContent();
  assert.match(englishWarnings, /The package has no LevelInfo\.json/);
  assert.match(englishWarnings, /This VIM contains the complete loaded BV snapshot/);
  assert.doesNotMatch(englishWarnings, /[\u3400-\u9fff]/u);
  checks.push('Legacy ZIP requires an explicit unit; conversion works after unit confirmation');
  await page.setViewportSize({ width: 960, height: 640 });
  const compactEnglish = await verifyCompactSave(page, 'compact-dialog.png');
  assert(compactEnglish.scrollHeight > compactEnglish.clientHeight, 'the compact fixture exercises overflowing export content');
  await page.locator('#vim-close').click();
  await page.locator('#language-toggle').click();
  await page.locator('#vim-export-button').click();
  await page.locator('#vim-unit').selectOption('mm');
  await page.locator('#vim-generate').click();
  await page.locator('#vim-save').waitFor({ state: 'visible' });
  assert.match(await page.locator('#vim-warnings').textContent(), /部分构件没有原生 Revit 标识/u);
  const compactChinese = await verifyCompactSave(page, 'compact-dialog-zh.png');
  checks.push('English and Chinese compact dialogs scroll to a fully visible Save VIM button');
  assert.deepEqual(errors, []); assert.deepEqual(outside, []);
  checks.push('No browser errors or external network requests');
  await writeFile(path.join(output, 'report.json'), JSON.stringify({ result: 'PASS', checks, compactEnglish, compactChinese, errors, outside }, null, 2));
  console.log(JSON.stringify({ result: 'PASS', checks: checks.length, output }));
} finally { await browser?.close(); await new Promise(resolve => server.close(resolve)); }
