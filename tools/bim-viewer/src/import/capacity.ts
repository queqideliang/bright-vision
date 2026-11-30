import type { ArchiveLimits, ZipEntry } from './zip.ts';

export const MiB = 1024 ** 2;
export const GiB = 1024 ** 3;
export interface ModelLimits extends ArchiveLimits {
  components: number;
  records: number;
  metadataBytes?: number;
  /** Estimated CPU import/source/render working set; GPU buffers are tracked separately. */
  memoryBytes?: number;
  /** Estimated object/string working set; typed arrays are accounted separately. */
  heapBytes?: number;
}
export interface CapacitySettings {
  profile?: 'auto' | 'custom';
  compressedGiB?: number;
  uncompressedGiB?: number;
  memoryMiB?: number;
}
export interface CapacityHardware {
  totalMemoryBytes?: number;
  availableMemoryBytes?: number;
  heapLimitBytes?: number;
  rendererHeapLimitBytes?: number;
}
export interface ResolvedModelCapacity {
  limits: Readonly<ModelLimits>;
  memoryBudgetBytes: number;
  profile: 'auto' | 'custom';
  notes: string[];
}
export const MODEL_LIMITS: Readonly<ModelLimits> = Object.freeze({
  compressedBytes: 16 * GiB, uncompressedBytes: 128 * GiB, entryBytes: 16 * GiB,
  entries: 1_000_000, components: 2_000_000, records: 8_000_000,
  metadataBytes: 64 * MiB, memoryBytes: 4 * GiB, heapBytes: 2 * GiB,
});
export function formatCapacityBytes(value: number): string {
  if (value >= GiB) return `${Number((value / GiB).toFixed(2))} GiB`;
  if (value >= MiB) return `${Number((value / MiB).toFixed(2))} MiB`;
  return `${value} bytes`;
}
function object(value: unknown, name: string): void {
  if (!value || typeof value !== 'object' || Array.isArray(value)) throw new Error(`${name} 无效。`);
}
function bytes(value: unknown, name: string, maximum = Number.MAX_SAFE_INTEGER): number {
  if (typeof value !== 'number' || !Number.isSafeInteger(value) || value < 0 || value > maximum) throw new Error(`${name} 必须是范围内的非负安全整数。`);
  return value;
}
function setting(value: unknown, fallback: number, factor: number, maximum: number, name: string): number {
  if (value === undefined) return fallback;
  if (typeof value !== 'number' || !Number.isFinite(value) || value <= 0) throw new Error(`${name} 必须是正数。`);
  const result = value * factor;
  if (!Number.isSafeInteger(result) || result > maximum) throw new Error(`${name} 超出支持范围（${formatCapacityBytes(maximum)}）。`);
  return result;
}
/** Resolve the same serializable settings in the UI and again inside the Worker. */
export function resolveModelCapacity(settings: CapacitySettings = {}, hardware: CapacityHardware = {}): ResolvedModelCapacity {
  object(settings, '容量设置'); object(hardware, '硬件信息');
  const profile = settings.profile ?? 'auto';
  if (profile !== 'auto' && profile !== 'custom') throw new Error('容量配置模式无效。');
  for (const key of ['totalMemoryBytes', 'availableMemoryBytes', 'heapLimitBytes', 'rendererHeapLimitBytes'] as const) {
    if (hardware[key] !== undefined) bytes(hardware[key], key, 4096 * GiB);
  }
  const total = hardware.totalMemoryBytes;
  const available = hardware.availableMemoryBytes;
  const totalGiB = total === undefined ? undefined : Math.ceil(total / GiB);
  const automaticZipGiB = totalGiB === undefined ? 16 : totalGiB >= 256 ? 128 : totalGiB >= 128 ? 64
    : totalGiB >= 64 ? 32 : totalGiB >= 32 ? 16 : totalGiB >= 16 ? 8 : 4;
  if (total !== undefined && available !== undefined && available > total) throw new Error('可用内存不能大于总内存。');
  const notes = ['容量预算是数据工作集估计，不能保证操作系统、GPU 或 JavaScript 堆一定有足够内存；ZIP 大小不等于内存占用。'];
  const candidates = [total === undefined ? Infinity : total * 0.35, available === undefined ? Infinity : available * 0.6];
  let automatic = Math.min(...candidates);
  if (!Number.isFinite(automatic)) { automatic = MODEL_LIMITS.memoryBytes!; notes.push('未获得本机内存信息，使用 4 GiB 估算工作集预算。'); }
  automatic = Math.max(0, Math.floor(automatic / MiB) * MiB);
  const requested = profile === 'custom' ? setting(settings.memoryMiB, automatic, MiB, 1024 * GiB, '内存预算') : automatic;
  // A user may increase a budget, but not reserve memory that is currently unavailable.
  const memoryBudgetBytes = Math.floor(Math.min(requested, total === undefined ? Infinity : total * 0.6,
    available === undefined ? Infinity : available * 0.8));
  if (memoryBudgetBytes < requested) notes.push('所选内存预算已按本机当前可用内存下调。');
  const reportedHeap = Math.min(hardware.heapLimitBytes ?? Infinity, hardware.rendererHeapLimitBytes ?? Infinity);
  const heapBytes = Math.floor(Math.min(memoryBudgetBytes * 0.65, Number.isFinite(reportedHeap) ? reportedHeap * 0.65 : 2 * GiB));
  const limits = Object.freeze({ ...MODEL_LIMITS,
    compressedBytes: profile === 'custom' ? setting(settings.compressedGiB, MODEL_LIMITS.compressedBytes, GiB, 1024 * GiB, 'ZIP 上限') : automaticZipGiB * GiB,
    uncompressedBytes: profile === 'custom' ? setting(settings.uncompressedGiB, MODEL_LIMITS.uncompressedBytes, GiB, 8192 * GiB, '解压总量上限') : Math.max(32, automaticZipGiB * 8) * GiB,
    memoryBytes: memoryBudgetBytes, heapBytes,
  });
  validateModelLimits(limits);
  return { limits, memoryBudgetBytes, profile, notes };
}
/** Direct parser callers can deliberately lower limits; resolution must not overwrite them. */
export function validateModelLimits(limits: Readonly<ModelLimits>): void {
  object(limits, '模型容量限制');
  for (const key of ['compressedBytes', 'uncompressedBytes', 'entryBytes', 'entries', 'components', 'records', 'metadataBytes', 'memoryBytes', 'heapBytes'] as const) {
    if (limits[key] !== undefined) bytes(limits[key], key);
    else if (['compressedBytes', 'uncompressedBytes', 'entryBytes', 'entries', 'components', 'records'].includes(key)) throw new Error(`缺少容量限制 ${key}。`);
  }
}
export class ResourceCapacityError extends Error {
  constructor(kind: string, estimated: number, budget: number, where: string) {
    super(`${where}：${kind}估计 ${formatCapacityBytes(estimated)}，超过当前预算 ${formatCapacityBytes(budget)}。此估计含解码数据，不能按 ZIP 大小判断；请释放内存、调整容量设置或分包导出。`);
    this.name = 'ResourceCapacityError';
  }
}
/** Object layout estimates are intentionally approximate and never advertised as measured RAM. */
export function estimateJsonMemory(value: unknown, depth = 0): number {
  if (depth > 32) throw new Error('数据嵌套超过允许深度。');
  if (typeof value === 'string') return 24 + value.length * 2;
  if (value === null || typeof value !== 'object') return 8;
  let result = Array.isArray(value) ? 24 + value.length * 8 : 32;
  if (Array.isArray(value)) { for (const item of value) result += estimateJsonMemory(item, depth + 1); }
  else { for (const [key, item] of Object.entries(value)) result += 32 + key.length * 2 + estimateJsonMemory(item, depth + 1); }
  return result;
}
export class ImportMemoryBudget {
  private retained = 0;
  private objects = 0;
  private readonly limits: Readonly<ModelLimits>;
  constructor(limits: Readonly<ModelLimits>) { this.limits = limits; }
  check(extra: number, where: string, objectExtra = 0): void {
    const budget = this.limits.memoryBytes ?? MODEL_LIMITS.memoryBytes!;
    const heap = this.limits.heapBytes ?? MODEL_LIMITS.heapBytes!;
    if (!Number.isSafeInteger(extra) || extra < 0 || !Number.isSafeInteger(objectExtra) || objectExtra < 0) throw new Error('内存估计值无效。');
    if (this.retained + extra > budget) throw new ResourceCapacityError('工作集内存', this.retained + extra, budget, where);
    if (this.objects + objectExtra > heap) throw new ResourceCapacityError('对象与字符串内存', this.objects + objectExtra, heap, where);
  }
  reserve(bytes: number, where: string, objectBytes = 0): void {
    this.check(bytes, where, objectBytes); this.retained += bytes; this.objects += objectBytes;
  }
  /** Account a bounded decode buffer while persistent typed pages are allocated alongside it. */
  temporary(bytes: number, where: string): () => void {
    this.reserve(bytes, where); let active = true;
    return () => { if (active) { this.retained -= bytes; active = false; } };
  }
  preflight(entries: readonly ZipEntry[], prefix: string): void {
    let estimate = 0;
    for (const entry of entries) {
      if (!entry.name.startsWith(prefix)) continue;
      const name = entry.name.slice(prefix.length);
      // Only a screening estimate: decimal precision and shared instances change the real ratio.
      const factor = /^geometries\//u.test(name) ? 0.35 : /^(nodes|components)\//u.test(name) ? 1
        : /^(properties|materials|parameterDictionary)\//u.test(name) ? 1.5 : /^texture\//u.test(name) ? 2 : 0;
      estimate += Math.ceil(entry.originalSize * factor);
    }
    this.check(estimate, '目录预检（近似值）');
  }
}
