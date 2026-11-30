/** BV's own bounded geometry transport. Numeric payloads retain source Float64 values. */
export const BINARY_GEOMETRY_ENCODING = 'bv-geometry-v1';
export const BINARY_GEOMETRY_MAX_BYTES = 64 * 1024 ** 2;
const magic = new TextEncoder().encode('BVGEOM01');
const align8 = (value: number) => Math.ceil(value / 8) * 8;
const littleEndian = new Uint8Array(new Uint16Array([1]).buffer)[0] === 1;
const fields = ['positions', 'indices', 'normals', 'uv'] as const;
export interface BinaryGeometry {
  id: string;
  positions: Float64Array;
  indices: Uint32Array;
  normals: Float64Array;
  uv: Float64Array;
}
function fail(): never { throw new Error('二进制几何损坏或版本不受支持。'); }
function validId(id: string): boolean {
  return !!id && id.length <= 1024 && !['__proto__', 'prototype', 'constructor'].includes(id);
}
function layout(counts: number[], idLength: number): { offsets: number[]; size: number } {
  if (counts.length !== 4 || counts.some(n => !Number.isSafeInteger(n) || n < 0 || n > 0xffffffff)
    || !Number.isSafeInteger(idLength) || idLength < 1 || idLength > 4096) fail();
  const [p, i, n, uv] = counts;
  if (!p || p % 3 || !i || i % 3 || (n !== 0 && n !== p) || (uv !== 0 && uv !== p / 3 * 2)) fail();
  let offset = align8(32 + idLength);
  const offsets = counts.map((count, index) => {
    offset = align8(offset); const start = offset;
    offset += count * (index === 1 ? 4 : 8); return start;
  });
  const size = align8(offset);
  if (size > BINARY_GEOMETRY_MAX_BYTES - 16) fail();
  return { offsets, size };
}
function zeros(data: Uint8Array, from: number, to: number): void {
  for (let i = from; i < to; i++) if (data[i] !== 0) fail();
}

/** Views are valid only while the bounded input chunk is retained; callers copy to owned pages. */
export function* decodeBinaryGeometry(data: Uint8Array): Generator<BinaryGeometry> {
  if (data.byteLength < 16 || data.byteLength > BINARY_GEOMETRY_MAX_BYTES
    || magic.some((value, i) => data[i] !== value)) fail();
  const view = new DataView(data.buffer, data.byteOffset, data.byteLength);
  const count = view.getUint32(8, true);
  if (!count || count > Math.floor((data.length - 16) / 40) || view.getUint32(12, true)) fail();
  // IDs are fields, not whole text files: a leading U+FEFF is part of the identifier.
  const decoder = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true });
  let start = 16;
  for (let record = 0; record < count; record++) {
    if (start + 32 > data.length) fail();
    const size = view.getUint32(start, true), idLength = view.getUint32(start + 4, true);
    const counts = fields.map((_, i) => view.getUint32(start + 8 + i * 4, true));
    const expected = layout(counts, idLength);
    if (size !== expected.size || start + size > data.length || view.getUint32(start + 24, true)
      || view.getUint32(start + 28, true)) fail();
    const id = decoder.decode(data.subarray(start + 32, start + 32 + idLength));
    if (!validId(id)) fail();
    zeros(data, start + 32 + idLength, start + expected.offsets[0]);
    const arrays = fields.map((_, index) => {
      const offset = start + expected.offsets[index], length = counts[index], width = index === 1 ? 4 : 8;
      const next = index === 3 ? start + size : start + expected.offsets[index + 1];
      zeros(data, offset + length * width, next);
      if (littleEndian && (data.byteOffset + offset) % width === 0) {
        return index === 1 ? new Uint32Array(data.buffer, data.byteOffset + offset, length)
          : new Float64Array(data.buffer, data.byteOffset + offset, length);
      }
      // Unaligned caller buffers and big-endian hosts retain the specified little-endian meaning.
      const result = index === 1 ? new Uint32Array(length) : new Float64Array(length);
      for (let i = 0; i < length; i++) result[i] = index === 1 ? view.getUint32(offset + i * width, true) : view.getFloat64(offset + i * width, true);
      return result;
    });
    yield { id, positions: arrays[0] as Float64Array, indices: arrays[1] as Uint32Array,
      normals: arrays[2] as Float64Array, uv: arrays[3] as Float64Array };
    start += size;
  }
  if (start !== data.length) fail();
}

/** Used by the offline converter; plugin output is independently encoded in C#. */
export function encodeBinaryGeometry(records: readonly BinaryGeometry[]): Uint8Array {
  if (!records.length) fail();
  const encoder = new TextEncoder();
  const layouts = records.map(row => {
    if (!validId(row.id)) fail();
    const id = encoder.encode(row.id), counts = fields.map(field => row[field].length);
    if (new TextDecoder('utf-8', { fatal: true, ignoreBOM: true }).decode(id) !== row.id) fail();
    for (const field of ['positions', 'normals', 'uv'] as const) for (const value of row[field]) if (!Number.isFinite(value)) fail();
    for (const value of row.indices) if (value >= row.positions.length / 3) fail();
    return { id, counts, ...layout(counts, id.length) };
  });
  const total = 16 + layouts.reduce((sum, row) => sum + row.size, 0);
  if (total > BINARY_GEOMETRY_MAX_BYTES) fail();
  const data = new Uint8Array(total), view = new DataView(data.buffer);
  data.set(magic); view.setUint32(8, records.length, true);
  let start = 16;
  records.forEach((row, record) => {
    const info = layouts[record];
    view.setUint32(start, info.size, true); view.setUint32(start + 4, info.id.length, true);
    info.counts.forEach((count, i) => view.setUint32(start + 8 + i * 4, count, true));
    data.set(info.id, start + 32);
    fields.forEach((field, index) => {
      const values = row[field], offset = start + info.offsets[index], width = index === 1 ? 4 : 8;
      if (littleEndian) data.set(new Uint8Array(values.buffer, values.byteOffset, values.byteLength), offset);
      else for (let i = 0; i < values.length; i++) {
        if (index === 1) view.setUint32(offset + i * width, values[i], true);
        else view.setFloat64(offset + i * width, values[i], true);
      }
    });
    start += info.size;
  });
  return data;
}
