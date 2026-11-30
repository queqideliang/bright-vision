import type { BimModel, LoadProgress } from '../model.ts';
import { parseModelZip } from '../import/parse.ts';
import { MODEL_LIMITS, type ModelLimits } from '../import/capacity.ts';
import type { ModelSource } from '../import/zip.ts';
import { exportGlbParts } from './glb.ts';
import { exportScv } from './scv.ts';
import { assertConversionMemory, estimateFormatExportMemory } from './memory.ts';

export { exportGlb, exportGlbParts } from './glb.ts';
export { exportScv } from './scv.ts';
export type ModelExportFormat = 'glb' | 'scv';
export interface ModelExportOptions {
  format: ModelExportFormat;
  /** Only override when the caller has verified the original length unit. */
  unit?: 'm' | 'mm' | 'ft';
  maxBytes?: number;
  /** Estimated source + conversion working-set budget, not a guarantee of available RAM. */
  memoryBytes?: number;
}
export interface ModelExportResult {
  parts: Uint8Array[];
  byteLength: number;
  filename: string;
  mimeType: string;
  warnings: string[];
}

export function exportBasename(name: string): string {
  const clean = Array.from(name.replace(/\.(?:zip|bv|glb|scv)$/iu, '')
    .replace(/[<>:"/\\|?*\u0000-\u001f\u007f]/gu, '_').replace(/^[ .]+|[ .]+$/gu, ''))
    .slice(0, 100).join('').replace(/[ .]+$/gu, '') || 'BV-model';
  return /^(?:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|$)/iu.test(clean) ? `BV-${clean}` : clean;
}

/** Local conversion of the entire supplied snapshot, independent of viewer visibility. */
export async function exportModelFormat(model: BimModel, options: ModelExportOptions): Promise<ModelExportResult> {
  if (options.format !== 'glb' && options.format !== 'scv') throw new Error('Unsupported export format. Use glb or scv.');
  if (options.unit !== undefined && !['m', 'mm', 'ft'].includes(options.unit)) throw new Error('Invalid source unit. Use m, mm or ft.');
  assertConversionMemory(estimateFormatExportMemory(model, options.format, options.maxBytes ?? 512 * 1024 ** 2),
    options.memoryBytes ?? MODEL_LIMITS.memoryBytes!);
  const input = options.unit ? { ...model, units: { length: options.unit, source: 'confirmed-for-format-export' } } : model;
  if (options.format === 'glb') {
    const result = exportGlbParts(input, { maxBytes: options.maxBytes });
    return { parts: result.parts, byteLength: result.byteLength, filename: `${exportBasename(model.name)}.glb`,
      mimeType: 'model/gltf-binary', warnings: result.warnings };
  }
  if (options.format === 'scv') {
    const result = await exportScv(input, { maxBytes: options.maxBytes });
    return { parts: [result.bytes], byteLength: result.bytes.byteLength, filename: result.filename,
      mimeType: 'application/zip', warnings: result.warnings };
  }
  throw new Error('Unsupported export format. Use glb or scv.');
}

/** Reusable API for a local CLI or server. It performs no upload or network request. */
export async function convertBvPackage(source: ModelSource, name: string, options: ModelExportOptions & {
  limits?: Readonly<ModelLimits>;
  selectedPrefix?: string;
  onProgress?: (progress: LoadProgress) => void;
}): Promise<ModelExportResult> {
  const model = await parseModelZip(source, name, options.onProgress, options.limits ?? MODEL_LIMITS,
    options.selectedPrefix, { propertyMode: 'indexed' });
  options.onProgress?.({ phase: options.format === 'scv' ? '生成 SCV' : '生成 GLB', progress: 0.9 });
  const result = await exportModelFormat(model, { ...options, memoryBytes: options.memoryBytes ?? options.limits?.memoryBytes });
  options.onProgress?.({ phase: '转换完成', progress: 1 });
  return result;
}
