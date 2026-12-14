import { createReadStream } from 'node:fs';
import { open, stat, mkdtemp, rm, link } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { createDeflateRaw, crc32 } from 'node:zlib';
import { Transform, Writable } from 'node:stream';
import { pipeline } from 'node:stream/promises';
import { getHeapStatistics } from 'node:v8';
import os from 'node:os';
import path from 'node:path';
import { parseModelZip } from '../src/import/parse.ts';
import { resolveModelCapacity, ResourceCapacityError } from '../src/import/capacity.ts';
import { exportGlbParts, estimateGlbPartsBuffers } from '../src/export/glb.ts';
import { createScvDataBuilder, createScvPackageMetadata, SCV_EXPORT_DEFAULT_MAX_BYTES } from '../src/export/scv.ts';

// 0xffffffff is a ZIP64 sentinel, not an ordinary ZIP32 entry length.
export const SCV_ZIP32_ENTRY_MAX_BYTES = 0xfffffffe;
const MiB = 1024 ** 2, ZIP32 = SCV_ZIP32_ENTRY_MAX_BYTES, SCV_MAX = ZIP32;
function limit(value, maximum, name) {
  if (!Number.isSafeInteger(value) || value < 1 || value > maximum) throw new Error(`Invalid ${name}; maximum ${maximum} bytes.`);
  return value;
}
export function resolveConversionLimits(memoryBytes, hardware = {}) {
  limit(memoryBytes, 1024 ** 4, 'memoryBytes');
  return resolveModelCapacity({ profile: 'custom', memoryMiB: memoryBytes / MiB }, {
    totalMemoryBytes: os.totalmem(), availableMemoryBytes: os.freemem(), heapLimitBytes: getHeapStatistics().heap_size_limit, ...hardware,
  }).limits;
}
async function writeAll(file, bytes) {
  let offset = 0;
  while (offset < bytes.length) { const result = await file.write(bytes, offset, bytes.length - offset); if (!result.bytesWritten) throw new Error('Output write made no progress.'); offset += result.bytesWritten; }
}
function checkAbort(signal) { if (signal?.aborted) throw signal.reason ?? new Error('SCV conversion cancelled.'); }
function memoryGuard(budget, where, additionalBytes = 0) {
  const usage = process.memoryUsage(), measured = usage.heapUsed + usage.external;
  if (measured + additionalBytes > budget) throw new ResourceCapacityError('Node heap + external memory plus pending allocation', measured + additionalBytes, budget, where);
  return { heapUsed: usage.heapUsed, external: usage.external, rss: usage.rss };
}

// Pack thousands of small GLB parts/JSON rows into bounded chunks. Larger
// borrowed buffers (e.g. texture or index data) are sliced without copying.
function* chunks(parts, limitBytes, signal, onBytes) {
  let buffer, offset = 0, total = 0;
  for (const part of parts) {
    checkAbort(signal);
    const string = typeof part === 'string';
    const length = string ? Buffer.byteLength(part) : part.byteLength;
    total += length;
    if (total > limitBytes) throw new Error(`SCV raw JSON entry exceeds ${limitBytes} bytes (requested total ${total}); split the model into explicit packages.`);
    onBytes?.(total);
    if (offset && offset + length > MiB) { yield buffer.subarray(0, offset); buffer = undefined; offset = 0; }
    if (length >= MiB) {
      const bytes = string ? Buffer.from(part) : part;
      for (let i = 0; i < length; i += MiB) yield bytes.subarray(i, i + MiB);
    } else {
      buffer ??= Buffer.allocUnsafe(MiB);
      if (string) {
        if (buffer.write(part, offset, length, 'utf8') !== length) throw new Error('SCV UTF-8 encoding length mismatch.');
      } else buffer.set(part, offset);
      offset += length;
    }
  }
  if (offset) yield buffer.subarray(0, offset);
}

function prepareGeometry(model, maxGlbBytes, signal, memoryBytes, onProgress) {
  checkAbort(signal);
  let checks = 0, pending = 0, lastReport = 0;
  const allocationGuard = (bytes, phase) => {
    checkAbort(signal); pending += bytes;
    // 64 MiB headroom covers transient objects between checks; all large allocations check first.
    if (++checks % 128 === 0 || pending >= 16 * MiB || bytes >= MiB || phase.startsWith('GLB component metadata') || phase.startsWith('GLB node metadata')) {
      const observedMemory = memoryGuard(memoryBytes, phase, bytes + 64 * MiB); pending = 0;
      if (Date.now() - lastReport >= 10000) { lastReport = Date.now(); onProgress?.({ phase, observedMemory }); }
    }
  };
  return exportGlbParts(model, { coordinateSystem: 'source', includeProperties: false, maxBytes: maxGlbBytes, segmentedJson: true, allocationGuard });
}

/** ZIP32 with data descriptors and streamed raw deflate. Only three small central records are retained. */
export async function zipFilesToFile(files, destination, options = {}) {
  const maxBytes = limit(options.maxBytes ?? SCV_EXPORT_DEFAULT_MAX_BYTES, SCV_MAX, 'compressed SCV size');
  const maxEntryBytes = limit(options.maxEntryBytes ?? ZIP32, ZIP32, 'raw ZIP entry size');
  const date = options.createdAt ?? new Date(); if (!Number.isFinite(date.getTime())) throw new Error('Invalid ZIP timestamp.');
  const year = Math.min(2099, Math.max(1980, date.getFullYear()));
  const dosDate = (year - 1980) << 9 | (date.getMonth() + 1) << 5 | date.getDate(), dosTime = date.getHours() << 11 | date.getMinutes() << 5 | date.getSeconds() >> 1;
  if (files.length >= 0xffff) throw new Error('Too many ZIP32 entries.');
  const output = await open(destination, 'wx'), digest = createHash('sha256'), records = [];
  let written = 0;
  const emit = async bytes => { checkAbort(options.signal); if (written + bytes.length > maxBytes) throw new Error(`Compressed SCV exceeds ${maxBytes} bytes; no output was published.`); await writeAll(output, bytes); written += bytes.length; digest.update(bytes); };
  try {
    const names = new Set();
    for (const entry of files) {
      if (!entry.name || entry.name.includes('/') || entry.name.includes('\\') || names.has(entry.name)) throw new Error('Invalid or duplicate SCV entry name.'); names.add(entry.name);
      const name = Buffer.from(entry.name);
      const info = entry.path ? await stat(entry.path) : undefined;
      const expectedSize = info?.size ?? entry.byteLength;
      if ((info && !info.isFile()) || expectedSize > maxEntryBytes || name.length > 65535) throw new Error('SCV raw entry exceeds ZIP32 capacity; split the model.');
      const offset = written, local = Buffer.alloc(30); local.writeUInt32LE(0x04034b50); local.writeUInt16LE(20, 4); local.writeUInt16LE(0x0808, 6); local.writeUInt16LE(8, 8); local.writeUInt16LE(dosTime, 10); local.writeUInt16LE(dosDate, 12); local.writeUInt16LE(name.length, 26);
      await emit(local); await emit(name);
      let crc = 0, rawBytes = 0, compressedBytes = 0;
      const checksum = new Transform({ transform(chunk, _encoding, callback) {
        try { checkAbort(options.signal); rawBytes += chunk.length; if (rawBytes > maxEntryBytes) throw new Error('SCV raw entry exceeds ZIP32 capacity.'); crc = crc32(chunk, crc); callback(null, chunk); } catch (error) { callback(error); }
      } });
      const sink = new Writable({ write(chunk, _encoding, callback) { compressedBytes += chunk.length; emit(chunk).then(() => callback(), callback); } });
      const source = info ? createReadStream(entry.path, { highWaterMark: MiB }) : entry.chunks;
      try {
        await pipeline(source, checksum, createDeflateRaw({ level: options.fastCompression ? 1 : 6, chunkSize: 256 * 1024 }), sink, ...(options.signal ? [{ signal: options.signal }] : []));
      } catch (error) { checkAbort(options.signal); throw error; }
      if (expectedSize !== undefined && rawBytes !== expectedSize) throw new Error('SCV raw entry changed during compression.');
      entry.onComplete?.();
      const descriptor = Buffer.alloc(16); descriptor.writeUInt32LE(0x08074b50); descriptor.writeUInt32LE(crc, 4); descriptor.writeUInt32LE(compressedBytes, 8); descriptor.writeUInt32LE(rawBytes, 12); await emit(descriptor);
      records.push({ name, offset, crc, rawBytes, compressedBytes });
    }
    const centralOffset = written;
    for (const row of records) {
      const central = Buffer.alloc(46); central.writeUInt32LE(0x02014b50); central.writeUInt16LE(20, 4); central.writeUInt16LE(20, 6); central.writeUInt16LE(0x0808, 8); central.writeUInt16LE(8, 10); central.writeUInt16LE(dosTime, 12); central.writeUInt16LE(dosDate, 14); central.writeUInt32LE(row.crc, 16); central.writeUInt32LE(row.compressedBytes, 20); central.writeUInt32LE(row.rawBytes, 24); central.writeUInt16LE(row.name.length, 28); central.writeUInt32LE(row.offset, 42); await emit(central); await emit(row.name);
    }
    const centralSize = written - centralOffset, end = Buffer.alloc(22); end.writeUInt32LE(0x06054b50); end.writeUInt16LE(records.length, 8); end.writeUInt16LE(records.length, 10); end.writeUInt32LE(centralSize, 12); end.writeUInt32LE(centralOffset, 16); await emit(end); await output.sync();
    return { byteLength: written, sha256: digest.digest('hex'), entries: records.map(({ name, ...row }) => ({ name: name.toString('utf8'), ...row })) };
  } finally { await output.close(); }
}

/** Node-only SCV path. Full properties stay in the existing schema; only one element's JSON is materialized at a time. */
export async function streamScvToFile(model, outputPath, options = {}) {
  const maxBytes = limit(options.maxBytes ?? SCV_EXPORT_DEFAULT_MAX_BYTES, SCV_MAX, 'compressed SCV size');
  const maxGlbBytes = limit(options.maxGlbBytes ?? ZIP32, ZIP32, 'single GLB size');
  const maxDataBytes = limit(options.maxDataBytes ?? ZIP32, ZIP32, 'raw JSON entry size');
  const memoryBytes = limit(options.memoryBytes ?? 4096 * MiB, 1024 ** 4, 'memoryBytes');
  const output = path.resolve(outputPath), parent = path.dirname(output);
  try { await stat(output); throw new Error(`Output already exists: ${output}`); } catch (error) { if (error.code !== 'ENOENT') throw error; }
  const date = options.createdAt ?? new Date(), settings = { ...options, createdAt: date };
  checkAbort(options.signal);
  options.onProgress?.({ phase: 'Checking streamed SCV geometry capacity', progress: .05 });
  const buffers = estimateGlbPartsBuffers(model), beforeMemory = memoryGuard(memoryBytes, 'Streamed SCV geometry preflight');
  const geometryEstimate = { method: 'retained-process-plus-exact-new-buffers-and-staged-metadata-guards', ...buffers,
    retainedProcessBytes: beforeMemory.heapUsed + beforeMemory.external, transientReserveBytes: 64 * MiB,
    initialRequiredBytes: beforeMemory.heapUsed + beforeMemory.external + buffers.allocatedBinaryBytes + buffers.normalScratchBytes + 64 * MiB,
    metadataPolicy: 'actual heap + external checked during construction; JSON encoded by records without a full JSON string' };
  options.onProgress?.({ phase: 'Streamed SCV geometry capacity estimate', progress: .06,
    capacity: { ...geometryEstimate, memoryBudgetBytes: memoryBytes, maxGlbBytes, maxDataBytes, maxCompressedBytes: maxBytes },
    observedMemory: process.memoryUsage() });
  memoryGuard(memoryBytes, 'Streamed SCV exact geometry buffers preflight', buffers.allocatedBinaryBytes + buffers.normalScratchBytes + 64 * MiB);
  // Revit already owns a unique private staging directory and commits with a
  // checked File.Move. Writing its private payload exclusively avoids requiring
  // hard links on exFAT and SMB. Direct API users retain no-clobber publication.
  const staged = options.stagedForBridge === true && path.basename(output) === 'converted.scv';
  const job = staged ? null : await mkdtemp(path.join(parent, '.bv-scv-stream-'));
  let committedResult;
  try {
    options.onProgress?.({ phase: 'Preparing shared GLB geometry', progress: .1 });
    const { parts, byteLength: glbBytes, ...metadata } = prepareGeometry(model, maxGlbBytes, options.signal, memoryBytes, options.onProgress);
    const { basename, files, manifest, warnings } = createScvPackageMetadata(model, metadata, settings);
    let elementsWritten = 0, dataBytes = 0;
    function* records() {
      const builder = createScvDataBuilder(model, metadata, settings, maxDataBytes);
      yield '{"elements":{';
      for (const component of model.components) {
        checkAbort(options.signal);
        if (elementsWritten % 256 === 0) memoryGuard(memoryBytes, `Streamed SCV properties ${elementsWritten}/${model.components.length}`);
        yield `${elementsWritten ? ',' : ''}${JSON.stringify(component.id)}:${builder.serializedElement(component)}`;
        elementsWritten++;
        if (elementsWritten % 4096 === 0) options.onProgress?.({ phase: `Streaming SCV properties ${elementsWritten}/${model.components.length}`, progress: .6 + .3 * elementsWritten / model.components.length,
          conversionStats: { elementsWritten, totalElements: model.components.length, acceptedDataBytes: dataBytes, glbBytes } });
      }
      yield '}';
      const data = builder.finish();
      for (const key of Object.keys(data)) {
        if (key === 'elements') continue;
        yield `,${JSON.stringify(key)}:`;
        if (['types', 'elementsByFbxName', 'families'].includes(key)) {
          yield '{'; let first = true;
          for (const name of Object.keys(data[key])) {
            yield `${first ? '' : ','}${JSON.stringify(name)}:${JSON.stringify(data[key][name])}`; first = false;
          }
          yield '}';
        } else yield JSON.stringify(data[key]);
      }
      yield '}';
    }
    function* properties() {
      options.onProgress?.({ phase: 'Streaming complete SCV properties to disk', progress: .6 });
      try { yield* chunks(records(), maxDataBytes, options.signal, bytes => { dataBytes = bytes; }); }
      catch (error) { throw new Error(`SCV property streaming failed after ${elementsWritten}/${model.components.length} elements; acceptedDataBytes=${dataBytes}; maxDataBytes=${maxDataBytes}; glbBytes=${glbBytes}: ${error instanceof Error ? error.message : String(error)}`, { cause: error }); }
    }
    options.onProgress?.({ phase: 'Streaming SCV ZIP compression', progress: .4,
      conversionStats: { elementsWritten, totalElements: model.components.length, glbBytes } });
    const temporary = staged ? output : path.join(job, 'package.scv');
    const packed = await zipFilesToFile([
      { name: files.glbName, chunks: chunks(parts, maxGlbBytes, options.signal), byteLength: glbBytes, onComplete: () => { parts.length = 0; } },
      { name: files.dataName, chunks: properties() },
      { name: files.manifestName, chunks: chunks([JSON.stringify(manifest)], maxDataBytes, options.signal) },
    ], temporary, { maxBytes, createdAt: date, signal: options.signal, fastCompression: options.fastCompression });
    const result = { ...packed, filename: `${basename}.scv`, warnings, output, geometryEstimate, beforeMemory,
      stats: { elements: elementsWritten, nodes: Object.keys(metadata.elementsByNodeName).length, triangles: metadata.stats.triangles, meshes: metadata.stats.meshes, glbBytes, dataBytes, packageBytes: packed.byteLength } };
    checkAbort(options.signal); if (!staged) await link(temporary, output); committedResult = result;
    try { options.onProgress?.({ phase: 'SCV ready', progress: 1 }); }
    catch (error) { warnings.push(`SCV was committed; completion listener failed: ${error instanceof Error ? error.message : String(error)}`); }
    return committedResult;
  } finally {
    if (job) {
      if (path.dirname(job) !== parent || !path.basename(job).startsWith('.bv-scv-stream-')) throw new Error('Invalid owned temporary directory.');
      try { await rm(job, { recursive: true, force: true }); }
      catch (error) { if (committedResult) committedResult.warnings.push(`SCV was committed; temporary directory cleanup failed (${job}): ${error instanceof Error ? error.message : String(error)}`); else throw error; }
    }
  }
}

export async function convertBvPackageToScvFile(source, name, output, options = {}) {
  checkAbort(options.signal);
  const limits = options.limits ?? resolveConversionLimits(options.memoryBytes ?? 4096 * MiB);
  const model = await parseModelZip(source, name, progress => {
    checkAbort(options.signal); options.onProgress?.(progress); checkAbort(options.signal);
  }, limits, options.selectedPrefix, { propertyMode: 'indexed', target: 'scv-file' });
  checkAbort(options.signal);
  if (options.unit !== undefined && !['m', 'mm', 'ft'].includes(options.unit)) throw new Error('Invalid source unit.');
  const input = options.unit ? { ...model, units: { length: options.unit, source: 'confirmed-for-format-export' } } : model;
  return streamScvToFile(input, output, { ...options, memoryBytes: Math.min(options.memoryBytes ?? limits.memoryBytes, limits.memoryBytes) });
}
