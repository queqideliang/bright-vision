import { parseModelZip } from './import/parse.ts';
import { resolveModelCapacity, type ModelLimits, type CapacitySettings, type CapacityHardware } from './import/capacity.ts';
import type { BimModel } from './model.ts';
import type { SliceSource } from './import/zip.ts';
import { inspectPackage, unpackZipMember, type ArchiveChoice } from './import/packages.ts';
import type { ModelArchive } from './import/zip.ts';
import { ImportTimings, type WorkerLoadTimings } from './import/load-timing.ts';
import { indexedPropertyBuffers } from './property-store.ts';

// Bounded pages avoid a model-sized contiguous allocation and millions of IPC handles.
function transferBuffers(model: BimModel): Transferable[] {
  const buffers = new Set<ArrayBuffer>();
  for (const g of Object.values(model.geometries)) {
    for (const data of [g.positions, g.indices, g.normals, g.uv]) if (data) buffers.add(data.buffer as ArrayBuffer);
  }
  for (const item of model.components) buffers.add(item.matrix.buffer as ArrayBuffer);
  for (const item of Object.values(model.nodes)) buffers.add(item.matrix.buffer as ArrayBuffer);
  for (const texture of Object.values(model.textures)) buffers.add(texture.bytes.buffer as ArrayBuffer);
  for (const buffer of indexedPropertyBuffers(model)) buffers.add(buffer);
  return [...buffers];
}

let current: { source: SliceSource; name: string; archive: ModelArchive; choices: ArchiveChoice[]; limits: Readonly<ModelLimits>; depth: number } | null = null;
const cleanups: (() => Promise<void>)[] = [];
let workerTimings = new ImportTimings();
let parseTimings: ImportTimings | undefined;
let geometryFirst = false;
let requestedProperty: string | null = null;
let selectedComponentIndex: number | undefined;
const timingSnapshot = (): WorkerLoadTimings => ({ worker: workerTimings.snapshot(), parse: parseTimings?.snapshot() });
async function openArchive(source: SliceSource, name: string, limits: Readonly<ModelLimits>, depth = 0, prefix?: string): Promise<void> {
    if (prefix === undefined) {
      workerTimings.phase('packageInspect');
      const { archive, choices } = await inspectPackage(source, limits, workerTimings);
      if (choices.length) {
        current = { source, name, archive, choices, limits, depth };
        workerTimings.phase('awaitingChoice');
        self.postMessage({ type: 'choices', choices, timings: timingSnapshot() }); return;
      }
    }
    workerTimings.phase('parseModel'); parseTimings = new ImportTimings();
    let previewSent = false;
    const model = await parseModelZip(source, name,
      progress => self.postMessage({ type: 'progress', ...progress }), limits, prefix,
      { propertyMode: 'indexed', timings: parseTimings,
        onGeometry: geometryFirst ? preview => {
          const transfer = transferBuffers(preview);
          workerTimings.count('transferredBuffers', transfer.length);
          self.postMessage({ type: 'geometry', model: preview }, { transfer });
          previewSent = true;
        } : undefined,
        requestedProperty: () => requestedProperty,
        selectedComponentIndex: () => selectedComponentIndex,
        onProperty: (reference, groups) => {
          requestedProperty = null;
          self.postMessage({ type: 'selectedProperty', reference, groups });
        } });
    workerTimings.phase('transferPreparation');
    const transfer = previewSent ? indexedPropertyBuffers(model) : transferBuffers(model);
    workerTimings.count('transferredBuffers', transfer.length);
    workerTimings.phase('temporaryCleanup');
    for (const cleanup of cleanups.splice(0)) await cleanup().catch(() => {});
    workerTimings.finish();
    if (previewSent) {
      const quantities = model.components.filter(c => c.quantitySnapshot || c.quantityIssue)
        .map(c => ({ id: c.id, snapshot: c.quantitySnapshot, issue: c.quantityIssue }));
      self.postMessage({ type: 'engineering', dictionary: model.parameterDictionary, properties: model.indexedProperties,
        quantities, warnings: model.warnings, timings: timingSnapshot() }, { transfer });
    } else self.postMessage({ type: 'loaded', model, timings: timingSnapshot() }, { transfer });
}
self.onmessage = async (event: MessageEvent<{ file?: File | { url: string; size: number }; name?: string; type?: 'choose' | 'property'; reference?: string; geometryFirst?: boolean; index?: number; capacity?: { settings?: CapacitySettings; hardware?: CapacityHardware } }>) => {
  try {
    if (event.data.type === 'property') {
      requestedProperty = event.data.reference ?? null;
      selectedComponentIndex = event.data.index;
      return;
    }
    if (event.data.type === 'choose') {
      workerTimings.phase('validateChoice');
      if (!current) throw new Error('模型列表已失效，请重新打开压缩包。');
      const choice = current.choices.find(c => c.index === event.data.index);
      if (!choice) throw new Error('请选择有效的模型。');
      if (choice.kind === 'directory') { await openArchive(current.source, choice.name, current.limits, current.depth, choice.prefix); return; }
      if (choice.kind === 'rvt') throw new Error('原始 RVT 尚未支持独立读取，请选择已导出的模型 ZIP。');
      if (current.depth >= 4) throw new Error('ZIP 嵌套超过四层，请先解压外层。');
      self.postMessage({ type: 'progress', phase: '读取选中的模型', progress: 0.02 });
      workerTimings.phase('nestedArchiveExtraction');
      const unpacked = await unpackZipMember(current.archive, choice.index, current.limits); cleanups.push(unpacked.cleanup);
      await openArchive(unpacked.file, choice.name.split('/').at(-1)!, current.limits, current.depth + 1); return;
    }
    const file = event.data.file;
    if (!file) throw new Error('未选择模型文件。');
    geometryFirst = event.data.geometryFirst === true;
    requestedProperty = null;
    workerTimings = new ImportTimings(); parseTimings = undefined;
    const capacity = resolveModelCapacity(event.data.capacity?.settings, event.data.capacity?.hardware);
    const source: SliceSource = 'url' in file ? {
      size: file.size,
      slice: (start, end) => ({ arrayBuffer: async () => {
        const response = await fetch(file.url, { headers: { Range: `bytes=${start}-${end - 1}` } });
        if (response.status !== 206) throw new Error('无法分段读取转换后的模型。');
        const bytes = await response.arrayBuffer();
        if (bytes.byteLength !== end - start) throw new Error('模型文件读取不完整。');
        return bytes;
      } }),
    } : file;
    await openArchive(source, event.data.name ?? '模型.zip', capacity.limits);
  } catch (error) {
    parseTimings?.finish(); workerTimings.finish();
    for (const cleanup of cleanups.splice(0)) await cleanup().catch(() => {});
    self.postMessage({ type: 'error', message: error instanceof Error ? error.message : '模型读取失败', timings: timingSnapshot() });
  }
};
