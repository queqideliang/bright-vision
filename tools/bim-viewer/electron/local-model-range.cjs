const { open } = require('node:fs/promises');
const { Readable } = require('node:stream');
const { HARD_TRANSPORT_BYTES, MAX_RANGE_BYTES } = require('./system-capacity.cjs');

function byteRange(header, size) {
  if (!Number.isSafeInteger(size) || size < 22 || size > HARD_TRANSPORT_BYTES) return null;
  const match = /^bytes=(\d+)-(\d+)$/.exec(header || '');
  if (!match) return null;
  const start = Number(match[1]), end = Number(match[2]);
  if (!Number.isSafeInteger(start) || !Number.isSafeInteger(end) || start < 0 || end < start || end >= size) return null;
  const length = end - start + 1;
  return length <= MAX_RANGE_BYTES ? { start, end, length } : null;
}

// The caller supplies an opaque, already-authorized main-process model record.
// This function never takes a path from a URL or renderer request payload.
async function modelRangeResponse(model, request) {
  const range = byteRange(request.headers.get('Range'), model.size);
  if (!range) return new Response('Invalid range', { status: 416 });
  let handle, streaming = false;
  try {
    handle = await open(model.path, 'r');
    const current = await handle.stat();
    const original = model.snapshot;
    if (!current.isFile() || current.size !== model.size || (original &&
        ['size', 'mtimeMs', 'dev', 'ino'].some(key => current[key] !== original[key])))
      return new Response('Model changed; reopen the file', { status: 409 });
    const headers = { 'Content-Type': 'application/octet-stream', 'Content-Length': String(range.length),
      'Content-Range': `bytes ${range.start}-${range.end}/${model.size}`, 'Accept-Ranges': 'bytes' };
    if (request.method === 'HEAD') return new Response(null, { status: 206, headers });
    const stream = handle.createReadStream({ start: range.start, end: range.end, autoClose: true });
    streaming = true;
    return new Response(Readable.toWeb(stream), { status: 206, headers });
  } catch {
    return new Response('Model unavailable; reopen the file', { status: 404 });
  } finally {
    if (handle && !streaming) await handle.close();
  }
}
module.exports = { byteRange, modelRangeResponse };
