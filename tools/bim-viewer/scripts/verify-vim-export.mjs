import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFile, writeFile, mkdir } from 'node:fs/promises';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { createRequire } from 'node:module';

// Independent consumer-side checks: no writer constants, matrix helpers, or
// serializer are used to interpret the result. Optionally cross-read with the
// unmodified official vim-format npm package, supplied explicitly by the caller.
const utf8 = new TextDecoder('utf-8', { fatal: true });
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
function readBfast(bytes, label = 'VIM') {
  assert.ok(bytes.byteLength >= 32, `${label}: header size`);
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const u64 = at => {
    const value = Number(view.getBigUint64(at, true));
    assert.ok(Number.isSafeInteger(value), `${label}: safe integer at ${at}`);
    return value;
  };
  assert.equal(u64(0), 0xbfa5, `${label}: BFAST magic`);
  const start = u64(8), end = u64(16), count = u64(24);
  assert.ok(count >= 1 && count <= 1_000_000, `${label}: buffer count`);
  assert.ok(start >= 32 + count * 16 && start % 64 === 0 && start <= end && end <= bytes.length, `${label}: data bounds`);
  const ranges = [];
  let previous = start;
  for (let i = 0; i < count; i++) {
    const a = u64(32 + i * 16), b = u64(40 + i * 16);
    assert.ok(a % 64 === 0 && a >= previous && a <= b && b <= end, `${label}: range ${i}`);
    assert.ok(a - previous < 64, `${label}: range ${i} alignment padding`);
    ranges.push([a, b]); previous = b;
  }
  const names = utf8.decode(bytes.subarray(...ranges[0])).split('\0');
  if (names.at(-1) === '') names.pop();
  assert.equal(names.length, count - 1, `${label}: name count`);
  assert.equal(new Set(names).size, names.length, `${label}: unique names`);
  return new Map(names.map((name, i) => [name, bytes.subarray(...ranges[i + 1])]));
}
const requireBuffer = (map, name) => { const bytes = map.get(name); assert.ok(bytes, `Missing buffer ${name}`); return bytes; };
function numeric(bytes, type) {
  const constructors = { byte: Uint8Array, int: Int32Array, long: BigInt64Array, float: Float32Array, double: Float64Array, float32: Float32Array, int32: Int32Array, uint16: Uint16Array };
  const ctor = constructors[type]; assert.ok(ctor, `Unsupported column type ${type}`);
  assert.equal(bytes.length % ctor.BYTES_PER_ELEMENT, 0, `${type}: column byte alignment`);
  // Copy to avoid sharing mutable data with third-party readers.
  return new ctor(Uint8Array.from(bytes).buffer);
}
function transform(m, p) {
  return [p[0] * m[0] + p[1] * m[4] + p[2] * m[8] + m[12],
    p[0] * m[1] + p[1] * m[5] + p[2] * m[9] + m[13],
    p[0] * m[2] + p[1] * m[6] + p[2] * m[10] + m[14]];
}

export async function verifyVim(bytes, model, officialDirectory) {
  const top = readBfast(bytes);
  for (const name of ['header', 'assets', 'entities', 'strings', 'geometry']) requireBuffer(top, name);
  const header = Object.fromEntries(utf8.decode(top.get('header')).trim().split(/\r?\n/u).filter(Boolean).map(line => {
    const at = line.indexOf('='); assert.ok(at > 0); return [line.slice(0, at), line.slice(at + 1)];
  }));
  assert.equal(header.vim, '1.0.0');
  assert.match(header.schema, /^\d+\.\d+\.\d+$/u);
  assert.match(header.generator, /BRIGHT VISION/iu);
  const strings = utf8.decode(top.get('strings')).split('\0');
  if (strings.at(-1) === '') strings.pop();
  assert.equal(new Set(strings).size, strings.length, 'String pool is deduplicated');
  const entities = readBfast(top.get('entities'), 'entities');
  const tables = new Map();
  for (const [name, content] of entities) {
    const columns = new Map(); let rows;
    for (const [column, buffer] of readBfast(content, name)) {
      const type = column.split(':')[0];
      const values = numeric(buffer, type === 'index' || type === 'string' ? 'int' : type);
      if (rows === undefined) rows = values.length;
      assert.equal(values.length, rows, `${name}.${column}: equal row count`);
      if (type === 'float' || type === 'double') for (const value of values) assert.ok(Number.isFinite(value), `${name}.${column}: finite value`);
      if (type === 'string') for (const value of values) assert.ok(value === -1 || value >= 0 && value < strings.length, `${name}.${column}: string index`);
      columns.set(column, values);
    }
    tables.set(name, { rows: rows ?? 0, columns });
  }
  let relationValues = 0;
  for (const [table, { columns }] of tables) for (const [column, values] of columns) if (column.startsWith('index:')) {
    const target = column.split(':')[1], targetRows = tables.get(target)?.rows ?? 0;
    for (const value of values) { assert.ok(value === -1 || value >= 0 && value < targetRows, `${table}.${column}: target row ${value}/${targetRows}`); relationValues++; }
  }
  const geometry = readBfast(top.get('geometry'), 'geometry');
  const attr = (name, type) => numeric(requireBuffer(geometry, name), type);
  const positions = attr('g3d:vertex:position:0:float32:3', 'float32');
  const indices = attr('g3d:corner:index:0:int32:1', 'int32');
  const instances = attr('g3d:instance:mesh:0:int32:1', 'int32');
  const matrices = attr('g3d:instance:transform:0:float32:16', 'float32');
  const meshStarts = attr('g3d:mesh:submeshoffset:0:int32:1', 'int32');
  const subStarts = attr('g3d:submesh:indexoffset:0:int32:1', 'int32');
  const subMaterials = attr('g3d:submesh:material:0:int32:1', 'int32');
  const colors = attr('g3d:material:color:0:float32:4', 'float32');
  assert.equal(positions.length % 3, 0); assert.equal(indices.length % 3, 0);
  assert.equal(matrices.length, instances.length * 16); assert.equal(colors.length % 4, 0);
  assert.equal(subMaterials.length, subStarts.length);
  for (const x of positions) assert.ok(Number.isFinite(x));
  for (const x of matrices) assert.ok(Number.isFinite(x));
  for (const x of colors) assert.ok(Number.isFinite(x) && x >= 0 && x <= 1);
  for (const i of indices) assert.ok(i >= 0 && i < positions.length / 3, 'Triangle references existing vertex');
  for (const i of instances) assert.ok(i === -1 || i >= 0 && i < meshStarts.length, 'Instance references mesh');
  for (const i of subMaterials) assert.ok(i === -1 || i >= 0 && i < colors.length / 4, 'Submesh references material');
  for (let i = 0; i < meshStarts.length; i++) assert.ok(meshStarts[i] >= 0 && meshStarts[i] < subStarts.length && (i === 0 || meshStarts[i] > meshStarts[i - 1]));
  for (let i = 0; i < subStarts.length; i++) assert.ok(subStarts[i] >= 0 && subStarts[i] <= indices.length && subStarts[i] % 3 === 0 && (i === 0 || subStarts[i] >= subStarts[i - 1]));
  assert.equal(tables.get('Vim.Node')?.rows, instances.length, 'Node rows agree with geometry instances');
  assert.equal(tables.get('Vim.Material')?.rows, colors.length / 4, 'Material rows agree with geometry colors');
  const assets = readBfast(top.get('assets'), 'assets');
  const mapping = JSON.parse(utf8.decode(requireBuffer(assets, 'bright-vision/mapping.json')));
  const origin = JSON.parse(utf8.decode(requireBuffer(assets, 'bright-vision/source.json')));
  assert.equal(mapping.schema, 'BV.Vim.Mapping/1');
  const covered = mapping.elements.flatMap(e => e.componentIds);
  assert.deepEqual([...covered].sort(), model.components.map(c => c.id).sort(), 'All source scene IDs retained exactly once');
  assert.equal(mapping.instances.length, instances.length, 'All placed geometry has source mapping');
  const byId = new Map(model.components.map(component => [component.id, component]));
  const nodeElements = tables.get('Vim.Node').columns.get('index:Vim.Element:Element');
  // Verify source properties and raw-quantity values through actual entity
  // columns, separately from the provenance JSON that the writer provides.
  const paramColumns = tables.get('Vim.Parameter').columns;
  const descriptorColumns = tables.get('Vim.ParameterDescriptor').columns;
  const nativePart = value => {
    let result = '', escaped = false;
    for (const character of value) {
      if (escaped) { result += character; escaped = false; }
      else if (character === '\\') escaped = true;
      else if (character === '|') break;
      else result += character;
    }
    return result;
  };
  const paramsByElement = new Map();
  for (let row = 0; row < tables.get('Vim.Parameter').rows; row++) {
    const element = paramColumns.get('index:Vim.Element:Element')[row];
    const descriptor = paramColumns.get('index:Vim.ParameterDescriptor:ParameterDescriptor')[row];
    const name = strings[descriptorColumns.get('string:Name')[descriptor]];
    const group = strings[descriptorColumns.get('string:Group')[descriptor]];
    const value = nativePart(strings[paramColumns.get('string:Value')[row]]);
    if (!paramsByElement.has(element)) paramsByElement.set(element, []);
    paramsByElement.get(element).push({ group, name, value, descriptor });
  }
  let comparedProperties = 0, comparedQuantityMetrics = 0, comparedSourceIdentities = 0;
  for (const record of mapping.elements) {
    const parameters = paramsByElement.get(record.elementIndex) ?? [];
    const properties = new Set(parameters.map(parameter => {
      const separator = parameter.group.indexOf(' / ');
      const prefix = parameter.group.slice(0, separator).split(' [')[0];
      return JSON.stringify([prefix, parameter.group.slice(separator + 3), parameter.name, parameter.value]);
    }));
    const find = (group, name) => parameters.find(parameter => parameter.group === group && parameter.name === name);
    const sceneIds = find('BRIGHT VISION', 'BV.SceneComponentIds');
    assert.ok(sceneIds); assert.deepEqual(JSON.parse(sceneIds.value).sort(), [...record.componentIds].sort());
    for (const id of record.componentIds) {
      const component = byId.get(id);
      for (const [prefix, groups] of [['Instance', component.properties], ['Type', component.typeProperties], ['Family', component.familyProperties]]) {
        for (const [group, values] of Object.entries(groups)) for (const [name, value] of Object.entries(values)) {
          const expected = typeof value === 'string' ? value : JSON.stringify(value);
          assert.ok(properties.has(JSON.stringify([prefix, group, name, expected])), `Retained source property ${id}/${prefix}/${group}/${name}`);
          comparedProperties++;
        }
      }
      const identity = component.quantitySnapshot?.sourceElement;
      if (identity) for (const [name, value] of Object.entries(identity)) {
        assert.equal(find('BRIGHT VISION', `BV.Source.${name}`)?.value, value, `Source identity ${id}/${name}`);
        comparedSourceIdentities++;
      }
    }
    for (const metric of ['length', 'area', 'volume']) {
      const sourceMetrics = record.componentIds.map(id => byId.get(id).quantitySnapshot?.metrics[metric]);
      const nonMissing = sourceMetrics.filter(Boolean);
      if (nonMissing.length !== sourceMetrics.length) continue; // The writer must disclose incomplete sources; do not infer missing values here.
      const distinct = new Set(nonMissing.map(value => JSON.stringify([value.status, value.value])));
      const actual = find('BV Raw quantities', metric);
      const status = find('BV Raw quantities', `${metric}.status`);
      if (distinct.size === 1) {
        assert.equal(status?.value, sourceMetrics[0].status, `Raw quantity status ${record.elementIndex}/${metric}`);
        if (sourceMetrics[0].status === 'available') {
          assert.ok(actual); assert.equal(Number(actual.value), sourceMetrics[0].value, `Raw quantity value ${record.elementIndex}/${metric}`);
          const unitIndex = descriptorColumns.get('index:Vim.DisplayUnit:DisplayUnit')[actual.descriptor];
          const unitColumns = tables.get('Vim.DisplayUnit').columns;
          assert.equal(strings[unitColumns.get('string:Label')[unitIndex]], sourceMetrics[0].unit, 'Raw quantity unit retained');
        } else assert.equal(actual, undefined, 'Unavailable raw quantities are not silently zero-filled');
        comparedQuantityMetrics++;
      }
    }
  }
  const meta = geometry.get('meta'); assert.ok(meta && meta.length === 8, 'G3D binary metadata');
  assert.equal(meta[0], 0x63); assert.equal(meta[1], 0xd0); assert.equal(meta[4], 2, 'Z-up remains declared');
  const targetUnit = String.fromCharCode(meta[2], meta[3]).replaceAll('\0', '');
  const metreScale = { m: 1, mm: .001, cm: .01, ft: .3048, in: .0254 };
  assert.ok(metreScale[targetUnit], `Known VIM length unit ${targetUnit}`);
  assert.ok(metreScale[model.units?.length], 'Source unit known for geometry comparison');
  const sourceScale = metreScale[model.units.length];
  let placedTriangles = 0, comparedVertices = 0, maxCoordinateErrorMetres = 0;
  for (const record of mapping.instances) {
    const component = byId.get(record.componentId); assert.ok(component, 'Mapped source component exists');
    assert.ok(component.nodeIds.includes(record.nodeId), 'Mapped node belongs to source component');
    const sourceNode = model.nodes[record.nodeId], sourceGeometry = model.geometries[sourceNode.geometryId];
    const instance = record.nodeIndex, mesh = instances[instance];
    assert.equal(mesh, record.meshIndex); assert.equal(nodeElements[instance], record.elementIndex);
    const firstSub = meshStarts[mesh], afterSub = meshStarts[mesh + 1] ?? subStarts.length;
    const firstIndex = subStarts[firstSub], afterIndex = subStarts[afterSub] ?? indices.length;
    assert.equal(afterIndex - firstIndex, sourceGeometry.indices.length, 'Each placement retains triangle count');
    const matrix = matrices.subarray(instance * 16, instance * 16 + 16);
    for (let corner = 0; corner < sourceGeometry.indices.length; corner += 3) {
      const expected = [0, 1, 2].map(offset => {
        const index = sourceGeometry.indices[corner + offset];
        const local = Array.from(sourceGeometry.positions.subarray(index * 3, index * 3 + 3));
        return transform(component.matrix, transform(sourceNode.matrix, local)).map(value => value * sourceScale);
      });
      const actual = [0, 1, 2].map(offset => {
        const index = indices[firstIndex + corner + offset];
        return transform(matrix, Array.from(positions.subarray(index * 3, index * 3 + 3))).map(value => value * metreScale[targetUnit]);
      });
      const available = new Set([0, 1, 2]);
      for (const point of expected) {
        let best = -1, distance = Infinity;
        for (const index of available) {
          const delta = Math.max(...point.map((value, axis) => Math.abs(value - actual[index][axis])));
          if (delta < distance) { distance = delta; best = index; }
        }
        available.delete(best);
        maxCoordinateErrorMetres = Math.max(maxCoordinateErrorMetres, distance);
        const tolerance = 0.00002 + Math.max(...point.map(Math.abs)) * 0.0000003;
        assert.ok(distance <= tolerance, `World-coordinate mismatch ${record.componentId}/${record.nodeId}: ${distance}m > ${tolerance}m`);
        comparedVertices++;
      }
      placedTriangles++;
    }
  }
  const expectedPlacements = model.components.reduce((sum, component) => sum + component.nodeIds.filter(id => model.nodes[id] && model.geometries[model.nodes[id].geometryId]).length, 0);
  assert.equal(instances.length, expectedPlacements, 'No placed source mesh omitted or duplicated');
  const result = { format: header.vim, schema: header.schema, generator: header.generator, targetUnit,
    sourceComponents: model.components.length, mappedElements: mapping.elements.length, nodes: instances.length,
    meshes: meshStarts.length, storedTriangles: indices.length / 3, placedTriangles, comparedVertices,
    maxCoordinateErrorMetres, relationValues, comparedProperties, comparedQuantityMetrics, comparedSourceIdentities,
    tableRows: Object.fromEntries([...tables].map(([name, table]) => [name, table.rows])),
    preservedSourceMetadata: !!origin, officialReader: { result: 'NOT_REQUESTED' } };
  if (officialDirectory) {
    const root = path.resolve(officialDirectory), require = createRequire(import.meta.url);
    const { BFast } = require(path.join(root, 'dist/bfast.js'));
    const { G3d } = require(path.join(root, 'dist/g3d/g3d.js'));
    const { VimDocument } = require(path.join(root, 'dist/objectModel.js'));
    const official = new BFast({ buffer: Uint8Array.from(bytes).buffer });
    const officialGeometry = await G3d.createFromBfast(await official.getBfast('geometry'));
    assert.equal(officialGeometry.getInstanceCount(), instances.length);
    assert.equal(officialGeometry.getMeshCount(), meshStarts.length);
    assert.equal(officialGeometry.getIndexCount(), indices.length);
    const document = await VimDocument.createFromBfast(official);
    assert.ok(document?.element, 'Official reader creates element table');
    assert.equal(await document.element.getCount(), tables.get('Vim.Element').rows);
    const officialNames = await document.element.getAllName();
    assert.ok(officialNames && officialNames.length === tables.get('Vim.Element').rows);
    for (const row of mapping.elements) for (const id of row.componentIds) assert.ok(officialNames[row.elementIndex], `Official reader sees mapped element ${id}`);
    const officialParams = await document.parameter?.getAll();
    assert.equal(officialParams?.length ?? 0, tables.get('Vim.Parameter')?.rows ?? 0);
    result.officialReader = { result: 'PASS', package: JSON.parse(await readFile(path.join(root, 'package.json'), 'utf8')).version,
      geometryRead: true, elementRows: officialNames.length, parameterRows: officialParams?.length ?? 0,
      bfastReaderSha256: sha256(await readFile(path.join(root, 'dist/bfast.js'))),
      g3dReaderSha256: sha256(await readFile(path.join(root, 'dist/g3d/g3d.js'))) };
  }
  return result;
}

async function main() {
  const args = process.argv.slice(2), options = {};
  for (let i = 0; i < args.length; i += 2) {
    assert.ok(['--input', '--output', '--official-reader', '--source-unit'].includes(args[i]) && args[i + 1], `Invalid option ${args[i]}`);
    options[args[i].slice(2)] = args[i + 1];
  }
  assert.ok(options.input && options.output, 'Usage: node --experimental-strip-types scripts/verify-vim-export.mjs --input MODEL.zip --output NEW.vim [--official-reader DIR]');
  const input = path.resolve(options.input), output = path.resolve(options.output);
  assert.notEqual(input.toLowerCase(), output.toLowerCase()); assert.match(output, /\.vim$/iu);
  const inputBytes = await readFile(input);
  const { parseModelZip } = await import('../src/import/parse.ts');
  const { exportVim } = await import('../src/export-vim.ts');
  const model = await parseModelZip(inputBytes, path.basename(input));
  if (options['source-unit']) { assert.ok(['m', 'mm', 'ft'].includes(options['source-unit'])); model.units = { length: options['source-unit'], source: 'Explicit verification CLI override' }; }
  const startedAt = new Date().toISOString();
  const exported = exportVim(model);
  const verification = await verifyVim(exported.bytes, model, options['official-reader']);
  const report = { result: 'PASS', startedAt, finishedAt: new Date().toISOString(), input, output, inputBytes: inputBytes.length,
    inputSha256: sha256(inputBytes), outputBytes: exported.bytes.length, outputSha256: sha256(exported.bytes),
    exportWarnings: exported.warnings, exportStats: exported.stats, verification,
    scope: 'Independent local file structure, source geometry/identity, and optional official reader verification; no VIM Flex runtime acceptance' };
  await mkdir(path.dirname(output), { recursive: true });
  await writeFile(output, exported.bytes, { flag: 'wx' });
  await writeFile(`${output}.verification.json`, JSON.stringify(report, null, 2) + '\n', { flag: 'wx' });
  console.log(JSON.stringify({ result: report.result, output, bytes: report.outputBytes, sourceComponents: verification.sourceComponents,
    nodes: verification.nodes, placedTriangles: verification.placedTriangles, maxCoordinateErrorMetres: verification.maxCoordinateErrorMetres,
    officialReader: verification.officialReader.result, warnings: report.exportWarnings }, null, 2));
}
if (process.argv[1] && import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href) await main();
