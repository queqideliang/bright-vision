import type { ImportMemoryBudget } from './capacity.ts';

/** Allocate directly into transferable pages, avoiding a second model-sized packing copy. */
export class TypedPages<T extends Float32Array | Uint32Array | Int32Array | Float64Array> {
  private page: T;
  private used = 0;
  private readonly create: (length: number) => T;
  private readonly memory: ImportMemoryBudget;
  private readonly pageBytes: number;
  private readonly label: string;
  constructor(
    create: (length: number) => T,
    memory: ImportMemoryBudget,
    pageBytes = 4 * 1024 ** 2,
    label = '几何与矩阵',
  ) { this.create = create; this.memory = memory; this.pageBytes = pageBytes; this.label = label; this.page = create(0); }

  copy(source: ArrayLike<number>): T {
    const bytesPerElement = this.page.BYTES_PER_ELEMENT;
    if (source.length === 0) return this.create(0);
    if (source.length > this.pageBytes / bytesPerElement) {
      this.memory.reserve(source.length * bytesPerElement, `${this.label}缓冲`);
      const result = this.create(source.length); result.set(source); return result;
    }
    if (this.used + source.length > this.page.length) {
      this.memory.reserve(this.pageBytes, `${this.label}缓冲页`);
      this.page = this.create(this.pageBytes / bytesPerElement); this.used = 0;
    }
    const result = this.page.subarray(this.used, this.used + source.length) as T;
    result.set(source); this.used += source.length; return result;
  }
}
