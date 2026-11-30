import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import { createHash } from 'node:crypto';
import path from 'node:path';
import { chromium } from 'playwright';
import { strToU8, unzipSync, zipSync } from 'fflate';

// A focused integration regression: real Worker handoff + renderer callbacks + initial tree result.
// It measures small fixtures only; these numbers are not a production-model speed benchmark.
const require = createRequire(import.meta.url);
const { resolveAssetPath, responseHeaders } = require('../electron/static-assets.cjs');
const root = path.resolve('dist');
const output = path.resolve(process.env.BIM_TIMING_TEST_OUTPUT || 'test-results/open-timing');
await mkdir(output, { recursive: true });
const server = createServer(async (req, res) => {
  const file = resolveAssetPath(root, new URL(req.url, 'http://localhost').pathname);
  if (!file) { res.writeHead(404).end(); return; }
  try { res.writeHead(200, responseHeaders(file)).end(await readFile(file)); }
  catch { res.writeHead(404).end(); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const url = `http://127.0.0.1:${server.address().port}/`;
const report = { result: 'RUNNING', scope: 'headless browser integration with small fixtures; not speed evidence', cases: [], sources: [], errors: [], outsideRequests: [] };

function fixture(indexed) {
  const tables = values => Object.fromEntries(values.map((value, index) => [String(index), value]));
  const files = {
    'manifest.json': { lengthUnit: 'm', ...(indexed ? { parameterEncoding: 'bv-parameters-v1' } : {}) },
    'components/components00001.json': [{ Id: 'wall', name: '计时测试墙', BuildInCategory: '墙', Nodes: ['n'], Property: 'p' }],
    'nodes/n00001.json': { n: { geometry: 'g', material: 'm' } },
    'geometries/g00001.json': { g: { type: 'MESH', positions: [-1, 0, 0, 1, 0, 0, 0, 0, 2], indices: [0, 1, 2] } },
    'materials/m00001.json': { m: { color: [80, 140, 210] } },
    'properties/p00001.json': { p: indexed ? { rows: [0, 1, 0, 0] } : { '参数': { '长度': '42 m' } } },
  };
  if (indexed) Object.assign(files, {
    'parameterDictionary/names00001.json': tables(['长度']),
    'parameterDictionary/groups00001.json': tables(['PG_GEOMETRY']),
    'parameterDictionary/units00001.json': tables(['DUT_METERS']),
    'parameterDictionary/strings00001.json': tables(['42 m', 'length-identity']),
    'parameterDictionary/numbers00001.json': tables([42]),
    'parameterDictionary/definitions00001.json': tables([[0, 0, 0, 0, 2, 1]]),
  });
  return zipSync(Object.fromEntries(Object.entries(files).map(([key, value]) => [key, strToU8(JSON.stringify(value))])));
}

async function loaded(page, name, count = 1, value = '42 m') {
  const previousId = report.cases.at(-1)?.timing.loadId ?? -1;
  await page.waitForFunction(previousId => {
    const raw = document.querySelector('#viewport')?.dataset.loadTimings;
    if (!raw) return false;
    const timing = JSON.parse(raw);
    return timing.version === 2 && timing.loadId > previousId && Number.isFinite(timing.fullyInteractive) && Number.isFinite(timing.firstModelDraw);
  }, previousId, { timeout: 30000 });
  const timing = await page.locator('#viewport').getAttribute('data-load-timings').then(JSON.parse);
  assert.equal(await page.locator('#component-count').textContent(), String(count));
  assert(timing.firstModelDraw >= timing.milestones.modelReceived);
  assert(timing.fullyInteractive >= timing.milestones.presentationUiReady);
  assert(timing.fullyInteractive >= timing.milestones.initialTreeReady);
  assert(timing.firstModelDraw >= timing.presentationFirstModelDraw);
  assert(timing.fullyInteractive >= timing.presentationFullyInteractive);
  assert.equal(timing.workerSegments.length, 1);
  const segment = timing.workerSegments[0];
  assert(segment.received >= segment.dispatched);
  assert(segment.timings.worker.elapsedMilliseconds <= segment.received - segment.dispatched + 2);
  for (const phases of [segment.timings.worker, segment.timings.parse]) {
    assert(Math.abs(Object.values(phases.phaseMilliseconds).reduce((sum, value) => sum + value, 0) - phases.elapsedMilliseconds) < 0.01);
    assert(phases.operationMilliseconds.archiveRead >= 0);
    assert(phases.counters.archiveReadCalls > 0);
  }
  assert(segment.timings.parse.operationMilliseconds.archiveCrc >= 0);
  assert(segment.timings.parse.operationMilliseconds.archiveInflate >= 0);
  assert(segment.timings.parse.operationMilliseconds.jsonRecordProcessing >= 0);
  await page.locator('.component-name').first().click();
  assert((await page.locator('.property-groups').textContent()).includes(value));
  const unchanged = JSON.parse(await page.locator('#viewport').getAttribute('data-load-timings'));
  assert.equal(unchanged.fullyInteractive, timing.fullyInteractive);
  report.cases.push({ name, timing });
  return timing;
}

async function verifyPropertyGroups(page, expected) {
  const actual = await page.locator('.property-groups').evaluate(root => Object.fromEntries(
    [...root.querySelectorAll('.property-group')].map(group => [
      group.querySelector('summary span').textContent,
      Object.fromEntries([...group.querySelectorAll('dl dt')].map(term => [term.textContent, term.nextElementSibling.textContent])),
    ])));
  const display = Object.fromEntries(Object.entries(expected).map(([group, values]) => [group,
    Object.fromEntries(Object.entries(values).map(([key, value]) => [key, value === null ? '未提供' : String(value)])),
  ]));
  assert.deepEqual(actual, display, 'Every displayed parameter name/value must match the C# fixture, including raw-value name mapping.');
}

let browser;
try {
  browser = await chromium.launch({ executablePath: process.env.BIM_TEST_BROWSER || 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe', headless: true, args: ['--enable-unsafe-swiftshader'] });
  const context = await browser.newContext();
  await context.route('**/*', route => {
    if (!route.request().url().startsWith(url) && !route.request().url().startsWith('blob:')) { report.outsideRequests.push(route.request().url()); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage();
  page.on('pageerror', error => report.errors.push(error.message));
  await page.goto(url);
  await page.locator('#welcome').waitFor({ state: 'visible' });
  for (const indexed of [false, true]) {
    await page.locator('#file-input').setInputFiles({ name: indexed ? 'indexed.zip' : 'legacy.zip', mimeType: 'application/zip', buffer: Buffer.from(fixture(indexed)) });
    await loaded(page, indexed ? 'indexed' : 'legacy');
  }
  const bundle = zipSync({ 'A.zip': fixture(true), 'B.zip': fixture(false) });
  await page.locator('#file-input').setInputFiles({ name: 'bundle.zip', mimeType: 'application/zip', buffer: Buffer.from(bundle) });
  await page.locator('#archive-dialog').waitFor({ state: 'visible' });
  await page.locator('#archive-select').selectOption('0');
  await page.locator('#archive-form button').click();
  const bundleTiming = await loaded(page, 'nested-indexed');
  assert(bundleTiming.choiceWaitMilliseconds > 0);
  assert(bundleTiming.workerSegments[0].timings.worker.phaseMilliseconds.awaitingChoice > 0);
  assert(bundleTiming.workerSegments[0].timings.worker.phaseMilliseconds.nestedArchiveExtraction >= 0);
  if (process.env.BIM_CSHARP_FIXTURE_DIR) {
    const fixtureDir = path.resolve(process.env.BIM_CSHARP_FIXTURE_DIR);
    const expected = JSON.parse(await readFile(path.join(fixtureDir, 'fixture-expected.json'), 'utf8'));
    for (const filename of ['indexed-fixture.zip', 'legacy-fixture.zip']) {
      const buffer = await readFile(path.join(fixtureDir, filename));
      report.sources.push({ file: path.join(fixtureDir, filename), sha256: createHash('sha256').update(buffer).digest('hex'), changed: false });
      await page.locator('#file-input').setInputFiles({ name: filename, mimeType: 'application/zip', buffer });
      await loaded(page, `csharp-${filename}`, 3, '9007199254740995');
      await verifyPropertyGroups(page, expected['p-0']);
    }
    // The original C# fixture has empty type/family references. Test those UI paths
    // by referencing existing C# property rows; preserve all non-component ZIP entries.
    const entries = unzipSync(await readFile(path.join(fixtureDir, 'indexed-fixture.zip')));
    const componentName = Object.keys(entries).find(name => name.startsWith('components/'));
    const components = JSON.parse(new TextDecoder().decode(entries[componentName]));
    components[0].SymbolProperty = 'p-1'; components[0].FamilyProperty = 'p-2';
    entries[componentName] = strToU8(JSON.stringify(components));
    const scopeFixture = Buffer.from(zipSync(entries));
    await writeFile(path.join(output, 'csharp-scope-references.zip'), scopeFixture);
    report.sources.push({ file: 'csharp-scope-references.zip', sha256: createHash('sha256').update(scopeFixture).digest('hex'), changed: 'Only first component SymbolProperty=p-1/FamilyProperty=p-2; property/dictionary/geometry bytes retained from C# ZIP' });
    await page.locator('#file-input').setInputFiles({ name: 'csharp-scope-references.zip', mimeType: 'application/zip', buffer: scopeFixture });
    await loaded(page, 'csharp-rows-with-test-scope-references', 3, '9007199254740995');
    await verifyPropertyGroups(page, expected['p-0']);
    await page.getByRole('tab', { name: '类型', exact: true }).click();
    await verifyPropertyGroups(page, expected['p-1']);
    await page.getByRole('tab', { name: '族', exact: true }).click();
    await verifyPropertyGroups(page, expected['p-2']);
    await page.getByRole('tab', { name: '实例', exact: true }).click();
    await verifyPropertyGroups(page, expected['p-0']);
  }
  assert.deepEqual(report.errors, []); assert.deepEqual(report.outsideRequests, []);
  report.result = 'PASS';
} catch (error) {
  report.result = 'FAIL'; report.error = error.stack ?? String(error); process.exitCode = 1;
} finally {
  await writeFile(path.join(output, 'report.json'), JSON.stringify(report, null, 2));
  await browser?.close(); server.close();
  console.log(JSON.stringify({ result: report.result, cases: report.cases.length, output, error: report.error }));
}
