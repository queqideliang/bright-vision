const os = require('node:os');
const MiB = 1024 ** 2;
const GiB = 1024 ** 3;
const DEFAULT_MODEL_BYTES = 16 * GiB;
const DEFAULT_ARCHIVE_BYTES = 128 * GiB;
const HARD_TRANSPORT_BYTES = 1024 * GiB;
const MAX_RANGE_BYTES = 128 * MiB;

function byteLimit(value, fallback, label) {
  const result = value === undefined ? fallback : value;
  if (!Number.isSafeInteger(result) || result < 22 || result > HARD_TRANSPORT_BYTES)
    throw new Error(`${label}必须是 22 bytes 至 1 TiB 之间的安全整数。`);
  return result;
}

function transportLimits(options = {}) {
  if (!options || typeof options !== 'object' || Array.isArray(options)) throw new Error('模型容量设置无效。');
  return {
    maxModelBytes: byteLimit(options.maxModelBytes, DEFAULT_MODEL_BYTES, '模型容量'),
    maxArchiveBytes: byteLimit(options.maxArchiveBytes, DEFAULT_ARCHIVE_BYTES, '外层包容量'),
  };
}

function requestedRendererHeapBytes(totalMemoryBytes = os.totalmem()) {
  if (!Number.isSafeInteger(totalMemoryBytes) || totalMemoryBytes <= 0) return GiB;
  // This is a requested V8 setting, never a claim that the runtime accepted it.
  return totalMemoryBytes >= 56 * GiB ? 16 * GiB : totalMemoryBytes >= 28 * GiB ? 8 * GiB
    : totalMemoryBytes >= 14 * GiB ? 4 * GiB : totalMemoryBytes >= 6 * GiB ? 2 * GiB : GiB;
}

function systemCapacity({ totalMemoryBytes = os.totalmem(), availableMemoryBytes = os.freemem(),
  rendererHeapLimitBytes = null, requestedHeapBytes = requestedRendererHeapBytes(totalMemoryBytes) } = {}) {
  const physical = value => Number.isSafeInteger(value) && value >= 0 ? value : 0;
  totalMemoryBytes = physical(totalMemoryBytes);
  availableMemoryBytes = Math.min(totalMemoryBytes, physical(availableMemoryBytes));
  const observed = Number.isSafeInteger(rendererHeapLimitBytes) && rendererHeapLimitBytes > 0 ? rendererHeapLimitBytes : null;
  const requested = physical(requestedHeapBytes);
  const ceiling = Math.min(observed ?? 3 * GiB, requested || GiB, totalMemoryBytes / 4, availableMemoryBytes / 2);
  return {
    totalMemoryBytes, availableMemoryBytes, freeMemoryBytes: availableMemoryBytes,
    requestedRendererHeapBytes: requested,
    ...(observed === null ? {} : { rendererHeapLimitBytes: observed, heapLimitBytes: observed }),
    rendererHeapMeasurement: observed === null ? 'unavailable' : 'performance.memory.jsHeapSizeLimit',
    recommendedHeapBudgetBytes: Math.max(0, Math.floor(ceiling * 0.65 / MiB) * MiB),
    transport: { defaultModelBytes: DEFAULT_MODEL_BYTES, defaultArchiveBytes: DEFAULT_ARCHIVE_BYTES,
      hardModelBytes: HARD_TRANSPORT_BYTES, hardArchiveBytes: HARD_TRANSPORT_BYTES, maxRangeBytes: MAX_RANGE_BYTES },
  };
}

module.exports = { DEFAULT_MODEL_BYTES, DEFAULT_ARCHIVE_BYTES, HARD_TRANSPORT_BYTES, MAX_RANGE_BYTES,
  transportLimits, requestedRendererHeapBytes, systemCapacity };
