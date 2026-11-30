import type { ImportMemoryBudget } from './capacity.ts';
import { QUANTITY_KEYS, type QuantitySnapshot } from '../quantities.ts';

interface CacheEntry {
  key: string;
  value: unknown;
  bytes: number;
  previous?: CacheEntry;
  next?: CacheEntry;
}

/** Bounded hash-consing of immutable imported JSON, scoped to one model load. */
export class SharedJson {
  private readonly cache = new Map<string, CacheEntry>();
  private oldest?: CacheEntry;
  private newest?: CacheEntry;
  private readonly counted = new WeakSet<object>();
  private readonly signedZeroGraphs = new WeakSet<object>();
  private cacheBytes = 0;
  private chargedCacheBytes = 0;
  private readonly memory: ImportMemoryBudget;
  private readonly maximumCacheBytes: number;

  constructor(memory: ImportMemoryBudget, maximumCacheBytes = 16 * 1024 ** 2) {
    this.memory = memory; this.maximumCacheBytes = maximumCacheBytes;
  }

  /** 从访问顺序链中取出，Map 中的键无需删除或重新插入。 */
  private unlink(entry: CacheEntry): void {
    if (entry.previous) entry.previous.next = entry.next;
    else this.oldest = entry.next;
    if (entry.next) entry.next.previous = entry.previous;
    else this.newest = entry.previous;
    entry.previous = undefined; entry.next = undefined;
  }

  private append(entry: CacheEntry): void {
    entry.previous = this.newest;
    if (this.newest) this.newest.next = entry;
    else this.oldest = entry;
    this.newest = entry;
  }

  private shared<T>(key: string, value: T): T {
    const cached = this.cache.get(key);
    if (cached !== undefined) {
      // 旧逻辑每次命中都 delete/set，淘汰时再从 Map.keys().next() 找队首。
      // 持续命中/淘汰会积累已删除槽位；大模型数量快照在这条路径上反复扫描。
      // Map 现在只负责按键查找；双向链维护同样的 LRU 次序，命中移动及淘汰均为 O(1)。
      if (cached !== this.newest) { this.unlink(cached); this.append(cached); }
      return cached.value as T;
    }
    // 在原缓存估计上另计 key 引用和前后链接/对象槽位，不能以优化之名扩大内存预算。
    const bytes = key.length * 2 + 128;
    if (bytes > this.maximumCacheBytes) return value;
    while (this.cacheBytes + bytes > this.maximumCacheBytes) {
      const oldest = this.oldest!;
      this.unlink(oldest); this.cache.delete(oldest.key); this.cacheBytes -= oldest.bytes;
    }
    const needed = this.cacheBytes + bytes;
    // Reused cache slots do not grow retained memory. Previously interned groups
    // remain charged through their model references after an LRU key is evicted.
    if (needed > this.chargedCacheBytes) {
      this.memory.reserve(needed - this.chargedCacheBytes, '属性共享缓存', needed - this.chargedCacheBytes);
      this.chargedCacheBytes = needed;
    }
    const entry: CacheEntry = { key, value, bytes };
    this.cache.set(key, entry); this.append(entry); this.cacheBytes = needed; return value;
  }

  intern<T>(value: T): T {
    if (typeof value === 'string') {
      return value.length <= 4096 ? this.shared(`s:${value}`, value) : value;
    }
    if (!value || typeof value !== 'object') return value;
    const result: unknown[] | Record<string, unknown> = Array.isArray(value) ? [] : Object.create(null);
    let containsSignedZero = false;
    if (Array.isArray(value)) for (const item of value) {
      const child = this.intern(item);
      if (Object.is(child, -0) || (child !== null && typeof child === 'object' && this.signedZeroGraphs.has(child))) containsSignedZero = true;
      (result as unknown[]).push(child);
    } else for (const [key, item] of Object.entries(value)) {
      const child = this.intern(item);
      if (Object.is(child, -0) || (child !== null && typeof child === 'object' && this.signedZeroGraphs.has(child))) containsSignedZero = true;
      (result as Record<string, unknown>)[this.intern(key)] = child;
    }
    // JSON.stringify 将 -0 写成 0；这类对象不能用其文本摘要合并，否则原始参数
    // 数值的符号会取决于读取顺序。沿已有递归传播标记，避免额外遍历整棵属性树。
    if (containsSignedZero) { this.signedZeroGraphs.add(result); return result as T; }
    const key = JSON.stringify(result);
    if (key.length > 2048) return result as T;
    return this.shared(`o:${key}`, result) as T;
  }

  /** parseQuantitySnapshot owns these fresh objects and has already normalized the fixed metric schema. */
  internQuantity(snapshot: QuantitySnapshot): QuantitySnapshot {
    const source = snapshot.sourceElement;
    source.documentScope = this.intern(source.documentScope);
    source.linkInstanceScope = this.intern(source.linkInstanceScope);
    const sourceKey = JSON.stringify([source.uniqueId, source.elementId, source.documentScope, source.linkInstanceScope]);
    snapshot.sourceElement = this.shared('q:source:' + sourceKey, source);

    const metricKeys = [];
    for (const field of QUANTITY_KEYS) {
      const metric = snapshot.metrics[field];
      // The unit and Revit parameter are fixed for this field. The status and issue
      // come from the normalizer. Preserve the one number that String converts ambiguously.
      const value = Object.is(metric.value, -0) ? '-0' : String(metric.value);
      const key = field + ':' + metric.status + ':' + value + ':' + (metric.issue ?? '');
      snapshot.metrics[field] = this.shared('q:value:' + key, metric);
      metricKeys.push(key);
    }
    const groupKey = metricKeys.join('|');
    snapshot.metrics = this.shared('q:metrics:' + groupKey, snapshot.metrics);
    return this.shared('q:snapshot:' + sourceKey + groupKey, snapshot);
  }

  /** Shared groups/metrics are charged once; each containing field still has its own slot. */
  reserve(value: unknown, where: string, overhead = 0): void {
    const visit = (item: unknown): number => {
      if (typeof item === 'string') return 24 + item.length * 2;
      if (!item || typeof item !== 'object') return 8;
      if (this.counted.has(item)) return 0;
      this.counted.add(item);
      if (Array.isArray(item)) return 24 + item.length * 8 + item.reduce((sum, child) => sum + visit(child), 0);
      let bytes = 32;
      for (const [key, child] of Object.entries(item)) bytes += 32 + key.length * 2 + visit(child);
      return bytes;
    };
    // Only this normalized graph remains alive. The raw JSON/normalization
    // temporary is checked by the parser before each record, not retained again
    // for every earlier record. Worker destination heaps are separate isolates.
    const bytes = visit(value) + overhead;
    this.memory.reserve(bytes, where, bytes);
  }
}
