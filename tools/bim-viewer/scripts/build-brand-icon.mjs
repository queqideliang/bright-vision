import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { mkdir, writeFile } from 'node:fs/promises';
import { createPixels } from './brand-design.mjs';

// Same architectural aperture geometry as the generated Revit BrandPixels.cs.
export function createBrandPixels(size) {
  if (![16, 32, 48, 64, 128, 256].includes(size)) throw new Error('Unsupported BV icon size.');
  return createPixels('app', size);
}
export function createBrandIcon() {
  const sizes = [16, 32, 48, 64, 128, 256], header = Buffer.alloc(6 + 16 * sizes.length), images = [];
  header.writeUInt16LE(1, 2); header.writeUInt16LE(sizes.length, 4);
  let offset = header.length;
  sizes.forEach((size, index) => {
    const rgba = createBrandPixels(size), maskStride = Math.ceil(size / 32) * 4, bitmap = Buffer.alloc(40 + rgba.length + size * maskStride);
    bitmap.writeUInt32LE(40, 0); bitmap.writeInt32LE(size, 4); bitmap.writeInt32LE(size * 2, 8);
    bitmap.writeUInt16LE(1, 12); bitmap.writeUInt16LE(32, 14); bitmap.writeUInt32LE(rgba.length, 20);
    for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) {
      const source = (y * size + x) * 4, target = 40 + ((size - y - 1) * size + x) * 4;
      bitmap[target] = rgba[source + 2]; bitmap[target + 1] = rgba[source + 1]; bitmap[target + 2] = rgba[source]; bitmap[target + 3] = rgba[source + 3];
      if (!rgba[source + 3]) bitmap[40 + rgba.length + (size - y - 1) * maskStride + Math.floor(x / 8)] |= 0x80 >> (x % 8);
    }
    const entry = 6 + index * 16; header[entry] = header[entry + 1] = size === 256 ? 0 : size;
    header.writeUInt16LE(1, entry + 4); header.writeUInt16LE(32, entry + 6);
    header.writeUInt32LE(bitmap.length, entry + 8); header.writeUInt32LE(offset, entry + 12);
    images.push(bitmap); offset += bitmap.length;
  });
  return Buffer.concat([header, ...images]);
}
if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const output = fileURLToPath(new URL('../electron/assets/bv.ico', import.meta.url));
  const bytes = createBrandIcon();
  await mkdir(path.dirname(output), { recursive: true }); await writeFile(output, bytes);
  console.log('Built Bright Vision architectural icon (six Windows sizes).');
}
