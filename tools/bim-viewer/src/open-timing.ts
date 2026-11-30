import type { WorkerLoadTimings } from './import/load-timing.ts';
import type { ModelLoadTimings } from './viewer/load-progress.ts';

export interface ModelOpenTimingSnapshot {
  version: 2;
  loadId: number;
  requestedAt: number;
  presentationStartedAt: number | null;
  scope: string;
  milestones: Record<string, number>;
  workerSegments: { ordinal: number; dispatched: number; received: number | null; timings?: WorkerLoadTimings }[];
  choiceWaitMilliseconds: number;
  firstModelDraw: number | null;
  fullyInteractive: number | null;
  presentationFirstModelDraw: number | null;
  presentationFullyInteractive: number | null;
  viewer: ModelLoadTimings | null;
}

/** 主线程从 openFile 入口计时；首帧表示真实模型 draw 提交，不冒称 GPU/合成器完成。 */
export class ModelOpenTiming {
  private readonly state: ModelOpenTimingSnapshot;
  private readonly now: () => number;
  private choiceAt: number | null = null;
  constructor(loadId: number, requestedAt: number, now = () => performance.now()) {
    this.now = now;
    this.state = { version: 2, loadId, requestedAt, presentationStartedAt: null,
      scope: 'openFile entry to milestones; includes capacity lookup, archive work, Worker handoff and presentation; excludes native file chooser/application startup',
      milestones: Object.create(null), workerSegments: [], choiceWaitMilliseconds: 0, firstModelDraw: null,
      fullyInteractive: null, presentationFirstModelDraw: null, presentationFullyInteractive: null, viewer: null };
  }
  mark(name: string, at = this.now()): void {
    if (this.state.milestones[name] === undefined) this.state.milestones[name] = Math.max(0, at - this.state.requestedAt);
  }
  dispatchWorker(): number {
    const ordinal = this.state.workerSegments.length;
    this.state.workerSegments.push({ ordinal, dispatched: Math.max(0, this.now() - this.state.requestedAt), received: null });
    this.mark('workerDispatched'); return ordinal;
  }
  workerReceived(ordinal: number, timings?: WorkerLoadTimings, complete = true): void {
    const segment = this.state.workerSegments[ordinal];
    if (!segment) return;
    if (timings) segment.timings = timings;
    if (complete) { segment.received = Math.max(0, this.now() - this.state.requestedAt); this.mark('modelReceived'); }
  }
  beginChoice(): void { if (this.choiceAt === null) this.choiceAt = this.now(); }
  endChoice(): void {
    if (this.choiceAt === null) return;
    this.state.choiceWaitMilliseconds += Math.max(0, this.now() - this.choiceAt); this.choiceAt = null;
  }
  beginPresentation(): void {
    if (this.state.presentationStartedAt !== null) return;
    this.state.presentationStartedAt = this.now(); this.mark('presentationStarted', this.state.presentationStartedAt);
  }
  viewerChanged(timings: ModelLoadTimings): void {
    this.state.viewer = { ...timings };
    if (timings.firstModelDraw !== null && this.state.firstModelDraw === null) {
      const at = timings.startedAt + timings.firstModelDraw;
      this.state.firstModelDraw = Math.max(0, at - this.state.requestedAt);
      this.state.presentationFirstModelDraw = this.state.presentationStartedAt === null ? null : Math.max(0, at - this.state.presentationStartedAt);
      this.mark('firstModelDrawSubmitted', at);
    }
    if (timings.boundsReady !== null) this.mark('viewerBoundsReady', timings.startedAt + timings.boundsReady);
    if (timings.sceneReady !== null) this.mark('viewerSceneReady', timings.startedAt + timings.sceneReady);
  }
  interactive(): void {
    if (this.state.fullyInteractive !== null) return;
    const at = this.now(); this.mark('fullyInteractive', at);
    this.state.fullyInteractive = Math.max(0, at - this.state.requestedAt);
    this.state.presentationFullyInteractive = this.state.presentationStartedAt === null ? null : Math.max(0, at - this.state.presentationStartedAt);
  }
  snapshot(): ModelOpenTimingSnapshot {
    return { ...this.state, milestones: { ...this.state.milestones },
      workerSegments: this.state.workerSegments.map(segment => ({ ...segment })),
      choiceWaitMilliseconds: this.state.choiceWaitMilliseconds + (this.choiceAt === null ? 0 : Math.max(0, this.now() - this.choiceAt)) };
  }
}
