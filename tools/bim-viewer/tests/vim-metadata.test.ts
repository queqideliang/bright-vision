import assert from 'node:assert/strict';
import test from 'node:test';
import { strToU8, zipSync } from 'fflate';
import { MODEL_LIMITS, parseModelZip } from '../src/import/parse.ts';

type Files = Record<string, unknown>;
function fixture(extra: Files = {}, componentId = 'wall'): Files {
  return {
    'components/components-0.json': [{ Id: componentId, name: '墙', Nodes: ['n'] }],
    'nodes/nodes-0.json': { n: { geometry: 'g', material: 'm' } },
    'geometries/geometries-0.json': { g: { type: 'MESH', positions: [0, 0, 0, 1, 0, 0, 0, 1, 0], indices: [0, 1, 2] } },
    'materials/materials-0.json': { m: { color: [1, 0, 0] } },
    'LevelInfo.json': {},
    ...extra,
  };
}
function archive(files: Files): Uint8Array {
  return zipSync(Object.fromEntries(Object.entries(files).map(([name, value]) => [name, value instanceof Uint8Array ? value : strToU8(JSON.stringify(value))])));
}
const plain = (value: unknown): unknown => JSON.parse(JSON.stringify(value));

test('the original package scope, coordinate contract, export options and unknown extensions survive parsing', async () => {
  const source = {
    schema: 'Bright.Vision.Model/1', exporterVersion: '1.12.0', sourceDocument: '建筑模型', documentScope: 'document-a',
    viewUniqueId: 'view-3d', viewName: '审核视图', scope: 'visible-selected-3d-view',
    lengthUnit: 'm', coordinates: 'Revit internal axes; metres; node local-anchor transforms', matrixLayout: 'column-major',
    linkedModels: true, independentExporter: true,
    exportOptions: { geometry: true, systems: true, selected2DDwg: false },
    exportContent: { systemGroups: 2, spaceGroups: 0 },
    quantitySnapshot: { schemaVersion: 1, source: 'revit-parameters', scope: 'exported-components', units: 'SI' },
    futureExtension: { revision: 3, labels: ['甲', null, false] },
  };
  const model = await parseModelZip(archive(fixture({ 'manifest.json': source })), 'model.zip');
  assert.deepEqual(plain(model.source), source);
  assert.equal(model.source?.scope, 'visible-selected-3d-view');
  assert.equal(model.units?.length, 'm');
  assert.deepEqual(model.warnings, []);
});

test('all known BV metadata documents retain their original relationships as inert data', async () => {
  const documents = {
    'metadata/systems.json': { schema: 'BV.Systems/1', systems: [{ id: 'system-a', componentIds: ['wall'], documentScope: 'doc-a' }] },
    'metadata/spaces.json': { schema: 'BV.Spaces/1', spaces: [{ sourceUniqueId: 'room-a', componentIds: ['wall'] }] },
    'metadata/disciplines.json': { schema: 'BV.Disciplines/1', disciplines: [{ name: '建筑', componentIds: ['wall'] }] },
    'metadata/grids.json': { schema: 'BV.Grids/1', unit: 'm', grids: [{ points: [[0, 0, 0], [3, 0, 0]] }] },
    'metadata/drawings.json': { schema: 'BV.Drawings/1', views: [{ name: '一层平面', format: 'DWG' }], files: 1 },
  };
  const model = await parseModelZip(archive(fixture({ ...documents, 'metadata/custom.json': { ignored: true } })), 'model.zip');
  assert.deepEqual(plain(model.metadata), documents);
  assert.equal(model.metadata?.['metadata/custom.json'], undefined);
  assert.deepEqual(model.warnings, []);
});

test('selected model directories never borrow provenance or sidecars from another model', async () => {
  const prefixed = (prefix: string, files: Files): Files => Object.fromEntries(Object.entries(files).map(([name, value]) => [prefix + name, value]));
  const data = archive({
    ...prefixed('a/', fixture({ 'manifest.json': { sourceDocument: 'A' }, 'metadata/systems.json': { owner: 'A' } }, 'a')),
    ...prefixed('b/', fixture({ 'manifest.json': { sourceDocument: 'B' }, 'metadata/systems.json': { owner: 'B' } }, 'b')),
  });
  const model = await parseModelZip(data, 'bundle.zip', undefined, MODEL_LIMITS, 'b/');
  assert.equal(model.source?.sourceDocument, 'B');
  assert.equal(model.metadata?.['metadata/systems.json'].owner, 'B');
  assert.deepEqual(model.components.map(c => c.id), ['b']);
});

test('legacy model packages have no invented source scope or sidecar data', async () => {
  const model = await parseModelZip(archive(fixture()), 'legacy.zip');
  assert.equal(model.source, undefined);
  assert.equal(model.metadata, undefined);
  assert.equal(model.units, undefined);
  assert.deepEqual(model.stats, { components: 1, nodes: 1, geometries: 1, triangles: 1 });
});

test('prototype-like metadata fields remain inert and markup is preserved as text', async () => {
  const source = strToU8('{"schema":"Bright.Vision.Model/1","__proto__":{"polluted":true}}');
  const sidecar = strToU8('{"constructor":{"prototype":{"polluted":true}},"__proto__":{"name":"<img src=x onerror=alert(1)>"}}');
  const model = await parseModelZip(archive(fixture({ 'manifest.json': source, 'metadata/systems.json': sidecar })), 'inert.zip');
  assert.equal(Object.getPrototypeOf(model.source!), null);
  assert.equal(Object.getPrototypeOf(model.source!.__proto__), null);
  const systems = model.metadata!['metadata/systems.json'];
  assert.equal(Object.getPrototypeOf(systems), null);
  assert.equal((systems.__proto__ as Record<string, unknown>).name, '<img src=x onerror=alert(1)>');
  assert.equal(({} as Record<string, unknown>).polluted, undefined);
});

test('malformed typed provenance fields are omitted explicitly rather than coerced or truncated', async () => {
  const model = await parseModelZip(archive(fixture({ 'manifest.json': {
    scope: ['whole-document'], documentScope: 'x'.repeat(4097), linkedModels: 'true',
    exportOptions: { systems: 'yes' }, exportContent: { spaces: -1 }, quantitySnapshot: [], futureFlag: true,
  } })), 'invalid-source.zip');
  assert.deepEqual(plain(model.source), { futureFlag: true });
  assert.equal(model.warnings.length, 6);
  assert(model.warnings.every(w => w.includes('未作为导出来源保留')));
  await assert.rejects(parseModelZip(archive(fixture({ 'manifest.json': strToU8('{"scope":null,"scope":"whole-document"}') })), 'duplicate.zip'), /来源字段重复/u);
});

test('optional metadata failures never leave partial provenance or hide the loss', async () => {
  for (const invalid of ['{"schema":"BV.Systems/1","systems":[', '{"systems":[],"systems":[1]}', '{"systems":[1e999]}']) {
    const model = await parseModelZip(archive(fixture({ 'metadata/systems.json': strToU8(invalid) })), 'bad-metadata.zip');
    assert.equal(model.metadata, undefined);
    assert.equal(model.stats.triangles, 1);
    assert.equal(model.warnings.length, 1);
    assert.match(model.warnings[0], /附加元数据未保留.*metadata\/systems\.json/u);
  }
});

test('metadata total budget is enforced before inflating the next optional document', async () => {
  const systems = { schema: 'BV.Systems/1', systems: [] };
  const size = strToU8(JSON.stringify(systems)).length;
  const model = await parseModelZip(archive(fixture({
    'metadata/systems.json': systems,
    'metadata/spaces.json': strToU8('malformed optional JSON must not be inflated or parsed'),
  })), 'bounded.zip', undefined, { ...MODEL_LIMITS, metadataBytes: size });
  assert.deepEqual(plain(model.metadata), { 'metadata/systems.json': systems });
  assert.equal(model.warnings.length, 1);
  assert.match(model.warnings[0], /spaces\.json.*总量限制/u);
});

test('an oversized source manifest is rejected before provenance parsing', async () => {
  const manifest = strToU8(' '.repeat(1024 * 1024 + 1));
  await assert.rejects(parseModelZip(archive(fixture({ 'manifest.json': manifest })), 'large-manifest.zip'), /manifest\.json.*1 MiB/u);
});
