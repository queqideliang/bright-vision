import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir } from 'node:fs/promises';
import path from 'node:path';
import { chromium } from 'playwright';
import assets from '../electron/static-assets.cjs';

const root = path.resolve('dist');
const server = createServer(async (req, res) => {
  const pathname = new URL(req.url, 'http://localhost').pathname;
  if (pathname === '/review-report/export.mjs') {
    res.writeHead(200, {'Content-Type':'text/javascript'});
    res.end('export function downloadReviewPdf(data) { window.testPdfData=data; }');
    return;
  }
  if (pathname === '/workbench' || pathname === '/unrelated' || pathname === '/models/11111111-1111-4111-8111-111111111111') {
    res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' });
    res.end('<title>Workbench</title><iframe style="width:95vw;height:95vh" src="/bim-viewer/index.html"></iframe>');
    return;
  }
  const file = pathname.startsWith('/bim-viewer/') && assets.resolveAssetPath(root, pathname.slice('/bim-viewer'.length));
  if (!file) { res.writeHead(404).end(); return; }
  try {
    const content = await readFile(file);
    const headers = assets.responseHeaders(file);
    headers['Content-Security-Policy'] = headers['Content-Security-Policy'].replace("frame-ancestors 'none'", "frame-ancestors 'self'");
    res.writeHead(200, headers).end(content);
  } catch { res.writeHead(404).end(); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const url = 'http://127.0.0.1:' + server.address().port + '/bim-viewer/index.html';
let browser;
try {
  await mkdir('test-results', { recursive: true });
  browser = await chromium.launch({ executablePath: process.env.BIM_TEST_BROWSER || 'C:/Program Files/Google/Chrome/Application/chrome.exe',
    headless: true, args: ['--enable-unsafe-swiftshader'] });
  const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(url);
  await page.locator('#welcome').waitFor();
  assert.equal(await page.locator('#welcome-open').isEnabled(), true);
  assert.equal(await page.locator('#revit-button').isEnabled(), true);
  assert.equal(await page.locator('#quantity-tool').isEnabled(), false);
  assert.equal(await page.locator('#welcome-title').innerText(), '模型查看与审核');
  assert.equal(await page.locator('#brand-name').innerText(), 'BRIGHT VISION');
  const unique = await page.evaluate(() => {
    const ids = [...document.querySelectorAll('[id]')].map(node => node.id);
    return ids.length === new Set(ids).size;
  });
  assert(unique, 'The same tool must not be repeated in separate desktop and mobile markup');
  await page.goto(url + '?tool=quantity');
  assert.equal(await page.locator('#welcome-title').innerText(), '工程算量');
  assert.match(await page.locator('#welcome-description').innerText(), /打开后.*构件量表/);
  await page.locator('#language-toggle').click();
  assert.equal(await page.locator('#welcome-title').innerText(), 'Quantity takeoff');
  await page.locator('#language-toggle').click();
  await page.goto(url + '?tool=quantity&demo=1');
  await page.locator('#quantity-controls').waitFor();
  await page.screenshot({ path: 'test-results/workbench-desktop-quantity.png' });
  await page.goto(url + '?tool=review');
  await page.locator('#welcome').waitFor();
  assert.equal(await page.locator('#welcome-title').innerText(), '模型审核');
  assert.match(await page.locator('#welcome-description').innerText(), /打开后.*运行审核规则/);
  await page.locator('#demo-button').click();
  await page.locator('#review-controls').waitFor();
  await page.locator('#tools-close').click();
  await page.goto(url + '?tool=export');
  await page.locator('#revit-dialog[open]').waitFor();
  assert.match(await page.locator('#revit-optional').innerText(), /本地导出模型 ZIP/);
  await page.goto(url + '?tool=export&demo=1');
  await page.locator('#format-export-dialog[open]').waitFor();
  await page.locator('#format-revit').click();
  await page.locator('#revit-dialog[open]').waitFor();
  assert.equal(await page.locator('dialog[open]').count(), 1);
  await page.goto(url + '?tool=invalid&demo=1');
  await page.locator('#welcome').waitFor();
  await page.goto(url + '?tool=review&demo=1#modelId=invalid');
  await page.locator('#load-error').waitFor();
  assert(await page.locator('#welcome').isVisible(), 'An invalid cloud link must not fall back to the demo');
  await page.setViewportSize({ width: 390, height: 760 });
  await page.goto(url + '?tool=quantity&demo=1');
  await page.locator('#quantity-controls').waitFor();
  assert.equal(await page.locator('#flow-select').inputValue(), 'checking');
  await page.locator('#tools-close').click();
  await page.locator('[data-panel=tree][aria-controls]').click();
  await page.locator('#component-list .component-name').first().click();
  await page.locator('[data-panel=properties][aria-controls]').click();
  await page.locator('#properties .selected-heading').waitFor();
  await page.locator('[data-panel=canvas][aria-controls]').click();
  await page.locator('#flow-select').selectOption('viewing');
  await page.locator('#section-tool').click();
  await page.locator('#section-controls').waitFor();
  await page.locator('#tools-close').click();
  await page.locator('#flow-select').selectOption('export');
  await page.locator('#format-export-button').click();
  await page.locator('#format-export-dialog[open]').waitFor();
  await page.locator('#format-close').click();
  await page.locator('#flow-select').selectOption('viewing');
  await page.locator('#utility-toggle').click();
  await page.locator('#help-button').click();
  await page.locator('#help-dialog[open]').waitFor();
  await page.locator('#close-help').click();
  await page.locator('#language-toggle').click();
  assert.equal(await page.locator('[data-panel=canvas][aria-controls]').innerText(), '3D model');
  assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
  await page.screenshot({ path: 'test-results/workbench-mobile-3d.png' });
  await page.addInitScript(() => {
    if (window !== window.parent) return;
    window.bridgeEvents = [];
    window.addEventListener('message', event => {
      if (event.origin === location.origin && event.source === document.querySelector('iframe')?.contentWindow && event.data?.type?.startsWith('bv:project-qa:')) {
        window.bridgeEvents.push(event.data);
      }
    });
  });
  const requestDocument = () => page.evaluate(() => {
    const requestId = crypto.randomUUID();
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => { window.removeEventListener('message', receive); reject(new Error('No model Q&A response')); }, 4000);
      function receive(event) {
        if (event.origin === location.origin && event.source === document.querySelector('iframe').contentWindow &&
          event.data?.type === 'bv:project-qa:response' && event.data.requestId === requestId) {
          clearTimeout(timer); window.removeEventListener('message', receive); resolve(event.data);
        }
      }
      window.addEventListener('message', receive);
      document.querySelector('iframe').contentWindow.postMessage({ type:'bv:project-qa:request', requestId }, location.origin);
    });
  });
  await page.goto(new URL('/workbench', url).href);
  const frame = page.frameLocator('iframe');
  await frame.locator('#welcome').waitFor();
  assert.equal(await frame.locator('#brand-name').innerText(), 'Local model');
  assert.equal(await frame.locator('.brand-mark').isVisible(), false);
  assert.equal((await requestDocument()).document, null);
  await frame.locator('#demo-button').click();
  await frame.locator('#welcome').waitFor({ state: 'hidden' });
  await frame.locator('#fit-all:enabled').waitFor();
  assert.equal(await frame.locator('#brand-name').innerText(), await frame.locator('#model-label').innerText());
  await page.waitForFunction(() => window.bridgeEvents.some(e => e.type === 'bv:project-qa:changed'));
  assert(await page.evaluate(() => window.bridgeEvents.every(e => e.type === 'bv:project-qa:changed' ? Object.keys(e).length === 1 : e.document === null)));
  const demo = (await requestDocument()).document;
  assert.equal(demo.passages.find(p => p.fact.scope === 'category' && p.fact.category === '墙').fact.metrics.area.value, null);
  await frame.locator('#file-input').setInputFiles(path.resolve('tests/fixtures/ifc-small-mm.ifc'));
  await frame.locator('#model-label').filter({ hasText:'ifc-small-mm.ifc' }).waitFor();
  const next = (await requestDocument()).document;
  assert.notEqual(next.title, demo.title);
  const wall = next.passages.find(p => p.fact?.scope === 'category' && p.fact.category === 'IfcWall').fact;
  assert.equal(wall.components, 3);
  assert.equal(wall.ifcQuantities.find(item => item.name === 'Length').value, 2);
  const openReview = () => page.evaluate(() => document.querySelector('iframe').contentWindow.postMessage({type:'bv:open-review'}, location.origin));
  await openReview();
  const review = frame.locator('#review-controls');
  await review.waitFor();
  assert.equal(await review.locator('select').first().inputValue(),'delivery');
  assert.equal(await review.getByRole('link',{name:'历史审核报告'}).getAttribute('href'),'/reports');
  await review.getByRole('button',{name:'运行审核',exact:true}).click();
  const pdf = review.getByRole('button',{name:'下载 PDF 报告',exact:true});
  await pdf.click();
  await page.waitForFunction(() => document.querySelector('iframe').contentWindow.testPdfData?.totalElements===4);
  const payload = await page.evaluate(() => document.querySelector('iframe').contentWindow.testPdfData);
  assert.equal(payload.modelName,'ifc-small-mm.ifc');
  assert(payload.issues.some(i=>i.category==='EIR 交付属性' && i.elementId.includes('35')));
  const popupReady = page.waitForEvent('popup');
  await review.getByRole('button',{name:'预览审核报告',exact:true}).click();
  const popup = await popupReady; await popup.getByRole('heading',{name:'模型审核报告',exact:true}).waitFor();
  assert((await popup.locator('body').innerText()).includes('交付审核评分'));
  await popup.close();
  await openReview();
  assert(await review.isVisible()); assert(await pdf.isEnabled());
  await frame.locator('#tools-close').click();
  await frame.locator('#close-model').click();
  assert.equal((await requestDocument()).document, null);
  await page.goto(new URL('/models/11111111-1111-4111-8111-111111111111', url).href);
  await frame.locator('#demo-button').click();
  await frame.locator('#fit-all:enabled').waitFor();
  assert.equal((await requestDocument()).document.kind, 'model');
  await page.goto(new URL('/unrelated', url).href);
  await frame.locator('#demo-button').click();
  await frame.locator('#fit-all:enabled').waitFor();
  await openReview();
  await page.evaluate(() => document.querySelector('iframe').contentWindow.postMessage({type:'bv:project-qa:request', requestId:'disallowed'}, location.origin));
  await page.waitForTimeout(200);
  assert.deepEqual(await page.evaluate(() => window.bridgeEvents), []);
  assert(await review.isHidden());
  assert.deepEqual(errors, []);
  console.log('Workbench links, export handoff, mobile navigation, language switch and unique controls passed.');
} finally {
  await browser?.close();
  await new Promise(resolve => server.close(resolve));
}
