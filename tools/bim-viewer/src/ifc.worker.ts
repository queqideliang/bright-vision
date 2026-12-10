import { parseIfc, IFC_IMPORT_LIMITS } from './import/ifc.ts';
import type { BimModel } from './model.ts';
import type { ComparedFiles } from './version-diff-message.ts';

function validateFile(file: File) {
  if (!(file instanceof File) || !file.size || file.size > IFC_IMPORT_LIMITS.fileBytes) {
    throw new Error('IFC 文件为空或超过当前导入大小上限。');
  }
}

async function readRevision(file: File, wasmPath: string) {
  validateFile(file);
  const bytes = await file.arrayBuffer();
  const digest = await crypto.subtle.digest('SHA-256', bytes);
  const hash = Array.from(new Uint8Array(digest), byte => byte.toString(16).padStart(2, '0')).join('');
  const model = await parseIfc(new Uint8Array(bytes), file.name, { wasmPath, metadataOnly: true });
  return { model, hash };
}

function buffers(model: BimModel): Transferable[] {
  const result = new Set<ArrayBuffer>();
  for (const geometry of Object.values(model.geometries)) {
    for (const data of [geometry.positions, geometry.normals, geometry.indices]) if (data) result.add(data.buffer as ArrayBuffer);
  }
  for (const node of Object.values(model.nodes)) result.add(node.matrix.buffer as ArrayBuffer);
  for (const component of model.components) result.add(component.matrix.buffer as ArrayBuffer);
  return [...result];
}
let busy = false;
self.onmessage = async (event: MessageEvent<{ file: File; wasmPath: string; type?: 'open' } |
  { type: 'compare'; before: File; after: File; wasmPath: string }>) => {
  if (busy) { self.postMessage({ type: 'error', message: 'IFC 解析器正在工作，请等待或取消当前任务。' }); return; }
  busy = true;
  try {
    const { wasmPath } = event.data;
    if (event.data.type === 'compare') {
      const { compareIfcVersions, buildAssetRevisionSide } = await import('./version-diff.ts');
      self.postMessage({ type: 'phase', phase: 'before' });
      const before = await readRevision(event.data.before, wasmPath);
      self.postMessage({ type: 'phase', phase: 'after' });
      const after = await readRevision(event.data.after, wasmPath);
      self.postMessage({ type: 'phase', phase: 'compare' });
      const output: ComparedFiles = {
        diff: compareIfcVersions(before.model, after.model),
        assets: { schema: 'bright.asset-revision/1', before: buildAssetRevisionSide(before.model, before.hash),
          after: buildAssetRevisionSide(after.model, after.hash) },
      };
      self.postMessage({ type: 'comparison', output });
      return;
    }
    const { file } = event.data;
    validateFile(file);
    const model = await parseIfc(new Uint8Array(await file.arrayBuffer()), file.name, {
      wasmPath, onProgress: progress => self.postMessage({ type: 'progress', ...progress }),
    });
    self.postMessage({ type: 'result', model }, { transfer: buffers(model) });
  } catch (error) {
    self.postMessage({ type: 'error', message: error instanceof Error ? error.message : 'IFC 读取失败。' });
  } finally { busy = false; }
};
