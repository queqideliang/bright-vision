/** Diagnostic measurements only. No timestamps are taken per vertex or parameter value. */
export interface ImportTimingSnapshot {
  elapsedMilliseconds: number;
  /** Sequential wall-clock phases. Their sum equals elapsedMilliseconds. */
  phaseMilliseconds: Record<string, number>;
  /** Nested measurements, not additional wall time; never add these to the phases. */
  operationMilliseconds: Record<string, number>;
  counters: Record<string, number>;
}

/**
 * 同一线程内的分阶段时钟。phase 是互斥的壁钟区间；operation 是其中的细分观察。
 * 不能把“解压/CRC”再加到已经包含它们的“几何读取”上，避免重复计算瓶颈。
 * 时钟不跨 Worker 比较；Worker 只回传持续时间，端到端时钟由主线程持有。
 */
export class ImportTimings {
  readonly now: () => number;
  private readonly startedAt: number;
  private phaseAt: number;
  private activePhase = 'initialization';
  private finishedAt: number | undefined;
  private readonly phases: Record<string, number> = Object.create(null);
  private readonly operations: Record<string, number> = Object.create(null);
  private readonly counts: Record<string, number> = Object.create(null);

  constructor(now = () => performance.now()) {
    this.now = now; this.startedAt = this.phaseAt = now();
  }
  phase(name: string): void {
    if (this.finishedAt !== undefined) return;
    const at = this.now();
    this.phases[this.activePhase] = (this.phases[this.activePhase] ?? 0) + Math.max(0, at - this.phaseAt);
    this.activePhase = name; this.phaseAt = at;
  }
  operation(name: string, milliseconds: number): void {
    this.operations[name] = (this.operations[name] ?? 0) + Math.max(0, milliseconds);
  }
  operationTotal(name: string): number { return this.operations[name] ?? 0; }
  count(name: string, value = 1): void { this.counts[name] = (this.counts[name] ?? 0) + value; }
  finish(): void {
    if (this.finishedAt !== undefined) return;
    this.phase(this.activePhase); this.finishedAt = this.phaseAt;
  }
  snapshot(): ImportTimingSnapshot {
    const at = this.finishedAt ?? this.now();
    const phases = { ...this.phases };
    if (this.finishedAt === undefined) phases[this.activePhase] = (phases[this.activePhase] ?? 0) + Math.max(0, at - this.phaseAt);
    return { elapsedMilliseconds: Math.max(0, at - this.startedAt), phaseMilliseconds: phases,
      operationMilliseconds: { ...this.operations }, counters: { ...this.counts } };
  }
}

export interface WorkerLoadTimings {
  worker: ImportTimingSnapshot;
  parse?: ImportTimingSnapshot;
}
