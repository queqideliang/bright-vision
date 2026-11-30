import assert from 'node:assert/strict';
import test from 'node:test';
import { bfastParts, flattenVim, vimOutputLimit, VIM_EXPORT_DEFAULT_MAX_BYTES, VIM_EXPORT_MAX_BYTES, vimStringParts } from '../src/vim-buffers.ts';
const GiB = 1024 ** 3;

function range(parts: Uint8Array[], offset: number, length: number): Uint8Array {
  const result = new Uint8Array(length); let start = 0, written = 0;
  for (const part of parts) {
    const a = Math.max(0, offset - start), b = Math.min(part.length, offset + length - start);
    if (b > a) { result.set(part.subarray(a, b), written); written += b - a; }
    start += part.length; if (written === length) return result;
  }
  throw new Error('Unexpected end of segmented output');
}

test('VIM output presets accept limits above 512 MiB and reject invalid or oversized requests', () => {
  assert.equal(VIM_EXPORT_DEFAULT_MAX_BYTES, 8 * GiB);
  for (const limit of [512 * 1024 ** 2, GiB, 2 * GiB, 4 * GiB, 8 * GiB]) assert.equal(vimOutputLimit(limit), limit);
  for (const limit of [0, -1, NaN, Infinity, 8 * GiB + 1, 1023]) assert.throws(() => vimOutputLimit(limit), /Invalid VIM/u);
  assert.equal(VIM_EXPORT_MAX_BYTES, 8 * GiB);
});

test('nested BFAST parts preserve exact payload, names, alignment and UTF-8 string bytes', () => {
  const strings = ['工程', 'with|separator', '', 'last'];
  const child = bfastParts([['data', Uint8Array.of(1, 2, 3)]], GiB);
  const root = bfastParts([['child', child], ['strings', vimStringParts(strings)]], GiB);
  const bytes = flattenVim(root), view = new DataView(bytes.buffer);
  assert.equal(view.getBigUint64(0, true), 0xbfa5n);
  assert.equal(Number(view.getBigUint64(16, true)), bytes.length);
  const count = Number(view.getBigUint64(24, true)); assert.equal(count, 3);
  const childStart = Number(view.getBigUint64(48, true)), childEnd = Number(view.getBigUint64(56, true));
  assert.deepEqual(bytes.subarray(childStart, childEnd), flattenVim(child));
  const textStart = Number(view.getBigUint64(64, true)), textEnd = Number(view.getBigUint64(72, true));
  assert.equal(new TextDecoder().decode(bytes.subarray(textStart, textEnd)), strings.join('\0') + '\0');
  assert.throws(() => bfastParts([['x', child], ['x', child]], GiB), /Duplicate/u);
  assert.throws(() => bfastParts([['x', { parts: [new Uint8Array(1)], byteLength: 2 }]], GiB), /buffer length/u);
});

test('BFAST offsets above 4 GiB remain 64-bit without allocating a contiguous giant buffer', () => {
  const block = new Uint8Array(1024 ** 2); block[0] = 19; block[block.length - 1] = 23;
  const large = { parts: [...Array.from({ length: 4096 }, () => block), Uint8Array.of(91)], byteLength: 4 * GiB + 1 };
  const output = bfastParts([['large', large], ['tail', Uint8Array.of(7, 8, 9)]], 8 * GiB);
  const header = new DataView(output.parts[0]!.buffer);
  const tailStart = Number(header.getBigUint64(64, true));
  assert(tailStart > 4 * GiB);
  assert.deepEqual([...range(output.parts, tailStart, 3)], [7, 8, 9]);
  assert.equal(output.byteLength, output.parts.reduce((sum, part) => sum + part.byteLength, 0));
  assert.throws(() => bfastParts([['large', large]], 4 * GiB), /output size limit/u);
  assert.throws(() => flattenVim(output), /segmented/u);
});
