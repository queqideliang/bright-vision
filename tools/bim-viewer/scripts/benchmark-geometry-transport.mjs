// Real-file import comparison using the production parser. This is not a GPU/first-frame benchmark.
import fs from 'node:fs/promises';
import path from 'node:path';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { performance } from 'node:perf_hooks';
import { parseModelZip, MODEL_LIMITS } from '../src/import/parse.ts';

const [legacyPath, binaryPath, reportPath, repeats = '3'] = process.argv.slice(2);
if (!reportPath) throw new Error('Usage: node benchmark-geometry-transport.mjs legacy.zip binary.zip report.json [repeats]');
const paths = { legacy: path.resolve(legacyPath), binary: path.resolve(binaryPath) };
async function run(kind) {
  const file = await fs.open(paths[kind], 'r');
  try {
    const stat = await file.stat(); let reads = 0, readBytes = 0;
    const source = { size: stat.size, slice(start, end) { return { async arrayBuffer() {
      const data = new Uint8Array(end - start);
      assert.equal((await file.read(data, 0, data.length, start)).bytesRead, data.length);
      reads++; readBytes += data.length; return data.buffer;
    } }; } };
    const phases = [], started = performance.now();
    const model = await parseModelZip(source, 'same-source.zip', p => phases.push({ ...p, ms: performance.now() - started }),
      { ...MODEL_LIMITS, memoryBytes: 16 * 1024 ** 3, heapBytes: 3 * 1024 ** 3 });
    const ms = performance.now() - started;
    assert.equal((await file.stat()).mtimeMs, stat.mtimeMs);
    return { model, result: { kind, ms, reads, readBytes, phases, stats: model.stats } };
  } finally { await file.close(); }
}
function fingerprint(model) {
  const hash = createHash('sha256');
  for (const id of Object.keys(model.geometries).sort()) {
    hash.update(id + '\0');
    for (const key of ['positions', 'indices', 'normals', 'uv']) {
      const values = model.geometries[id][key];
      hash.update(key + ':' + (values?.length ?? 0) + '\0');
      if (values) hash.update(new Uint8Array(values.buffer, values.byteOffset, values.byteLength));
    }
  }
  const normalized = {};
  for (const key of ['components', 'nodes', 'materials', 'levels', 'units', 'metadata', 'stats', 'warnings']) normalized[key] = model[key];
  if (model.source) {
    const source = { ...model.source };
    delete source.geometryEncoding; delete source.geometryTransportConversion;
    normalized.source = source;
  }
  hash.update(JSON.stringify(normalized));
  for (const key of Object.keys(model.textures).sort()) hash.update(key).update(model.textures[key].bytes);
  return hash.digest('hex');
}
const runs = [], fingerprints = {};
for (let repeat = 0; repeat < Number(repeats); repeat++) {
  for (const kind of repeat % 2 ? ['binary', 'legacy'] : ['legacy', 'binary']) {
    const { model, result } = await run(kind);
    fingerprints[kind] = fingerprint(model);
    if (fingerprints.legacy && fingerprints.binary) assert.equal(fingerprints.legacy, fingerprints.binary,
      'Geometry bit patterns, IDs, nodes, components, materials, properties, units, metadata or textures changed');
    runs.push({ repeat, ...result });
    console.log(JSON.stringify({ repeat, kind, ms: result.ms, fingerprint: fingerprints[kind], stats: result.stats }));
  }
}
const median = kind => runs.filter(r => r.kind === kind).map(r => r.ms).sort((a, b) => a - b)[Math.floor(Number(repeats) / 2)];
const report = { result: 'PASS', createdAt: new Date().toISOString(), node: process.version, paths,
  equality: 'All geometry Float32/index bits and IDs, components/properties, nodes/matrices, materials, floors, units, metadata, textures, warnings and source (excluding transport fields) match',
  fingerprints, medianMs: { legacy: median('legacy'), binary: median('binary') }, ratio: median('legacy') / median('binary'), runs,
  limits: ['Production parser in Node, not Electron GPU or time to visible/interactive frame.', 'Alternating runs with OS cache uncontrolled; not a cold-disk benchmark.',
    'Conversion preserves legacy JSON decoded doubles; exporter-pre-JSON negative zero cannot be recovered.', 'Source manifest provenance is retained but transport declaration/conversion metadata intentionally differ.'] };
await fs.writeFile(reportPath, JSON.stringify(report, null, 2) + '\n', { flag: 'wx' });
console.log(JSON.stringify({ result: report.result, medianMs: report.medianMs, ratio: report.ratio, reportPath }));
