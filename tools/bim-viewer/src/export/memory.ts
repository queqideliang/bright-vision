import { Matrix4 } from 'three';
import type { BimModel } from '../model.ts';
import { ResourceCapacityError } from '../import/capacity.ts';

export interface FormatExportMemoryEstimate {
  /** One retained source model, or the additional model clone sent to a Worker. */
  clonedModelBytes: number;
  /** Unique backing buffers, including unused portions of subarray buffers. */
  clonedBufferBytes: number;
  /** Incremental conversion allocations, excluding the retained source model. */
  workingMemoryBytes: number;
  /** Source/clone plus conversion; suitable for a total conversion budget. */
  additionalMemoryBytes: number;
  /** Conservative serialized property size, expanded separately for each component. */
  expandedPropertyBytes: number;
}

const propertyFields = new Set(['properties', 'typeProperties', 'familyProperties']);
interface JsonSize { bytes: number; heap: number }
const stringBytes = (value: string): number => 2 + value.length * 6; // JSON escaping can use six ASCII bytes per UTF-16 unit.
function safeBytes(value: number, label: string): number {
  if (!Number.isSafeInteger(value) || value < 0) throw new Error(`${label} must be a non-negative safe byte count.`);
  return value;
}
function ownValue(value: object, key: string): unknown {
  const descriptor = Object.getOwnPropertyDescriptor(value, key);
  if (!descriptor || !('value' in descriptor)) throw new Error('Cannot estimate accessor-backed export data.');
  return descriptor.value;
}

/**
 * Conservative screening, not a measured peak or an allocation guarantee. The caller still needs
 * an output limit and current available-memory headroom. No parameter getters are evaluated.
 * Geometry sizes are counted without scanning vertices; repeated ordinary instances share buffers,
 * while shear-baked geometry and material-specific UV copies receive separate allowances.
 */
export function estimateFormatExportMemory(model: BimModel, format: 'glb' | 'scv', maxBytes: number,
  options: { includeProperties?: boolean } = {}): FormatExportMemoryEstimate {
  if (format !== 'glb' && format !== 'scv') throw new Error('Unsupported model export format.');
  safeBytes(maxBytes, 'maxBytes');
  const indexed = model.indexedProperties;
  if (indexed && !model.parameterDictionary) throw new Error('Indexed properties require a parameter dictionary.');
  const components = new WeakSet<object>(model.components);
  const seen = new WeakSet<object>(), buffers = new Set<ArrayBufferLike>();
  let clonedBufferBytes = 0;
  const sourceBytes = (value: unknown, depth = 0): number => {
    if (typeof value === 'string') return 24 + value.length * 2;
    if (value === null || typeof value !== 'object') return 8;
    if (seen.has(value)) return 0;
    seen.add(value);
    if (ArrayBuffer.isView(value) || value instanceof ArrayBuffer) {
      const buffer = ArrayBuffer.isView(value) ? value.buffer : value;
      if (!buffers.has(buffer)) { buffers.add(buffer); clonedBufferBytes += buffer.byteLength; }
      return 64;
    }
    if (depth > 32) throw new Error('Export data nesting exceeds 32 levels.');
    let bytes = Array.isArray(value) ? 32 + value.length * 8 : 48;
    for (const key of Object.keys(value)) {
      bytes += 32 + key.length * 2;
      // modelForPropertyTransport replaces these fields with empty groups before structured clone.
      if (indexed && components.has(value) && propertyFields.has(key)) { bytes += 48; continue; }
      bytes += sourceBytes(ownValue(value, key), depth + 1);
    }
    return safeBytes(bytes, 'Source model estimate');
  };
  const sourceObjectBytes = sourceBytes(model);
  const clonedModelBytes = safeBytes(sourceObjectBytes + clonedBufferBytes, 'Cloned model estimate');

  // Cache the cost of a value, not whether it has appeared: JSON expands shared values each time.
  const jsonCache = new WeakMap<object, JsonSize>(), visiting = new WeakSet<object>();
  const jsonSize = (value: unknown, depth = 0): JsonSize => {
    if (typeof value === 'string') return { bytes: stringBytes(value), heap: 24 + value.length * 2 };
    if (value === null || typeof value !== 'object') return { bytes: 32, heap: 8 };
    const cached = jsonCache.get(value); if (cached) return cached;
    if (depth > 32 || visiting.has(value)) throw new Error('Export metadata is cyclic or too deeply nested.');
    if (ArrayBuffer.isView(value)) return { bytes: safeBytes(value.byteLength * 32 + 2, 'Typed metadata estimate'), heap: value.byteLength * 8 + 64 };
    visiting.add(value);
    const result = { bytes: 2, heap: Array.isArray(value) ? 32 + value.length * 8 : 48 };
    for (const key of Object.keys(value)) {
      const child = jsonSize(ownValue(value, key), depth + 1);
      result.bytes += stringBytes(key) + child.bytes + 2;
      result.heap += 48 + key.length * 2 + child.heap;
    }
    visiting.delete(value); jsonCache.set(value, result);
    safeBytes(result.bytes, 'JSON estimate'); safeBytes(result.heap, 'Metadata heap estimate');
    return result;
  };

  const recordSizes = new Map<string, JsonSize>();
  const recordSize = (reference: string): JsonSize => {
    const cached = recordSizes.get(reference); if (cached) return cached;
    const record = indexed?.records[reference], dictionary = model.parameterDictionary;
    if (!record || !dictionary || record.rows.length % 4) throw new Error('Invalid indexed property reference or rows.');
    const result = { bytes: 512, heap: 512 };
    const addField = (name: string, group: string, value: unknown): void => {
      const size = jsonSize(value);
      result.bytes += 128 + stringBytes(name) + stringBytes(group) + size.bytes;
      result.heap += 160 + name.length * 2 + group.length * 2 + size.heap;
    };
    for (let i = 0; i < record.rows.length; i += 4) {
      const definition = dictionary.definitions[record.rows[i]];
      const name = definition && dictionary.names[definition[0]];
      if (typeof name !== 'string') throw new Error('Invalid indexed parameter definition.');
      const group = dictionary.groups[definition[2]] ?? '';
      const kind = record.rows[i + 1], index = record.rows[i + 2], raw = record.rows[i + 3];
      const value = kind === 0 ? null : kind === 1 ? dictionary.strings[index] : kind === 2 ? dictionary.numbers[index] : undefined;
      if (value === undefined || raw !== -1 && dictionary.numbers[raw] === undefined) throw new Error('Invalid indexed parameter value.');
      addField(name, group, value);
      if (raw !== -1) addField(name, 'Raw Revit values (internal units)', dictionary.numbers[raw]);
    }
    if (record.source) {
      if (record.source.length !== 4) throw new Error('Invalid indexed source identity.');
      for (const index of record.source) {
        const value = dictionary.strings[index];
        if (value === undefined) throw new Error('Invalid indexed source identity value.');
        addField('LinkInstanceScope', 'Source identity', value);
      }
    }
    recordSizes.set(reference, result); return result;
  };

  let expandedPropertyBytes = 0, propertyHeapBytes = 0, metadataBytes = 4096, metadataHeap = 8192;
  let binaryBytes = 0, normalScratch = 0;
  const geometryKeys = new Set<string>(), uvKeys = new Set<string>();
  const combined = new Matrix4(), local = new Matrix4();
  for (const component of model.components) {
    const fields = jsonSize({ id: component.id, name: component.name, category: component.category, categoryCode: component.categoryCode,
      family: component.family, type: component.type, levelNames: component.levelNames,
      ...(options.includeProperties === false ? {} : { quantitySnapshot: component.quantitySnapshot, quantityIssue: component.quantityIssue }) });
    metadataBytes += 1024 + fields.bytes * 3; metadataHeap += 2048 + fields.heap * 2;
    if (options.includeProperties === false) {
      // Node streaming SCV writes these properties one element at a time later.
      // This flag only describes its separate GLB phase; retained source data
      // above is still counted and the default in-memory estimates are unchanged.
    } else if (indexed) {
      if (!component.propertyRefs || component.propertyRefs.length !== 3) throw new Error('Invalid component property references.');
      for (const reference of component.propertyRefs) if (reference !== null) {
        const size = recordSize(reference); expandedPropertyBytes += size.bytes; propertyHeapBytes += size.heap;
      }
    } else {
      for (const key of propertyFields) {
        const size = jsonSize(ownValue(component, key)); expandedPropertyBytes += size.bytes; propertyHeapBytes += size.heap;
      }
    }
    for (const nodeId of component.nodeIds) {
      const node = model.nodes[nodeId], geometry = node && model.geometries[node.geometryId];
      if (!node || !geometry) throw new Error('Cannot estimate missing export geometry or node.');
      metadataBytes += 1536 + stringBytes(component.id) * 4 + stringBytes(nodeId) * 4 + stringBytes(node.geometryId);
      metadataHeap += 3072;
      combined.fromArray(component.matrix).multiply(local.fromArray(node.matrix));
      const e = combined.elements;
      const dot = (a: number, b: number): number => Math.abs((e[a] * e[b] + e[a + 1] * e[b + 1] + e[a + 2] * e[b + 2]) /
        (Math.hypot(e[a], e[a + 1], e[a + 2]) * Math.hypot(e[b], e[b + 1], e[b + 2])));
      const shear = Math.max(dot(0, 4), dot(0, 8), dot(4, 8)) > 1e-7;
      const geometryKey = JSON.stringify([node.geometryId, shear ? e : null]);
      if (!geometryKeys.has(geometryKey)) {
        geometryKeys.add(geometryKey);
        binaryBytes += geometry.positions.byteLength * 2 + geometry.indices.byteLength + 12;
        metadataBytes += 2048; metadataHeap += 4096;
        if (geometry.normals?.length !== geometry.positions.length) normalScratch = Math.max(normalScratch, geometry.positions.byteLength);
      }
      // Each material can create at most one transformed UV buffer for a source geometry.
      const uvKey = JSON.stringify([node.geometryId, node.materialId]);
      if (geometry.uv && !uvKeys.has(uvKey)) { uvKeys.add(uvKey); binaryBytes += geometry.uv.byteLength + 4; }
    }
  }
  for (const texture of Object.values(model.textures)) binaryBytes += texture.bytes.byteLength + 4;
  for (const material of Object.values(model.materials)) {
    const size = jsonSize(material.raw); metadataBytes += 2048 + size.bytes * 2; metadataHeap += 4096 + size.heap * 2;
  }
  for (const value of [model.source, model.levels, model.warnings]) {
    const size = jsonSize(value); metadataBytes += size.bytes; metadataHeap += size.heap;
  }
  // GLB retains decoded extras; SCV also creates parameter maps, detail objects and type-key JSON.
  const propertyCopies = format === 'scv' ? 4 : 1;
  const jsonBytes = safeBytes(metadataBytes * (format === 'scv' ? 2 : 1) + expandedPropertyBytes * propertyCopies, 'Expanded JSON estimate');
  const objectBytes = safeBytes(metadataHeap * (format === 'scv' ? 2 : 1) + propertyHeapBytes * propertyCopies, 'Conversion object estimate');
  const binaryAllowance = Math.min(maxBytes, safeBytes(binaryBytes, 'Geometry output estimate'));
  const outputAllowance = Math.min(maxBytes, safeBytes(binaryBytes + jsonBytes, 'Output estimate'));
  // The worker sender briefly retains shallow component copies made by modelForPropertyTransport.
  // Direct conversion callers do not need these copies, but keep the same conservative budget.
  const transportAllowance = indexed ? model.components.length * 1024 : 0;
  // Output caps bound byte buffers, but do not bound the object tree or JSON.stringify temporary.
  // SCV holds contiguous GLB/data inputs, deflate results, and the final ZIP at overlapping peaks.
  const workingMemoryBytes = safeBytes(Math.ceil((objectBytes + jsonBytes * 2 + binaryAllowance + normalScratch +
    outputAllowance * (format === 'scv' ? 4 : 1) + transportAllowance + 1024 * 1024) * 1.25), 'Conversion memory estimate');
  return { clonedModelBytes, clonedBufferBytes, workingMemoryBytes,
    additionalMemoryBytes: safeBytes(clonedModelBytes + workingMemoryBytes, 'Total export memory estimate'),
    expandedPropertyBytes: safeBytes(expandedPropertyBytes, 'Expanded property estimate') };
}

/** Budget includes the retained model (or worker clone) and incremental conversion allocations. */
export function assertConversionMemory(estimate: FormatExportMemoryEstimate, budget: number): void {
  safeBytes(budget, 'Conversion memory budget');
  safeBytes(estimate.additionalMemoryBytes, 'Total export memory estimate');
  if (estimate.additionalMemoryBytes > budget)
    throw new ResourceCapacityError('Format conversion memory', estimate.additionalMemoryBytes, budget, 'GLB/SCV export preflight');
}
