export const VIM_EXPORT_DEFAULT_MAX_BYTES = 8 * 1024 ** 3;
export const VIM_EXPORT_MAX_BYTES = 8 * 1024 ** 3;
export const VIM_EXPORT_LIMITS = [512 * 1024 ** 2, 1024 ** 3, 2 * 1024 ** 3, 4 * 1024 ** 3, 8 * 1024 ** 3] as const;
export interface BinaryParts { parts: Uint8Array[]; byteLength: number }
export type BinarySource = Uint8Array | BinaryParts;
export type BufferEntry = [string, BinarySource];
const encoder = new TextEncoder();
const align = (value: number) => Math.ceil(value / 64) * 64;

export function vimByteLabel(value: number): string {
  return value >= 1024 ** 3 ? `${Number((value / 1024 ** 3).toFixed(2))} GiB` : `${Number((value / 1024 ** 2).toFixed(2))} MiB`;
}
export class VimOutputLimitError extends Error {
  readonly neededBytes: number;
  readonly maxBytes: number;
  constructor(neededBytes: number, maxBytes: number) {
    super(`VIM export exceeds the output size limit (${vimByteLabel(neededBytes)} > ${vimByteLabel(maxBytes)}).`);
    this.name = 'VimOutputLimitError'; this.neededBytes = neededBytes; this.maxBytes = maxBytes;
  }
}
export function vimOutputLimit(value = VIM_EXPORT_DEFAULT_MAX_BYTES): number {
  if (!Number.isSafeInteger(value) || value < 1024 || value > VIM_EXPORT_MAX_BYTES) throw new Error('Invalid VIM output size limit.');
  return value;
}
function sourceParts(source: BinarySource): BinaryParts {
  if (source instanceof Uint8Array) return { parts: [source], byteLength: source.byteLength };
  const size = source.parts.reduce((sum, part) => sum + part.byteLength, 0);
  if (!Number.isSafeInteger(size) || size !== source.byteLength) throw new Error('Invalid segmented VIM buffer length.');
  return source;
}

/** The existing BFAST layout, with 64-bit offsets and no payload-sized allocation. */
export function bfastParts(entries: BufferEntry[], limit: number): BinaryParts {
  if (new Set(entries.map(([name]) => name)).size !== entries.length) throw new Error('Duplicate VIM buffer or asset name.');
  for (const [name] of entries) if (name.includes('\0')) throw new Error('VIM export cannot store text containing a NUL character.');
  const names = encoder.encode(entries.map(([name]) => name).join('\0') + (entries.length ? '\0' : ''));
  const buffers = [sourceParts(names), ...entries.map(([, source]) => sourceParts(source))];
  const start = align(32 + buffers.length * 16);
  let end = start;
  const ranges = buffers.map(buffer => {
    const from = end, to = from + buffer.byteLength; end = align(to);
    if (!Number.isSafeInteger(end) || end > limit) throw new VimOutputLimitError(end, limit);
    return [from, to] as const;
  });
  const header = new Uint8Array(start), view = new DataView(header.buffer);
  view.setBigUint64(0, 0xbfa5n, true); view.setBigUint64(8, BigInt(start), true);
  view.setBigUint64(16, BigInt(end), true); view.setBigUint64(24, BigInt(buffers.length), true);
  const parts: Uint8Array[] = [header], padding = new Uint8Array(64);
  for (let index = 0; index < buffers.length; index++) {
    const [from, to] = ranges[index]!;
    view.setBigUint64(32 + index * 16, BigInt(from), true); view.setBigUint64(40 + index * 16, BigInt(to), true);
    for (const part of buffers[index]!.parts) if (part.byteLength) parts.push(part);
    const missing = align(to) - to; if (missing) parts.push(padding.subarray(0, missing));
  }
  return { parts, byteLength: end };
}
export function flattenVim(source: BinaryParts): Uint8Array {
  if (source.byteLength > 2 ** 31 - 1) throw new Error('Large VIM output requires the segmented exportVimParts API.');
  const bytes = new Uint8Array(source.byteLength); let at = 0;
  for (const part of source.parts) { bytes.set(part, at); at += part.byteLength; }
  return bytes;
}

/** UTF-8 pages avoid constructing one model-sized strings.join() value. */
export function vimStringParts(strings: readonly string[]): BinaryParts {
  const parts: Uint8Array[] = []; let page = new Uint8Array(1024 ** 2), used = 0, byteLength = 0;
  const append = (bytes: Uint8Array) => {
    let at = 0;
    while (at < bytes.length) {
      const size = Math.min(page.length - used, bytes.length - at);
      page.set(bytes.subarray(at, at + size), used); used += size; at += size; byteLength += size;
      if (used === page.length) { parts.push(page); page = new Uint8Array(1024 ** 2); used = 0; }
    }
  };
  for (const value of strings) { append(encoder.encode(value)); append(new Uint8Array(1)); }
  if (used) parts.push(page.slice(0, used));
  return { parts, byteLength };
}
