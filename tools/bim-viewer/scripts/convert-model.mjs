import { open, stat, unlink, link } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';
import { convertBvPackage } from '../src/export/index.ts';
import { convertBvPackageToScvFile, resolveConversionLimits, SCV_ZIP32_ENTRY_MAX_BYTES } from './stream-scv.mjs';

const help = `Convert a BV model ZIP locally to GLB or SCV (3D + attributes).
Usage: npm run convert:model -- <input.zip> <output.glb|output.scv> [--unit m|mm|ft] [--max-mib N] [--memory-mib N] [--fast]
--fast chooses lossless level 1 deflate for SCV. Default SCV maximum is 4 GiB minus 2 bytes.
The input is unchanged. Output must not already exist. No model is uploaded.
Unknown source units require --unit. SCV writes all properties and a shared-mesh GLB through local temporary files.
--max-mib limits the final compressed SCV; its raw GLB/JSON entries retain separate ZIP32/GLB limits.
SCV cloud import still requires end-to-end validation.`;

async function main() {
  const args = process.argv.slice(2);
  if (args.includes('--help') || args.includes('-h')) { console.log(help); return; }
  if (args.length < 2) throw new Error(help);
  const input = path.resolve(args[0]), output = path.resolve(args[1]);
  const format = path.extname(output).slice(1).toLowerCase();
  if (format !== 'glb' && format !== 'scv') throw new Error('Output extension must be .glb or .scv.');
  let unit, fastCompression = false, maxBytes = format === 'scv' ? SCV_ZIP32_ENTRY_MAX_BYTES : 512 * 1024 ** 2;
  let memoryBytes = (format === 'scv' ? 16384 : 4096) * 1024 ** 2;
  for (let i = 2; i < args.length; i += 2) {
    if (args[i] === '--fast' && format === 'scv') { fastCompression = true; i--; continue; }
    const value = args[i + 1];
    if (args[i] === '--unit' && ['m', 'mm', 'ft'].includes(value)) unit = value;
    else if (args[i] === '--max-mib' && Number.isFinite(Number(value)) && Number(value) > 0) maxBytes = Number(value) * 1024 ** 2;
    else if (args[i] === '--memory-mib' && Number.isFinite(Number(value)) && Number(value) > 0) memoryBytes = Number(value) * 1024 ** 2;
    else throw new Error(`Invalid argument: ${args[i]} ${value ?? ''}\n${help}`);
  }
  if (!Number.isSafeInteger(maxBytes) || maxBytes > (format === 'scv' ? SCV_ZIP32_ENTRY_MAX_BYTES : 0xffffffff)) throw new Error(`--max-mib exceeds the ${format.toUpperCase()} output limit.`);
  if (!Number.isSafeInteger(memoryBytes)) throw new Error('--memory-mib must specify a positive, finite byte budget.');
  const info = await stat(input);
  if (!info.isFile()) throw new Error('The input must be a BV model ZIP file.');
  try { await stat(output); throw new Error(`Output already exists: ${output}`); }
  catch (error) { if (error.code !== 'ENOENT') throw error; }
  const source = await open(input, 'r');
  try {
    const modelSource = { size: info.size, slice(start, end) {
      return { async arrayBuffer() {
        const bytes = new Uint8Array(Math.max(0, end - start));
        let offset = 0;
        while (offset < bytes.length) {
          const read = await source.read(bytes, offset, bytes.length - offset, start + offset);
          if (!read.bytesRead) throw new Error('Unexpected end of input ZIP.');
          offset += read.bytesRead;
        }
        return bytes.buffer;
      } };
    } };
    const limits = resolveConversionLimits(memoryBytes);
    if (format === 'scv') {
      const result = await convertBvPackageToScvFile(modelSource, path.basename(input), output, { unit, maxBytes, memoryBytes, limits, fastCompression });
      console.log(JSON.stringify({ output, format, bytes: result.byteLength, sha256: result.sha256, stats: result.stats, geometryEstimate: result.geometryEstimate, warnings: result.warnings }, null, 2));
      return;
    }
    const result = await convertBvPackage(modelSource, path.basename(input), { format, unit, maxBytes, memoryBytes: limits.memoryBytes, limits });
    const temporary = path.join(path.dirname(output), `.${path.basename(output)}.${randomUUID()}.tmp`);
    const destination = await open(temporary, 'wx');
    try {
      for (const part of result.parts) await destination.writeFile(part);
      await destination.sync();
      await destination.close();
      // Same-directory hard link publishes the completed file atomically and
      // refuses an existing destination. An interrupted write leaves only .tmp.
      await link(temporary, output);
    } finally {
      await destination.close();
      await unlink(temporary);
    }
    console.log(JSON.stringify({ output, format, bytes: result.byteLength, warnings: result.warnings }, null, 2));
  } finally { await source.close(); }
}
main().catch(error => { console.error(error instanceof Error ? error.message : String(error)); process.exitCode = 1; });
