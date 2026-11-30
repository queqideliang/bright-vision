const path = require('node:path');
const { open } = require('node:fs/promises');
const { randomUUID } = require('node:crypto');
const { DEFAULT_MODEL_BYTES, HARD_TRANSPORT_BYTES, transportLimits } = require('./system-capacity.cjs');
const MAX_MODEL_BYTES = DEFAULT_MODEL_BYTES;

function modelArgument(argv) {
  const positions = argv.flatMap((arg, index) => arg === '--open-model' ? [index] : []);
  if (!positions.length) return null;
  const index = positions[0];
  if (positions.length !== 1 || index + 2 !== argv.length || !path.isAbsolute(argv[index + 1]))
    throw new Error('本地打开需要一个完整的模型 ZIP 路径。');
  const file = argv[index + 1];
  if (file.includes('\0') || path.extname(file).toLowerCase() !== '.zip') throw new Error('本地打开仅接受模型 ZIP，不支持直接读取 RVT。');
  return path.normalize(file);
}

// Launch arguments are an explicit native file grant. Apply only the transport
// ceiling here; the renderer/worker enforce the user's saved capacity profile.
function inspectLaunchModel(file) {
  return inspectLocalModel(file, { maxModelBytes: HARD_TRANSPORT_BYTES });
}

async function inspectLocalModel(file, options) {
  const { maxModelBytes } = transportLimits(options);
  const handle = await open(file, 'r');
  try {
    const info = await handle.stat();
    if (!info.isFile() || !Number.isSafeInteger(info.size) || info.size < 22 || info.size > maxModelBytes)
      throw new Error(`请选择不超过本次容量上限（${(maxModelBytes / 1024 ** 3).toFixed(2)} GiB）的有效模型 ZIP。`);
    const header = Buffer.alloc(4);
    const { bytesRead } = await handle.read(header, 0, 4, 0);
    if (bytesRead !== 4 || ![0x04034b50, 0x06054b50, 0x08074b50].includes(header.readUInt32LE())) throw new Error('文件不是有效的 ZIP 模型包。');
    return { id: randomUUID(), path: file, name: path.basename(file), size: info.size, maxModelBytes,
      snapshot: { size: info.size, mtimeMs: info.mtimeMs, dev: info.dev, ino: info.ino } };
  } finally { await handle.close(); }
}

// Only the native launch arguments grant access; the renderer cannot request a path.
function createModelHandoff({ publish, notify, reportError, inspect = inspectLocalModel }) {
  let pending = null;
  let serial = 0;
  return {
    async accept(argv) {
      const request = ++serial;
      try {
        const file = modelArgument(argv);
        if (!file) return;
        const model = await inspect(file);
        if (request !== serial) return;
        pending = publish(model);
        notify();
      } catch (error) { if (request === serial) reportError(error.message); }
    },
    take() { const model = pending; pending = null; return model; },
  };
}
module.exports = { modelArgument, inspectLocalModel, inspectLaunchModel, createModelHandoff, MAX_MODEL_BYTES };
