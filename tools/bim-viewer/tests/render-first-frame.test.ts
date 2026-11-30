import test from 'node:test';
import assert from 'node:assert/strict';
import { Box3, Group, MeshPhongMaterial, PerspectiveCamera, Vector3 } from 'three';
import { createDemoModel } from '../src/demo.ts';
import { ModelViewer } from '../src/viewer/model-viewer.ts';
import { ModelLoadProgress } from '../src/viewer/load-progress.ts';
import type { ModelLoadTimings } from '../src/viewer/load-progress.ts';

test('first model draw requires a successful real model render and is recorded once', () => {
  let time = 100;
  const events: ModelLoadTimings[] = [];
  const progress = new ModelLoadProgress(event => events.push(event), () => time);
  time = 110;
  progress.boundsReady();
  time = 120;
  progress.batchAttached();
  progress.modelDrawn(); // Outside a renderer frame does not count.
  progress.renderFrame(() => {}); // Helpers / an empty scene do not count.
  assert.equal(events.at(-1)?.firstModelDraw, null);
  assert.throws(() => progress.renderFrame(() => {
    progress.modelDrawn();
    throw new Error('context failure');
  }), /context failure/);
  assert.equal(events.at(-1)?.firstModelDraw, null);
  time = 130;
  progress.renderFrame(() => progress.modelDrawn());
  assert.equal(events.at(-1)?.firstModelDraw, 30);
  assert.equal(events.at(-1)?.firstModelDrawBatches, 1);
  time = 140;
  progress.batchAttached();
  progress.renderFrame(() => progress.modelDrawn());
  progress.sceneReady();
  assert.equal(events.at(-1)?.firstModelDraw, 30);
  assert.equal(events.at(-1)?.sceneReady, 40);
  assert.equal(events.at(-1)?.batchesAttached, 2);
  assert.equal(events[0]?.batchesAttached, 0); // Published snapshots are stable.
});

test('cancelled draw callbacks cannot publish into a replacement load', () => {
  const oldEvents: ModelLoadTimings[] = [];
  const old = new ModelLoadProgress(event => oldEvents.push(event), () => 0);
  old.batchAttached();
  old.cancel();
  old.renderFrame(() => old.modelDrawn());
  old.sceneReady();
  old.batchAttached();
  assert.equal(oldEvents.length, 1);
  assert.equal(oldEvents[0]?.firstModelDraw, null);
  const nextEvents: ModelLoadTimings[] = [];
  const next = new ModelLoadProgress(event => nextEvents.push(event), () => 10);
  next.renderFrame(() => old.modelDrawn());
  assert.equal(nextEvents.length, 0);
  next.batchAttached();
  next.renderFrame(() => next.modelDrawn());
  assert.equal(nextEvents.at(-1)?.firstModelDraw, 0);
});

test('a hidden view may become scene-ready before its first actual draw', () => {
  let time = 0;
  const events: ModelLoadTimings[] = [];
  const progress = new ModelLoadProgress(event => events.push(event), () => time);
  progress.batchAttached();
  time = 50;
  progress.sceneReady();
  assert.equal(events.at(-1)?.firstModelDraw, null);
  time = 200;
  progress.renderFrame(() => progress.modelDrawn());
  assert.equal(events.at(-1)?.sceneReady, 50);
  assert.equal(events.at(-1)?.firstModelDraw, 200);
});

test('load work counters preserve snapshots and stop at scene readiness', () => {
  let time = 0;
  const events: ModelLoadTimings[] = [];
  const progress = new ModelLoadProgress(event => events.push(event), () => time);
  progress.batchAttached();
  const first = events[0]!;
  progress.batchBuilt(7);
  time = 10;
  progress.renderFrame(() => { time = 13; progress.modelDrawn(); });
  progress.batchYielded(8); // Includes the 3 ms render; these are not additive.
  time = 20;
  progress.sceneReady();
  assert.deepEqual(events.at(-1)?.work, { batchBuildMilliseconds: 7, batchYieldMilliseconds: 8,
    batchYields: 1, renderCpuMilliseconds: 3, renderFrames: 1 });
  assert.equal(first.work?.batchBuildMilliseconds, 0);
  progress.batchBuilt(100);
  progress.batchYielded(100);
  progress.renderFrame(() => { time += 100; progress.modelDrawn(); });
  assert.equal(events.at(-1)?.work?.renderCpuMilliseconds, 3);
  assert.equal(events.at(-1)?.work?.batchYields, 1);
});

test('loading frames all bounds before the first batch and retains the preview camera at ready', async () => {
  // Actual CPU batch building, spatial indexes, mesh/ghost attachment and load
  // sequencing are exercised without creating a browser or WebGL context.
  const viewer = Object.create(ModelViewer.prototype) as ModelViewer;
  const internals = viewer as unknown as Record<string, any>;
  const camera = new PerspectiveCamera(45, 1.5, 0.1, 1000);
  camera.position.set(10, -14, 10);
  const controls = { target: new Vector3(), update() {}, minDistance: 0, maxDistance: 0 };
  const availability: boolean[] = [];
  const renderRequests: boolean[] = [];
  const events: ModelLoadTimings[] = [];
  let frames = 0;
  let releaseMaterial!: () => void;
  const materialGate = new Promise<void>(resolve => { releaseMaterial = resolve; });
  let firstAttached!: () => void;
  const attached = new Promise<void>(resolve => { firstAttached = resolve; });
  let materials = 0;
  Object.assign(viewer, {
    disposed: false, loadVersion: 0, loadProgress: null, bounds: new Box3(), center: new Vector3(),
    batches: [], materials: new Set(), ghostMaterials: new Map(), modelRoot: new Group(),
    camera, controls, stateBytes: new Uint8Array(), stateTexture: null,
    instanceCount: 0, requestRender() { renderRequests.push(availability.at(-1) === true); }, createWalkAvatar() {}, addGrid() {},
    navigation: { setModelAvailable(value: boolean) { availability.push(value); }, setUnit() {}, setMode() {} },
    clearModel() { internals.loadProgress?.cancel(); internals.loadProgress = null;
      internals.bounds.makeEmpty(); internals.batches = []; availability.push(false); },
    createStateTexture(count: number) { internals.stateBytes = new Uint8Array(count * 4).fill(255); },
    configureStateMaterial() {},
    async createMaterial() { if (++materials === 2) await materialGate; return new MeshPhongMaterial(); },
    frameBox(box: Box3) {
      frames++;
      assert.equal(internals.batches.length, 0);
      assert.ok(internals.stateBytes.length > 0);
      assert.equal(box.isEmpty(), false);
      ModelViewer.prototype['frameBox'].call(viewer, box);
    },
    focus() { assert.fail('the completed load must not refocus the preview camera'); },
  });
  const model = createDemoModel();
  const load = viewer.load(model, timing => {
    events.push(timing);
    if (timing.firstBatchAttached !== null) firstAttached();
  });
  await attached;
  assert.equal(frames, 1);
  assert.deepEqual(availability, [false]);
  assert.ok(events[0]!.boundsReady !== null);
  assert.equal(events.at(-1)?.firstModelDraw, null);
  const firstBatch = internals.batches[0];
  assert.equal(firstBatch.ghostMesh.visible, false);
  internals.loadProgress.renderFrame(() => firstBatch.ghostMesh.onAfterRender());
  assert.equal(events.at(-1)?.firstModelDraw, null);
  internals.loadProgress.renderFrame(() => firstBatch.mesh.onAfterRender());
  assert.notEqual(events.at(-1)?.firstModelDraw, null);
  camera.position.set(70, 80, 90);
  controls.target.set(10, 20, 30);
  releaseMaterial();
  await load;
  assert.equal(frames, 1);
  assert.deepEqual(camera.position.toArray(), [70, 80, 90]);
  assert.deepEqual(controls.target.toArray(), [10, 20, 30]);
  assert.deepEqual(availability, [false, true]);
  assert.equal(renderRequests.at(-1), true); // Draw the final grid without refocusing.
  assert.notEqual(events.at(-1)?.sceneReady, null);
  assert.equal(internals.batches.length, 3);
  assert.equal(internals.batchTree === null, false);
  assert.equal(Object.keys(model.geometries).length, 0);
  for (const batch of internals.batches) batch.mesh.geometry.dispose();
  for (const material of internals.materials) material.dispose();
});
