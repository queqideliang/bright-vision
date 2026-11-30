import { parseIfc, IFC_IMPORT_LIMITS } from './import/ifc.ts';
import type { BimModel } from './model.ts';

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
self.onmessage = async (event: MessageEvent<{ file: File; wasmPath: string }>) => {
  if (busy) { self.postMessage({ type: 'error', message: 'IFC 解析器正在工作，请等待或取消当前任务。' }); return; }
  busy = true;
  try {
    const { file, wasmPath } = event.data;
    if (!(file instanceof File)) throw new Error('未提供有效 IFC 文件。');
    if (!file.size || file.size > IFC_IMPORT_LIMITS.fileBytes) throw new Error('IFC 文件为空或超过当前导入大小上限。');
    const model = await parseIfc(new Uint8Array(await file.arrayBuffer()), file.name, {
      wasmPath, onProgress: progress => self.postMessage({ type: 'progress', ...progress }),
    });
    self.postMessage({ type: 'result', model }, { transfer: buffers(model) });
  } catch (error) {
    self.postMessage({ type: 'error', message: error instanceof Error ? error.message : 'IFC 读取失败。' });
  } finally { busy = false; }
};
