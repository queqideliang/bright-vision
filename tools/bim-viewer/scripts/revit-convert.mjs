import { open, readFile, stat, writeFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { getHeapStatistics } from 'node:v8';
import { convertBvPackageToScvFile, SCV_ZIP32_ENTRY_MAX_BYTES } from './stream-scv.mjs';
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
  if (request.fastCompression !== undefined && typeof request.fastCompression !== 'boolean') throw new Error('Invalid fastCompression.');
  for (const [key, maximum] of [['maxOutputBytes', SCV_ZIP32_ENTRY_MAX_BYTES], ['memoryBytes', 1024 ** 4]])
    if (!Number.isSafeInteger(request[key]) || request[key] < 1 || request[key] > maximum) throw new Error(`Invalid ${key}.`);
  const directory = path.dirname(requestPath);
  const output = path.join(directory, 'converted.scv'), receipt = path.join(directory, 'result.json');
  const available = os.freemem();
  const memoryBytes = Math.floor(Math.min(request.memoryBytes, available * .6, os.totalmem() * .5));
  if (memoryBytes < 1) throw new Error('SCV 转换可用内存不足。请释放内存，或在关闭 Revit 后用离线工具转换 ZIP。');
  const { limits } = resolveModelCapacity({ profile: 'custom', memoryMiB: memoryBytes / 1024 ** 2 }, {
    totalMemoryBytes: os.totalmem(), availableMemoryBytes: available, heapLimitBytes: getHeapStatistics().heap_size_limit,
  });
  const fastCompression = request.fastCompression === true;
  process.stdout.write(JSON.stringify({ phase: `转换预算 ${Math.floor(memoryBytes / 1024 ** 2)} MiB，${fastCompression ? '快速' : '标准'}无损压缩`, memoryBytes, maxOutputBytes: request.maxOutputBytes }) + '\n');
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
      fastCompression, stagedForBridge: true,
      onProgress({ phase, capacity, observedMemory, conversionStats }) {
        if (phase !== lastPhase) { lastPhase = phase; process.stdout.write(`${JSON.stringify({ phase, ...(capacity ? { capacity } : {}), ...(observedMemory ? { observedMemory } : {}), ...(conversionStats ? { conversionStats } : {}) })}\n`); }
      },
    });
    const warnings = result.warnings.slice(0, 200).map(warning => warning.slice(0, 1024));
    if (result.warnings.length > 200) warnings.push(`${result.warnings.length - 200} additional warnings are retained in the SCV manifest.`);
    await writeFile(receipt, JSON.stringify({ protocol, status: 'complete', bytes: result.byteLength,
      sha256: result.sha256, warnings, stats: result.stats, fastCompression, memoryBytes }), { encoding: 'utf8', flag: 'wx' });
  } finally { await source.close(); }
}
main().catch(error => {
  const detail = error instanceof Error ? error.message : String(error);
  const tip = error?.code === 'ENOSPC' ? '目标卷空间不足，请选择其他位置。' :
    error?.code === 'EACCES' || error?.code === 'EPERM' ? '无法访问输入文件或目标目录，请检查权限或改用本机目录。' :
    /Compressed SCV exceeds|raw JSON entry exceeds|GLB output exceeds|ZIP32 capacity/u.test(detail) ? '已达到单包上限，请按楼层或视图拆分模型。' : '';
  process.stderr.write(`${tip}${detail.slice(0, 8192)}\n`);
  process.exitCode = 1;
});
