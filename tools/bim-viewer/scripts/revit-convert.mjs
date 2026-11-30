import { open, readFile, stat, writeFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { getHeapStatistics } from 'node:v8';
import { convertBvPackageToScvFile } from './stream-scv.mjs';
import { resolveModelCapacity } from '../src/import/capacity.ts';

const protocol = 'BV.SCV.Converter/1';
async function main() {
  if (process.argv.length !== 4 || process.argv[2] !== '--request') throw new Error('Expected --request <absolute request.json>.');
  const requestPath = process.argv[3];
  if (!path.isAbsolute(requestPath)) throw new Error('Request path must be absolute.');
  if ((await stat(requestPath)).size > 65536) throw new Error('Conversion request is too large.');
  const request = JSON.parse(await readFile(requestPath, 'utf8'));
  if (request.protocol !== protocol || !path.isAbsolute(request.inputZip) || path.extname(request.inputZip).toLowerCase() !== '.zip')
    throw new Error('Invalid conversion request.');
  for (const [key, maximum] of [['maxOutputBytes', 0x7fffffff], ['memoryBytes', 1024 ** 4]])
    if (!Number.isSafeInteger(request[key]) || request[key] < 1 || request[key] > maximum) throw new Error(`Invalid ${key}.`);
  const directory = path.dirname(requestPath);
  const output = path.join(directory, 'converted.scv'), receipt = path.join(directory, 'result.json');
  const available = os.freemem();
  const memoryBytes = Math.floor(Math.min(request.memoryBytes, available * .6));
  const { limits } = resolveModelCapacity({ profile: 'custom', memoryMiB: memoryBytes / 1024 ** 2 }, {
    totalMemoryBytes: os.totalmem(), availableMemoryBytes: available, heapLimitBytes: getHeapStatistics().heap_size_limit,
  });
  const source = await open(request.inputZip, 'r');
  try {
    const info = await source.stat();
    if (!info.isFile()) throw new Error('Input is not a model ZIP file.');
    let lastPhase = '';
    const result = await convertBvPackageToScvFile({ size: info.size, slice(start, end) {
      return { async arrayBuffer() {
        const bytes = new Uint8Array(Math.max(0, end - start));
        let offset = 0;
        while (offset < bytes.length) {
          const part = await source.read(bytes, offset, bytes.length - offset, start + offset);
          if (!part.bytesRead) throw new Error('Unexpected end of model ZIP.');
          offset += part.bytesRead;
        }
        return bytes.buffer;
      } };
    } }, path.basename(request.inputZip), output, { maxBytes: request.maxOutputBytes, memoryBytes, limits,
      onProgress({ phase, capacity, observedMemory, conversionStats }) {
        if (phase !== lastPhase) { lastPhase = phase; process.stdout.write(`${JSON.stringify({ phase, ...(capacity ? { capacity } : {}), ...(observedMemory ? { observedMemory } : {}), ...(conversionStats ? { conversionStats } : {}) })}\n`); }
      },
    });
    const warnings = result.warnings.slice(0, 200).map(warning => warning.slice(0, 1024));
    if (result.warnings.length > 200) warnings.push(`${result.warnings.length - 200} additional warnings are retained in the SCV manifest.`);
    await writeFile(receipt, JSON.stringify({ protocol, status: 'complete', bytes: result.byteLength,
      sha256: result.sha256, warnings }), { encoding: 'utf8', flag: 'wx' });
  } finally { await source.close(); }
}
main().catch(error => {
  process.stderr.write(`${(error instanceof Error ? error.message : String(error)).slice(0, 8192)}\n`);
  process.exitCode = 1;
});
