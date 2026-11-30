export interface ImageDimensions { width: number; height: number; pixels: number; format: 'png' | 'jpeg' | 'webp' }
/** Read dimensions from supported image headers without decoding pixels or creating an image. */
export function imageDimensions(bytes: Uint8Array): ImageDimensions {
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const text = (offset: number, value: string) => offset + value.length <= bytes.length && [...value].every((char, index) => bytes[offset + index] === char.charCodeAt(0));
  const result = (width: number, height: number, format: ImageDimensions['format']): ImageDimensions => {
    const pixels = width * height;
    if (!Number.isSafeInteger(pixels * 16) || width < 1 || height < 1) throw new Error('图片尺寸无效或超过安全数值范围。');
    return { width, height, pixels, format };
  };
  if (bytes.length >= 33 && bytes[0] === 137 && text(1, 'PNG\r\n\x1a\n') && view.getUint32(8) === 13 && text(12, 'IHDR'))
    return result(view.getUint32(16), view.getUint32(20), 'png');
  if (bytes.length >= 4 && bytes[0] === 0xff && bytes[1] === 0xd8) {
    let at = 2;
    while (at + 3 < bytes.length) {
      if (bytes[at++] !== 0xff) break;
      while (bytes[at] === 0xff) at++;
      const marker = bytes[at++];
      if (marker === undefined || marker === 0xda || marker === 0xd9) break;
      if (marker === 0x01 || (marker >= 0xd0 && marker <= 0xd7)) continue;
      if (at + 2 > bytes.length) break;
      const length = view.getUint16(at);
      if (length < 2 || at + length > bytes.length) break;
      if (marker >= 0xc0 && marker <= 0xcf && ![0xc4, 0xc8, 0xcc].includes(marker)) {
        if (length < 8) break;
        return result(view.getUint16(at + 5), view.getUint16(at + 3), 'jpeg');
      }
      at += length;
    }
  }
  if (bytes.length >= 20 && text(0, 'RIFF') && text(8, 'WEBP')) {
    const end = view.getUint32(4, true) + 8;
    if (end <= bytes.length) for (let at = 12; at + 8 <= end;) {
      const size = view.getUint32(at + 4, true), data = at + 8, next = data + size + (size & 1);
      if (next > end) break;
      if (text(at, 'VP8X') && size >= 10) {
        const u24 = (position: number) => bytes[position]! + bytes[position + 1]! * 256 + bytes[position + 2]! * 65536;
        return result(1 + u24(data + 4), 1 + u24(data + 7), 'webp');
      }
      if (text(at, 'VP8L') && size >= 5 && bytes[data] === 0x2f) {
        const bits = view.getUint32(data + 1, true);
        if (bits >>> 29) break;
        return result((bits & 0x3fff) + 1, ((bits >>> 14) & 0x3fff) + 1, 'webp');
      }
      if (text(at, 'VP8 ') && size >= 10 && !(bytes[data]! & 1) && bytes[data + 3] === 0x9d && bytes[data + 4] === 1 && bytes[data + 5] === 0x2a)
        return result(view.getUint16(data + 6, true) & 0x3fff, view.getUint16(data + 8, true) & 0x3fff, 'webp');
      at = next;
    }
  }
  throw new Error('无法识别 PNG、JPEG 或 WebP 图片尺寸，已停止加载以避免无界解码。');
}
