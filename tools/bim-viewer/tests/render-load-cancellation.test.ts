import test from 'node:test';
import assert from 'node:assert/strict';
import { Box3, Group, MeshPhongMaterial, PerspectiveCamera, Vector3 } from 'three';
import { createDemoModel } from '../src/demo.ts';
import { ModelViewer } from '../src/viewer/model-viewer.ts';
import type { ModelLoadTimings } from '../src/viewer/load-progress.ts';

// Exercise the real load, CPU batch construction, indexes and mesh attachment.
// Only browser/WebGL resources are substituted; render requests are recorded
// without executing a frame, as in a hidden window with suspended animation.
function headlessViewer() {
  const viewer = Object.create(ModelViewer.prototype) as ModelViewer;
  const state = viewer as unknown as Record<string, any>;
  const attachments: { version: number; batch: any }[] = [];
  const renderRequests: { version: number; ready: boolean }[] = [];
  const clearVersions: number[] = [];
  const materials = new Set<MeshPhongMaterial>();
  const camera = new PerspectiveCamera(45, 1.5, 0.1, 1000);
  camera.position.set(10, -14, 10);
  let available = false;
  Object.assign(viewer, {
    disposed: false, loadVersion: 0, loadProgress: null,
    bounds: new Box3(), center: new Vector3(), batches: [], materials,
    ghostMaterials: new Map(), modelRoot: new Group(), camera,
    controls: { target: new Vector3(), update() {}, minDistance: 0, maxDistance: 0 },
    stateBytes: new Uint8Array(), stateTexture: null, instanceCount: 0,
    requestRender() { renderRequests.push({ version: state.loadVersion, ready: available }); },
    createWalkAvatar() {}, addGrid() {}, configureStateMaterial() {},
    navigation: { setModelAvailable(value: boolean) { available = value; }, setUnit() {}, setMode() {} },
    clearModel() {
      clearVersions.push(state.loadVersion);
      state.loadProgress?.cancel(); state.loadProgress = null;
      state.bounds.makeEmpty(); state.batches = []; state.batchTree = null;
      state.modelRoot.clear(); available = false;
    },
    createStateTexture(count: number) { state.stateBytes = new Uint8Array(count * 4).fill(255); },
    async createMaterial() { const material = new MeshPhongMaterial(); materials.add(material); return material; },
    addBatch(batch: any) {
      attachments.push({ version: state.loadVersion, batch });
      ModelViewer.prototype['addBatch'].call(viewer, batch);
    },
  });
  return { viewer, state, attachments, renderRequests, clearVersions, cleanup() {
    for (const geometry of new Set(attachments.map(({ batch }) => batch.mesh.geometry))) geometry.dispose();
    for (const material of materials) material.dispose();
    for (const material of state.ghostMaterials.values()) material.dispose();
  } };
}

test('replacing a load at its first batch yield cancels the old load without touching its replacement', { timeout: 2000 }, async () => {
  const harness = headlessViewer();
  const { viewer, state, attachments, clearVersions } = harness;
  const oldEvents: ModelLoadTimings[] = [];
  const nextEvents: ModelLoadTimings[] = [];
  let attached!: () => void;
  const firstAttached = new Promise<void>(resolve => { attached = resolve; });
  try {
    const oldLoad = viewer.load(createDemoModel(), timing => {
      oldEvents.push(timing);
      if (timing.firstBatchAttached !== null) attached();
    });
    const rejected = assert.rejects(oldLoad, error => error instanceof DOMException && error.name === 'AbortError');
    await firstAttached;
    const oldVersion = state.loadVersion;
    const oldAttachments = attachments.filter(item => item.version === oldVersion);
    assert.equal(oldAttachments.length, 1, 'the first attached batch offers an opportunity to replace the model');
    const oldEventCount = oldEvents.length;
    const replacement = createDemoModel();
    for (const component of replacement.components) component.id = `replacement-${component.id}`;
    const replacementIds = replacement.components.map(component => component.id);
    const nextLoad = viewer.load(replacement, timing => nextEvents.push(timing));
    const nextVersion = state.loadVersion;
    await Promise.all([rejected, nextLoad]);
    assert.equal(attachments.filter(item => item.version === oldVersion).length, oldAttachments.length,
      'the cancelled loop must not attach another old batch');
    assert.equal(oldEvents.length, oldEventCount, 'the old load must not publish ready after replacement');
    assert.equal(oldEvents.at(-1)?.sceneReady, null);
    assert.notEqual(nextEvents.at(-1)?.sceneReady, null);
    assert.deepEqual(state.componentIds, replacementIds);
    assert.ok(state.batches.length > 0);
    assert.ok(state.batches.every((batch: any) => attachments.some(item => item.version === nextVersion && item.batch === batch)));
    assert.ok(state.batches.every((batch: any) => batch.mesh.parent === state.modelRoot));
    assert.deepEqual(clearVersions, [oldVersion, nextVersion], 'the old catch must not clear the replacement');
  } finally { harness.cleanup(); }
});

test('a hidden load completes without draw callbacks and still requests its final ready scene', { timeout: 2000 }, async () => {
  const harness = headlessViewer();
  const events: ModelLoadTimings[] = [];
  try {
    await harness.viewer.load(createDemoModel(), timing => events.push(timing));
    const ready = events.at(-1)!;
    assert.ok(ready.batchesAttached > 0);
    assert.notEqual(ready.sceneReady, null);
    assert.equal(ready.firstModelDraw, null, 'no render callback has submitted BIM geometry');
    assert.equal(ready.firstModelDrawBatches, null);
    assert.equal(ready.work?.renderFrames, 0);
    assert.ok(harness.state.batchTree, 'picking indexes must exist even before the hidden scene is drawn');
    assert.equal(harness.renderRequests.at(-1)?.ready, true, 'completion must request the final scene after making it available');
    assert.equal(harness.renderRequests.at(-1)?.version, harness.state.loadVersion);
  } finally { harness.cleanup(); }
});
