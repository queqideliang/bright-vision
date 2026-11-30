/** Times are milliseconds since this viewer load started, except startedAt. */
export interface ModelLoadTimings {
  startedAt: number;
  boundsReady: number | null;
  firstBatchAttached: number | null;
  firstModelDraw: number | null;
  firstModelDrawBatches: number | null;
  sceneReady: number | null;
  batchesAttached: number;
  /** Batch build is synchronous CPU work. Yield wait includes rendering and
   * other event-loop work; it must not be added to renderCpuMilliseconds. */
  work?: {
    batchBuildMilliseconds: number;
    batchYieldMilliseconds: number;
    batchYields: number;
    renderCpuMilliseconds: number;
    renderFrames: number;
  };
}

/** Records draw submission, not GPU completion or compositor presentation. */
export class ModelLoadProgress {
  private readonly timings: ModelLoadTimings;
  private active = true;
  private drawing = false;
  private frameHasModel = false;
  private readonly onChange?: (timings: ModelLoadTimings) => void;
  private readonly now: () => number;
  private readonly work = { batchBuildMilliseconds: 0, batchYieldMilliseconds: 0,
    batchYields: 0, renderCpuMilliseconds: 0, renderFrames: 0 };

  constructor(
    onChange?: (timings: ModelLoadTimings) => void,
    now = () => performance.now(),
  ) {
    this.onChange = onChange;
    this.now = now;
    this.timings = { startedAt: now(), boundsReady: null, firstBatchAttached: null,
      firstModelDraw: null, firstModelDrawBatches: null, sceneReady: null, batchesAttached: 0 };
  }

  boundsReady(): void {
    if (!this.active || this.timings.boundsReady !== null) return;
    this.timings.boundsReady = this.elapsed();
    this.publish();
  }

  batchAttached(): void {
    if (!this.active) return;
    this.timings.batchesAttached++;
    if (this.timings.firstBatchAttached !== null) return;
    this.timings.firstBatchAttached = this.elapsed();
    this.publish();
  }

  /** Called only by a real BIM mesh's onAfterRender, never helpers or ghosts. */
  modelDrawn(): void {
    if (this.active && this.drawing) this.frameHasModel = true;
  }

  batchBuilt(milliseconds: number): void {
    if (this.active && this.timings.sceneReady === null) this.work.batchBuildMilliseconds += milliseconds;
  }

  batchYielded(milliseconds: number): void {
    if (!this.active || this.timings.sceneReady !== null) return;
    this.work.batchYieldMilliseconds += milliseconds;
    this.work.batchYields++;
  }

  renderFrame(draw: () => void): void {
    const measure = this.active && this.timings.sceneReady === null;
    const started = measure ? this.now() : 0;
    this.frameHasModel = false;
    this.drawing = true;
    try {
      draw();
    } finally {
      this.drawing = false;
      if (measure && this.active) {
        this.work.renderCpuMilliseconds += this.now() - started;
        this.work.renderFrames++;
      }
    }
    // A render that threw, an empty scene, or a cancelled load cannot emit this.
    if (!this.active || !this.frameHasModel || this.timings.firstModelDraw !== null) return;
    this.timings.firstModelDraw = this.elapsed();
    this.timings.firstModelDrawBatches = this.timings.batchesAttached;
    this.publish();
  }

  sceneReady(): void {
    if (!this.active || this.timings.sceneReady !== null) return;
    this.timings.sceneReady = this.elapsed();
    this.publish();
  }

  cancel(): void { this.active = false; }

  private elapsed(): number { return this.now() - this.timings.startedAt; }
  private publish(): void { this.onChange?.({ ...this.timings, work: { ...this.work } }); }
}
