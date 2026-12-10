import { Inflate } from 'fflate';
import { formatCapacityBytes, ResourceCapacityError } from './capacity.ts';
import type { ImportTimings } from './load-timing.ts';

export interface ArchiveLimits {
  compressedBytes: number; uncompressedBytes: number; entryBytes: number; entries: number;
  memoryBytes?: number; heapBytes?: number;
}
export interface ZipEntry {
  name: string; originalName: string; originalSize: number; compressedSize: number;
  crc: number; offset: number; flags: number; compression: number; nameBytes: Uint8Array;
}
export interface SliceSource { size: number; slice(start: number, end: number): { arrayBuffer(): Promise<ArrayBuffer> } }
export type ModelSource = SliceSource | Uint8Array;
const decoder = new TextDecoder('utf-8', { fatal: true });
// IEEE CRC-32 slicing-by-8. Each additional table advances a byte's remainder
// by one more zero byte, allowing eight independent lookups per 64 input bits.
const crcTables = new Uint32Array(8 * 256);
for (let byte = 0; byte < 256; byte++) {
  let value = byte;
  for (let bit = 0; bit < 8; bit++) value = value & 1 ? 0xedb88320 ^ (value >>> 1) : value >>> 1;
  crcTables[byte] = value;
}
for (let i = 256; i < crcTables.length; i++) {
  const previous = crcTables[i - 256];
  crcTables[i] = crcTables[previous & 255] ^ (previous >>> 8);
}
function fail(message: string): never { throw new Error(message); }
function updateCrc(value: number, bytes: Uint8Array): number {
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  let i = 0;
  for (; i + 8 <= bytes.length; i += 8) {
    const low = value ^ view.getUint32(i, true);
    const high = view.getUint32(i + 4, true);
    value = crcTables[7 * 256 + (low & 255)] ^ crcTables[6 * 256 + ((low >>> 8) & 255)]
      ^ crcTables[5 * 256 + ((low >>> 16) & 255)] ^ crcTables[4 * 256 + (low >>> 24)]
      ^ crcTables[3 * 256 + (high & 255)] ^ crcTables[2 * 256 + ((high >>> 8) & 255)]
      ^ crcTables[256 + ((high >>> 16) & 255)] ^ crcTables[high >>> 24];
  }
  for (; i < bytes.length; i++) value = crcTables[(value ^ bytes[i]) & 255] ^ (value >>> 8);
  return value;
}
/** UTF-8 flag, checked Unicode-path extension, then common legacy Windows encodings. */
export function decodeZipName(bytes: Uint8Array, flags: number, extra: Uint8Array = new Uint8Array()): string {
  if (flags & 0x800) {
    try { return decoder.decode(bytes); } catch { fail('ZIP 文件名的 UTF-8 编码损坏。'); }
  }
  const fields = new DataView(extra.buffer, extra.byteOffset, extra.byteLength);
  for (let at = 0; at + 4 <= extra.length;) {
    const size = fields.getUint16(at + 2, true); const next = at + 4 + size;
    if (next > extra.length) fail('ZIP 文件名扩展记录越界。');
    if (fields.getUint16(at, true) === 0x7075 && size >= 5 && extra[at + 4] === 1
      && fields.getUint32(at + 5, true) === ((updateCrc(0xffffffff, bytes) ^ 0xffffffff) >>> 0)) {
      try { return decoder.decode(extra.subarray(at + 9, next)); } catch { /* fall back to the original name */ }
    }
    at = next;
  }
  try { return decoder.decode(bytes); } catch { /* unflagged legacy ZIP */ }
  try { return new TextDecoder('gb18030', { fatal: true }).decode(bytes); } catch { /* single-byte legacy ZIP */ }
  const cp437 = '\u00c7\u00fc\u00e9\u00e2\u00e4\u00e0\u00e5\u00e7\u00ea\u00eb\u00e8\u00ef\u00ee\u00ec\u00c4\u00c5\u00c9\u00e6\u00c6\u00f4\u00f6\u00f2\u00fb\u00f9\u00ff\u00d6\u00dc\u00a2\u00a3\u00a5\u20a7\u0192\u00e1\u00ed\u00f3\u00fa\u00f1\u00d1\u00aa\u00ba\u00bf\u2310\u00ac\u00bd\u00bc\u00a1\u00ab\u00bb\u2591\u2592\u2593\u2502\u2524\u2561\u2562\u2556\u2555\u2563\u2551\u2557\u255d\u255c\u255b\u2510\u2514\u2534\u252c\u251c\u2500\u253c\u255e\u255f\u255a\u2554\u2569\u2566\u2560\u2550\u256c\u2567\u2568\u2564\u2565\u2559\u2558\u2552\u2553\u256b\u256a\u2518\u250c\u2588\u2584\u258c\u2590\u2580\u03b1\u00df\u0393\u03c0\u03a3\u03c3\u00b5\u03c4\u03a6\u0398\u03a9\u03b4\u221e\u03c6\u03b5\u2229\u2261\u00b1\u2265\u2264\u2320\u2321\u00f7\u2248\u00b0\u2219\u00b7\u221a\u207f\u00b2\u25a0\u00a0';
  return Array.from(bytes, byte => byte < 128 ? String.fromCharCode(byte) : cp437[byte - 128]).join('');
}
function u64(view: DataView, offset: number): number {
  if (offset + 8 > view.byteLength) fail('ZIP64 扩展记录不完整。');
  const value = Number(view.getBigUint64(offset, true));
  if (!Number.isSafeInteger(value)) fail('ZIP64 数值超出支持范围。');
  return value;
}
export class ModelArchive {
  readonly size: number;
  entries: ZipEntry[] = [];
  private directoryOffset = 0;
  private source: ModelSource;
  private limits: Readonly<ArchiveLimits>;
  private readonly timings?: ImportTimings;
  private fileWindow?: { offset: number; bytes: Uint8Array };
  private lastReadEnd = -1;
  constructor(source: ModelSource, limits: Readonly<ArchiveLimits>, timings?: ImportTimings) {
    this.source = source; this.limits = limits; this.timings = timings;
    this.size = source instanceof Uint8Array ? source.byteLength : source.size;
    if (!Number.isSafeInteger(this.size) || this.size < 0) fail('ZIP 文件大小不是有效的安全整数。');
    for (const key of ['compressedBytes', 'uncompressedBytes', 'entryBytes', 'entries'] as const) {
      if (!Number.isSafeInteger(limits[key]) || limits[key] < 0) fail(`ZIP 容量限制 ${key} 无效。`);
    }
    for (const key of ['memoryBytes', 'heapBytes'] as const) if (limits[key] !== undefined && (!Number.isSafeInteger(limits[key]) || limits[key]! < 0)) fail(`ZIP 容量限制 ${key} 无效。`);
  }
  private async read(offset: number, length: number): Promise<Uint8Array> {
    if (!Number.isSafeInteger(offset) || !Number.isSafeInteger(length) || offset < 0 || length < 0
      || !Number.isSafeInteger(offset + length) || offset + length > this.size || length > 128 * 1024 * 1024) fail('ZIP 文件记录越界。');
    const started = this.timings?.now();
    let result: Uint8Array;
    let fetched = length;
    if (this.source instanceof Uint8Array) result = this.source.subarray(offset, offset + length);
    else if (this.fileWindow && offset >= this.fileWindow.offset
      && offset + length <= this.fileWindow.offset + this.fileWindow.bytes.length) {
      const relative = offset - this.fileWindow.offset;
      result = this.fileWindow.bytes.subarray(relative, relative + length);
      fetched = 0;
    } else {
      // Adjacent local ZIP entries otherwise cost a Blob read for each small header
      // and shard. Keep one bounded window; remote range sources retain exact reads.
      const readAhead = this.source instanceof Blob && this.size >= 32 * 1024 ** 2
        && (this.limits.memoryBytes ?? 0) >= 512 * 1024 ** 2 && this.lastReadEnd >= 0
        && Math.abs(offset - this.lastReadEnd) <= 64 * 1024 && length < 2 * 1024 ** 2;
      const end = Math.min(this.size, offset + (readAhead ? 2 * 1024 ** 2 : length));
      const bytes = new Uint8Array(await this.source.slice(offset, end).arrayBuffer());
      if (bytes.length !== end - offset) fail('ZIP 分段读取不完整。');
      if (readAhead) this.fileWindow = { offset, bytes };
      result = bytes.subarray(0, length);
      fetched = bytes.length;
    }
    this.lastReadEnd = offset + length;
    if (started !== undefined) {
      this.timings!.operation('archiveRead', this.timings!.now() - started);
      if (fetched) {
        this.timings!.count('archiveReadCalls'); this.timings!.count('archiveReadBytes', fetched);
      } else if (length) this.timings!.count('archiveWindowHits');
    }
    if (result.byteLength !== length) fail('ZIP 分段读取不完整。');
    return result;
  }
  async inspect(): Promise<ZipEntry[]> {
    if (this.size > this.limits.compressedBytes) fail(`模型超过当前允许的压缩文件大小（${formatCapacityBytes(this.limits.compressedBytes)}）。`);
    if (this.size < 22) fail('文件不是有效的 ZIP 模型包。');
    const tailStart = Math.max(0, this.size - 65_557);
    const tail = await this.read(tailStart, this.size - tailStart);
    const view = new DataView(tail.buffer, tail.byteOffset, tail.byteLength);
    let end = -1;
    for (let at = tail.length - 22; at >= 0; at--) {
      if (view.getUint32(at, true) === 0x06054b50 && at + 22 + view.getUint16(at + 20, true) === tail.length) { end = at; break; }
    }
    if (end < 0) fail('ZIP 目录损坏，或使用了不支持的分卷格式。');
    let count = view.getUint16(end + 10, true);
    let directorySize = view.getUint32(end + 12, true);
    let directoryOffset = view.getUint32(end + 16, true);
    if (view.getUint16(end + 4, true) || view.getUint16(end + 6, true) || view.getUint16(end + 8, true) !== count) fail('暂不支持分卷 ZIP。');
    let directoryEnd = tailStart + end;
    if (count === 0xffff || directorySize === 0xffffffff || directoryOffset === 0xffffffff) {
      const locator = await this.read(directoryEnd - 20, 20);
      const lv = new DataView(locator.buffer, locator.byteOffset, locator.length);
      if (lv.getUint32(0, true) !== 0x07064b50 || lv.getUint32(4, true) !== 0 || lv.getUint32(16, true) !== 1) fail('ZIP64 定位记录无效。');
      const locatorOffset = directoryEnd - 20;
      directoryEnd = u64(lv, 8);
      const record = await this.read(directoryEnd, 56);
      const rv = new DataView(record.buffer, record.byteOffset, record.length);
      if (rv.getUint32(0, true) !== 0x06064b50 || u64(rv, 4) < 44
        || !Number.isSafeInteger(directoryEnd + 12 + u64(rv, 4)) || directoryEnd + 12 + u64(rv, 4) !== locatorOffset
        || rv.getUint32(16, true) || rv.getUint32(20, true)
        || u64(rv, 24) !== u64(rv, 32)) fail('ZIP64 中央目录记录无效。');
      count = u64(rv, 32); directorySize = u64(rv, 40); directoryOffset = u64(rv, 48);
    }
    if (!count || count > this.limits.entries) fail(`ZIP 文件数量超过当前限制 ${this.limits.entries}，或包内没有文件。`);
    if (directorySize > 128 * 1024 * 1024 || !Number.isSafeInteger(directoryOffset + directorySize) || directoryOffset + directorySize !== directoryEnd) fail('ZIP 中央目录范围无效。');
    const directoryEstimate = directorySize * 3 + count * 256;
    if (this.limits.memoryBytes !== undefined && directoryEstimate > this.limits.memoryBytes) throw new ResourceCapacityError('工作集内存', directoryEstimate, this.limits.memoryBytes, 'ZIP 中央目录预检');
    if (this.limits.heapBytes !== undefined && directoryEstimate > this.limits.heapBytes) throw new ResourceCapacityError('对象与字符串内存', directoryEstimate, this.limits.heapBytes, 'ZIP 中央目录预检');
    this.directoryOffset = directoryOffset;
    const directory = await this.read(directoryOffset, directorySize);
    const dv = new DataView(directory.buffer, directory.byteOffset, directory.length);
    const names = new Set<string>(); const entries: ZipEntry[] = [];
    let at = 0; let total = 0;
    for (let i = 0; i < count; i++) {
      if (at + 46 > directorySize || dv.getUint32(at, true) !== 0x02014b50) fail('ZIP 中央目录损坏。');
      const flags = dv.getUint16(at + 8, true); const compression = dv.getUint16(at + 10, true);
      let compressedSize = dv.getUint32(at + 20, true); let originalSize = dv.getUint32(at + 24, true);
      let offset = dv.getUint32(at + 42, true);
      const nameSize = dv.getUint16(at + 28, true); const extraSize = dv.getUint16(at + 30, true);
      const next = at + 46 + nameSize + extraSize + dv.getUint16(at + 32, true);
      if (next > directorySize) fail('ZIP 文件名或扩展区越界。');
      if (flags & 1) fail('暂不支持加密 ZIP。');
      if (compression !== 0 && compression !== 8) fail('ZIP 使用了不支持的压缩方法。');
      if (dv.getUint16(at + 34, true)) fail('暂不支持分卷 ZIP。');
      if ([compressedSize, originalSize, offset].includes(0xffffffff)) {
        let extra = at + 46 + nameSize; const extraEnd = extra + extraSize; let found = false;
        while (extra + 4 <= extraEnd) {
          const length = dv.getUint16(extra + 2, true); const stop = extra + 4 + length;
          if (stop > extraEnd) fail('ZIP64 扩展记录越界。');
          if (dv.getUint16(extra, true) === 1) {
            const zv = new DataView(directory.buffer, directory.byteOffset + extra + 4, length); let p = 0;
            if (originalSize === 0xffffffff) { originalSize = u64(zv, p); p += 8; }
            if (compressedSize === 0xffffffff) { compressedSize = u64(zv, p); p += 8; }
            if (offset === 0xffffffff) offset = u64(zv, p);
            found = true; break;
          }
          extra = stop;
        }
        if (!found) fail('缺少 ZIP64 文件大小记录。');
      }
      const nameBytes = directory.slice(at + 46, at + 46 + nameSize);
      const originalName = decodeZipName(nameBytes, flags, directory.subarray(at + 46 + nameSize, at + 46 + nameSize + extraSize));
      const name = originalName.replaceAll('\\', '/');
      if (!name || name.startsWith('/') || /[\u0000-\u001f:]/u.test(name)
        || name.split('/').some(p => ['.', '..', '__proto__', 'constructor', 'prototype'].includes(p))) fail('ZIP 包含不安全的文件路径。');
      const canonical = name.toLowerCase();
      if (names.has(canonical)) fail('ZIP 中存在重复文件名。');
      names.add(canonical);
      if (originalSize > this.limits.entryBytes) fail(`ZIP 中单个文件超过当前解压大小限制（${formatCapacityBytes(this.limits.entryBytes)}）。`);
      total += originalSize;
      if (!Number.isSafeInteger(total) || total > this.limits.uncompressedBytes) fail(`ZIP 解压后的总大小超过当前限制（${formatCapacityBytes(this.limits.uncompressedBytes)}）。`);
      if (!Number.isSafeInteger(offset + 30 + compressedSize) || offset + 30 + compressedSize > directoryOffset) fail('ZIP 本地文件记录越界。');
      entries.push({ name, originalName, originalSize, compressedSize, offset, flags, compression, crc: dv.getUint32(at + 16, true), nameBytes });
      at = next;
    }
    if (at !== directorySize) fail('ZIP 中央目录大小不一致。');
    this.entries = entries;
    return entries;
  }
  async *chunks(entry: ZipEntry): AsyncGenerator<Uint8Array> {
    // Most model entries are small. Read the local header, known-length name
    // and small payload together instead of three File / HTTP range requests.
    const prefixLength = 30 + entry.nameBytes.length;
    const readLength = prefixLength + (entry.compressedSize <= 256 * 1024 ? entry.compressedSize : 0);
    if (entry.offset + readLength > this.directoryOffset) fail('ZIP 本地文件记录越界。');
    const header = await this.read(entry.offset, readLength);
    const hv = new DataView(header.buffer, header.byteOffset, header.length);
    if (hv.getUint32(0, true) !== 0x04034b50 || hv.getUint16(6, true) !== entry.flags || hv.getUint16(8, true) !== entry.compression) fail('ZIP 本地文件头与中央目录不一致。');
    const nameSize = hv.getUint16(26, true);
    const localName = header.subarray(30, prefixLength);
    if (nameSize !== localName.length || localName.some((b, i) => b !== entry.nameBytes[i])) fail('ZIP 文件名记录不一致。');
    if (!(entry.flags & 8) && (hv.getUint32(14, true) !== entry.crc
      || (hv.getUint32(18, true) !== 0xffffffff && hv.getUint32(18, true) !== entry.compressedSize)
      || (hv.getUint32(22, true) !== 0xffffffff && hv.getUint32(22, true) !== entry.originalSize))) fail('ZIP 本地文件校验记录与中央目录不一致。');
    const start = entry.offset + 30 + nameSize + hv.getUint16(28, true);
    if (!Number.isSafeInteger(start + entry.compressedSize) || start + entry.compressedSize > this.directoryOffset) fail('ZIP 数据范围无效。');
    // A local extra field can occupy part or all of the prefetched bytes.
    const prefetched = header.subarray(start - entry.offset);
    const readBlock = (offset: number) => offset === 0 && prefetched.length ? prefetched
      : this.read(start + offset, Math.min(1024 * 1024, entry.compressedSize - offset));
    let native: DecompressionStream | undefined;
    if (entry.compression === 8 && entry.originalSize >= 512 * 1024 && typeof DecompressionStream !== 'undefined') {
      try { native = new DecompressionStream('deflate-raw'); } catch { /* Older engines lack raw DEFLATE. */ }
    }
    const chunks = native ? this.nativeChunks(native, entry.compressedSize, readBlock)
      : this.portableChunks(entry, readBlock);
    let crc = 0xffffffff; let size = 0;
    for await (const data of chunks) {
      size += data.length;
      if (size > entry.originalSize || size > this.limits.entryBytes) fail('ZIP 实际解压大小超过文件目录。');
      const started = this.timings?.now();
      crc = updateCrc(crc, data);
      if (started !== undefined) {
        this.timings!.operation('archiveCrc', this.timings!.now() - started);
        this.timings!.count('archiveDecodedBytes', data.length);
      }
      yield data;
    }
    if (size !== entry.originalSize) fail('ZIP 实际解压大小与文件目录不一致。');
    if (((crc ^ 0xffffffff) >>> 0) !== entry.crc) fail('ZIP 文件校验失败，模型包可能损坏。');
  }
  private async *nativeChunks(decoder: DecompressionStream, length: number,
    readBlock: (offset: number) => Uint8Array | Promise<Uint8Array>): AsyncGenerator<Uint8Array> {
    let offset = 0, cursor = 0;
    let block: Uint8Array = new Uint8Array();
    const source = new ReadableStream<BufferSource>({
      async pull(controller) {
        if (offset === length) { controller.close(); return; }
        if (cursor === block.length) { block = await readBlock(offset); cursor = 0; }
        // Limit the expansion possible in a single decoder write, including for false ZIP sizes.
        const piece = block.subarray(cursor, cursor + 16 * 1024);
        controller.enqueue(piece as Uint8Array<ArrayBuffer>);
        cursor += piece.length; offset += piece.length;
      },
    }, { highWaterMark: 0 });
    const reader = source.pipeThrough(decoder).getReader();
    this.timings?.count('nativeDeflateEntries');
    let finished = false;
    try {
      while (true) {
        const started = this.timings?.now();
        const result = await reader.read();
        // Wall time waiting for decoded bytes can overlap archive reads and is not CPU time.
        if (started !== undefined) this.timings!.operation('nativeDeflateReadWait', this.timings!.now() - started);
        if (result.done) { finished = true; break; }
        yield result.value;
      }
    } finally {
      if (!finished) await reader.cancel().catch(() => {});
      reader.releaseLock();
    }
  }
  private async *portableChunks(entry: ZipEntry,
    readBlock: (offset: number) => Uint8Array | Promise<Uint8Array>): AsyncGenerator<Uint8Array> {
    let output: Uint8Array[] = [];
    const inflater = entry.compression === 8 ? new Inflate(data => output.push(data)) : null;
    for (let offset = 0; offset < entry.compressedSize;) {
      const data = await readBlock(offset);
      if (inflater) {
        for (let part = 0; part < data.length; part += 16 * 1024) {
          const piece = data.subarray(part, Math.min(part + 16 * 1024, data.length));
          const started = this.timings?.now();
          inflater.push(piece, offset + part + piece.length === entry.compressedSize);
          if (started !== undefined) this.timings!.operation('archiveInflate', this.timings!.now() - started);
          for (const chunk of output) yield chunk;
          output = [];
        }
      } else {
        yield data;
      }
      offset += data.length;
    }
    if (entry.compressedSize === 0 && inflater) inflater.push(new Uint8Array(), true);
    for (const chunk of output) yield chunk;
  }
}
