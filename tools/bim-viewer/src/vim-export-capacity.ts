import type { BimModel } from './model.ts';

/** Screening estimate before cloning the live model into a conversion Worker. */
export function estimateVimExportMemory(model: BimModel, outputLimit: number): { minimumOutputBytes: number; additionalMemoryBytes: number } {
  const buffers = new Set<ArrayBufferLike>(), used = new Set<string>(), propertyObjects = new WeakSet<object>();
  let propertyBytes = 0, parameterRows = 0, placements = 0;
  const indexedMetrics = new Map<string, { rows: number; bytes: number }>();
  const countedRecords = new Set<string>();
  const objectBytes = (value: unknown): number => {
    if (typeof value === 'string') return value.length * 2 + 24;
    if (!value || typeof value !== 'object') return 8;
    if (propertyObjects.has(value)) return 0; propertyObjects.add(value);
    if (Array.isArray(value)) return 24 + value.length * 8 + value.reduce((sum, item) => sum + objectBytes(item), 0);
    return 32 + Object.entries(value).reduce((sum, [key, item]) => sum + 32 + key.length * 2 + objectBytes(item), 0);
  };
  if (model.indexedProperties) {
    if (!model.parameterDictionary) throw new Error('索引属性缺少共享定义表。');
    propertyBytes += objectBytes(model.parameterDictionary);
    for (const record of Object.values(model.indexedProperties.records)) {
      buffers.add(record.rows.buffer); if (record.source) buffers.add(record.source.buffer);
    }
  }
  const indexedRecord = (key: string) => {
    const previous = indexedMetrics.get(key); if (previous) return previous;
    const record = model.indexedProperties!.records[key], dictionary = model.parameterDictionary!;
    if (!record) throw new Error('索引属性引用丢失。');
    // 不触发所有属性 getter 来估算转换成本。直接按共享行计数，维持保守的展开内存预算。
    let rows = 0, bytes = 256;
    for (let i = 0; i < record.rows.length; i += 4) {
      const name = dictionary.names[dictionary.definitions[record.rows[i]][0]];
      const kind = record.rows[i + 1], index = record.rows[i + 2];
      rows++; bytes += 64 + name.length * 2 + (kind === 1 ? 24 + dictionary.strings[index].length * 2 : 8);
      if (record.rows[i + 3] !== -1) { rows++; bytes += 72 + name.length * 2; }
    }
    if (record.source) {
      rows += 4; bytes += 256;
      for (const index of record.source) bytes += 24 + dictionary.strings[index].length * 2;
    }
    const result = { rows, bytes }; indexedMetrics.set(key, result); return result;
  };
  for (const geometry of Object.values(model.geometries)) for (const data of [geometry.positions, geometry.indices, geometry.normals, geometry.uv]) if (data) buffers.add(data.buffer);
  for (const texture of Object.values(model.textures)) buffers.add(texture.bytes.buffer);
  for (const node of Object.values(model.nodes)) buffers.add(node.matrix.buffer);
  for (const component of model.components) {
    buffers.add(component.matrix.buffer);
    parameterRows += 24;
    if (model.indexedProperties) {
      if (!component.propertyRefs) throw new Error('构件的属性引用布局无效。');
      for (const [scope, key] of component.propertyRefs.entries()) if (key != null) {
        const metrics = indexedRecord(key); parameterRows += metrics.rows * (scope === 0 ? 1 : 2);
        if (!countedRecords.has(key)) { countedRecords.add(key); propertyBytes += metrics.bytes; }
      }
    } else for (const [scope, groups] of [component.properties, component.typeProperties, component.familyProperties].entries()) {
        propertyBytes += objectBytes(groups);
        for (const group of Object.values(groups)) parameterRows += Object.keys(group).length * (scope === 0 ? 1 : 2);
      }
    for (const id of component.nodeIds) { const node = model.nodes[id]; if (node) { used.add(node.geometryId); placements++; } }
  }
  const geometries = [...used].map(id => model.geometries[id]).filter(geometry => !!geometry);
  const normals = geometries.every(geometry => geometry.normals?.length === geometry.positions.length);
  const uv = geometries.some(geometry => geometry.uv?.length === geometry.positions.length / 3 * 2);
  let minimumOutputBytes = placements * 64;
  for (const geometry of geometries) minimumOutputBytes += geometry.positions.byteLength + geometry.indices.byteLength
    + (normals ? geometry.positions.byteLength : 0) + (uv ? geometry.positions.length / 3 * 8 : 0);
  const clonedBytes = [...buffers].reduce((sum, buffer) => sum + buffer.byteLength, 0) + propertyBytes
    + model.components.length * 1024 + Object.keys(model.nodes).length * 512;
  const additionalMemoryBytes = Math.ceil(clonedBytes + parameterRows * 128 + Math.min(outputLimit, minimumOutputBytes + parameterRows * 16) * 1.25);
  if (!Number.isSafeInteger(additionalMemoryBytes)) throw new Error('VIM conversion memory estimate is outside the supported range.');
  return { minimumOutputBytes, additionalMemoryBytes };
}
