import { ModelArchive, decodeZipName, type ModelSource, type ZipEntry as ArchiveEntry } from '../import/zip.ts';
import { jsonRecords } from '../import/json-stream.ts';
import { parseQuantitySnapshot } from '../quantities.ts';
import { MODEL_LIMITS, validateModelLimits, formatCapacityBytes, ImportMemoryBudget, estimateJsonMemory, ResourceCapacityError } from './capacity.ts';
import type { ModelLimits } from './capacity.ts';
import { imageDimensions } from './image-size.ts';
import type { ImageDimensions } from './image-size.ts';
import { estimateRenderBudget } from './render-budget.ts';
import { TypedPages } from './typed-pages.ts';
import { SharedJson } from './shared-json.ts';
import { PARAMETER_ENCODING, ParameterDictionary, parameterTable, decodeParameterRecord } from './parameter-dictionary.ts';
import { DEFAULT_PROPERTY_CACHE_BYTES } from '../property-store.ts';
import type { ImportTimings } from './load-timing.ts';
import { BINARY_GEOMETRY_ENCODING, BINARY_GEOMETRY_MAX_BYTES, decodeBinaryGeometry } from './binary-geometry.ts';
export { MODEL_LIMITS } from './capacity.ts';
export type { ModelLimits } from './capacity.ts';
import type {
  BimComponent, BimGeometry, BimLevel, BimMaterial, BimModel, BimNode, BimSource,
  LoadProgress, PropertyGroups, IndexedPropertyRecord,
} from '../model.ts';

const manifestLimit = 1024 * 1024;
const metadataPaths = new Set(['metadata/systems.json', 'metadata/spaces.json', 'metadata/disciplines.json', 'metadata/grids.json', 'metadata/drawings.json']);
const sourceTextFields = new Set(['schema', 'product', 'publisher', 'exporterVersion', 'revitVersion', 'revitBuild', 'modelName',
  'sourceDocument', 'documentScope', 'viewUniqueId', 'viewName', 'scope', 'coordinates', 'matrixLayout', 'exportMethod', 'lengthUnit']);
const sourceBooleanFields = new Set(['linkedModels', 'rpcGeometry', 'independentExporter', 'textureImages']);

interface ZipEntry { name: string; originalName: string; originalSize: number; compressedSize: number; crc: number }
type ObjectValue = Record<string, unknown>;
const identity = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
const unsafeKeys = new Set(['__proto__', 'constructor', 'prototype']);
const own = (value: object, key: string) => Object.hasOwn(value, key);
const dict = <T>(): Record<string, T> => Object.create(null) as Record<string, T>;
function fail(message: string): never { throw new Error(message); }

function object(value: unknown, where: string): ObjectValue {
  if (value === null || typeof value !== 'object' || Array.isArray(value)) fail(`${where} 应为 JSON 对象。`);
  return value as ObjectValue;
}

function text(value: unknown, fallback = ''): string {
  if (value === null || value === undefined) return fallback;
  if (typeof value !== 'string' && typeof value !== 'number') return fallback;
  return String(value).slice(0, 4096);
}

function id(value: unknown, where: string): string {
  if (typeof value !== 'string' && typeof value !== 'number') fail(`${where} 缺少有效标识。`);
  if (typeof value === 'number' && (!Number.isSafeInteger(value) || value < 0)) fail(`${where} 标识无效。`);
  const result = String(value);
  if (!result || result.length > 1024 || unsafeKeys.has(result)) fail(`${where} 标识无效。`);
  return result;
}

function finiteArray(value: unknown, where: string, length?: number): number[] {
  if (!Array.isArray(value) || (length !== undefined && value.length !== length)) fail(`${where} 数组长度无效。`);
  for (const n of value) {
    if (typeof n !== 'number' || !Number.isFinite(n)) fail(`${where} 包含非有限数字。`);
  }
  return value as number[];
}

function matrix(value: unknown, where: string, pages: TypedPages<Float64Array>): Float64Array {
  return pages.copy(value === undefined ? identity : finiteArray(value, where, 16));
}

function normalizedName(name: string): string { return name.replaceAll('\\', '/'); }

function safeName(name: string): void {
  const parts = name.split('/');
  if (!name || name.startsWith('/') || /[\u0000-\u001f:]/u.test(name)
    || parts.some(p => p === '..' || p === '.' || unsafeKeys.has(p))) fail('ZIP 包含不安全的文件路径。');
}

/** Read only the ZIP directory; never extract entries onto the filesystem. ZIP64 is intentionally unsupported. */
export function inspectModelZip(bytes: Uint8Array, limits: Readonly<ModelLimits> = MODEL_LIMITS): ZipEntry[] {
  validateModelLimits(limits);
  if (bytes.byteLength > limits.compressedBytes) fail(`ZIP 超过当前允许的压缩文件大小（${formatCapacityBytes(limits.compressedBytes)}）。`);
  if (bytes.byteLength < 22) fail('文件不是有效的 ZIP 模型包。');
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  let end = -1;
  const lower = Math.max(0, bytes.byteLength - 22 - 65_535);
  for (let i = bytes.byteLength - 22; i >= lower; i--) {
    if (view.getUint32(i, true) === 0x06054b50 && i + 22 + view.getUint16(i + 20, true) === bytes.byteLength) {
      end = i; break;
    }
  }
  if (end < 0) fail('ZIP 目录损坏，或使用了当前不支持的分卷格式。');
  const count = view.getUint16(end + 10, true);
  if (view.getUint16(end + 4, true) || view.getUint16(end + 6, true)
    || view.getUint16(end + 8, true) !== count) fail('暂不支持分卷 ZIP。');
  const directorySize = view.getUint32(end + 12, true);
  const directoryOffset = view.getUint32(end + 16, true);
  if (count === 0xffff || directorySize === 0xffffffff || directoryOffset === 0xffffffff) fail('暂不支持 ZIP64，请分批导出模型。');
  if (!count || count > limits.entries) fail('ZIP 文件数量超过限制，或包内没有文件。');
  if (directoryOffset + directorySize !== end) fail('ZIP 中央目录范围无效。');
  const entries: ZipEntry[] = [];
  const names = new Set<string>();
  let total = 0;
  let at = directoryOffset;
  for (let i = 0; i < count; i++) {
    if (at + 46 > end || view.getUint32(at, true) !== 0x02014b50) fail('ZIP 中央目录损坏。');
    const flags = view.getUint16(at + 8, true);
    const compression = view.getUint16(at + 10, true);
    const crc = view.getUint32(at + 16, true);
    const compressedSize = view.getUint32(at + 20, true);
    const originalSize = view.getUint32(at + 24, true);
    const nameSize = view.getUint16(at + 28, true);
    const extraSize = view.getUint16(at + 30, true);
    const commentSize = view.getUint16(at + 32, true);
    const localOffset = view.getUint32(at + 42, true);
    const next = at + 46 + nameSize + extraSize + commentSize;
    if (next > end) fail('ZIP 文件名或扩展区越界。');
    if (flags & 1) fail('暂不支持加密 ZIP，请使用未加密的本地导出包。');
    if (compression !== 0 && compression !== 8) fail('ZIP 使用了不支持的压缩方法。');
    if ([compressedSize, originalSize, localOffset].includes(0xffffffff)) fail('暂不支持 ZIP64。');
    const originalName = decodeZipName(bytes.subarray(at + 46, at + 46 + nameSize), flags,
      bytes.subarray(at + 46 + nameSize, at + 46 + nameSize + extraSize));
    const name = normalizedName(originalName!);
    safeName(name);
    const canonicalName = name.toLocaleLowerCase('en-US');
    if (names.has(canonicalName)) fail('ZIP 中存在重复文件名。');
    names.add(canonicalName);
    if (originalSize > limits.entryBytes) fail('ZIP 中单个文件超过解压大小限制。');
    total += originalSize;
    if (!Number.isSafeInteger(total) || total > limits.uncompressedBytes) fail('ZIP 解压后的总大小超过限制，请检查模型包。');
    if (localOffset + 30 > directoryOffset || view.getUint32(localOffset, true) !== 0x04034b50) fail('ZIP 本地文件头无效。');
    const localFlags = view.getUint16(localOffset + 6, true);
    const localCompression = view.getUint16(localOffset + 8, true);
    const localNameSize = view.getUint16(localOffset + 26, true);
    const localExtraSize = view.getUint16(localOffset + 28, true);
    const dataAt = localOffset + 30 + localNameSize + localExtraSize;
    if (localFlags !== flags || localCompression !== compression || dataAt + compressedSize > directoryOffset) fail('ZIP 本地文件记录与中央目录不一致。');
    if (!(flags & 8) && (view.getUint32(localOffset + 14, true) !== crc
      || view.getUint32(localOffset + 18, true) !== compressedSize
      || view.getUint32(localOffset + 22, true) !== originalSize)) fail('ZIP 本地文件校验记录与中央目录不一致。');
    const localName = bytes.subarray(localOffset + 30, localOffset + 30 + localNameSize);
    const centralName = bytes.subarray(at + 46, at + 46 + nameSize);
    if (localName.length !== centralName.length || localName.some((b, index) => b !== centralName[index])) fail('ZIP 文件名记录不一致。');
    entries.push({ name, originalName: originalName!, originalSize, compressedSize, crc });
    at = next;
  }
  if (at !== directoryOffset + directorySize) fail('ZIP 中央目录大小不一致。');
  return entries;
}

function propertyValue(value: unknown, depth = 0): unknown {
  if (depth > 32) fail('属性嵌套超过允许深度。');
  if (typeof value === 'number' && !Number.isFinite(value)) fail('属性包含非有限数字。');
  if (Array.isArray(value)) return value.map(v => propertyValue(v, depth + 1));
  if (value && typeof value === 'object') {
    const result = dict<unknown>();
    for (const [key, item] of Object.entries(value)) result[key] = propertyValue(item, depth + 1);
    return result;
  }
  return value;
}

function propertyGroups(value: unknown): PropertyGroups {
  const result = dict<Record<string, unknown>>();
  const ungrouped = dict<unknown>();
  for (const [key, item] of Object.entries(object(value, '属性记录'))) {
    if (item !== null && typeof item === 'object' && !Array.isArray(item)) result[key] = propertyValue(item) as Record<string, unknown>;
    else ungrouped[key] = propertyValue(item);
  }
  if (Object.keys(ungrouped).length) result['未分组字段'] = ungrouped;
  return result;
}

function samePropertyValue(left: unknown, right: unknown): boolean {
  if (Object.is(left, right)) return true;
  if (left === null || right === null || typeof left !== 'object' || typeof right !== 'object') return false;
  if (Array.isArray(left) !== Array.isArray(right)) return false;
  const a = left as Record<string, unknown>; const b = right as Record<string, unknown>;
  const keys = Object.keys(a);
  return keys.length === Object.keys(b).length && keys.every(key => own(b, key) && samePropertyValue(a[key], b[key]));
}

function geometry(value: unknown, geometryId: string, memory: ImportMemoryBudget,
  floats: TypedPages<Float32Array>, integer: TypedPages<Uint32Array>): BimGeometry {
  const raw = object(value, '几何记录');
  if (raw.type !== 'MESH') fail('模型包含当前尚不支持的非 MESH 几何。');
  const positions = finiteArray(raw.positions, '几何顶点');
  if (positions.length % 3) fail('几何顶点数量不是三的倍数。');
  const typedBytes = ['positions', 'indices', 'normals', 'uv'].reduce((sum, field) => sum + (Array.isArray(raw[field]) ? raw[field].length * 4 : 0), 0);
  const temporary = estimateJsonMemory(raw);
  memory.check(typedBytes + temporary, `几何 ${geometryId}`, temporary);
  memory.reserve(512, `几何 ${geometryId}`, 512);
  const floatPositions = floats.copy(positions);
  if (floatPositions.some(n => !Number.isFinite(n))) fail('几何顶点超出支持的浮点范围。');
  const indices = finiteArray(raw.indices, '三角面索引');
  if (indices.length % 3) fail('三角面索引数量不是三的倍数。');
  for (const n of indices) {
    if (!Number.isSafeInteger(n) || n < 0 || n >= positions.length / 3 || n > 0xffffffff) fail('三角面索引超出顶点范围。');
  }
  const result: BimGeometry = { id: geometryId, positions: floatPositions, indices: integer.copy(indices) };
  for (const field of ['normals', 'uv'] as const) {
    if (raw[field] !== undefined) {
      const values = finiteArray(raw[field], `几何 ${field}`);
      if (values.length) {
        const expected = field === 'normals' ? positions.length : positions.length / 3 * 2;
        if (values.length !== expected) fail(`几何 ${field} 数量与顶点不匹配。`);
        const typed = floats.copy(values);
        if (typed.some(n => !Number.isFinite(n))) fail(`几何 ${field} 超出支持的浮点范围。`);
        result[field] = typed;
      }
    }
  }
  return result;
}

export interface ParseModelOptions {
  /** Worker 使用 indexed 传输；默认 eager 保持已有直接解析调用方的属性接口。 */
  propertyMode?: 'eager' | 'indexed';
  /** Headless SCV writes source images as bytes. No GPU renderer, image decoder or picking index is created. */
  target?: 'scv-file';
  /** Geometry is fully checked and budgeted before ownership can move to the renderer. */
  onGeometry?: (preview: BimModel) => void;
  requestedProperty?: () => string | null;
  selectedComponentIndex?: () => number | undefined;
  onProperty?: (reference: string, groups: PropertyGroups) => void;
  timings?: ImportTimings;
}

/** Parse a local model archive incrementally without inflating the entire ZIP. */
export async function parseModelZip(
  bytes: ModelSource,
  name: string,
  onProgress?: (progress: LoadProgress) => void,
  limits: Readonly<ModelLimits> = MODEL_LIMITS,
  selectedPrefix?: string,
  options: ParseModelOptions = {},
): Promise<BimModel> {
  validateModelLimits(limits);
  const memory = new ImportMemoryBudget(limits);
  const propertyCacheBytes = Math.min(DEFAULT_PROPERTY_CACHE_BYTES, Math.floor((limits.heapBytes ?? MODEL_LIMITS.heapBytes!) / 64));
  const sharedJson = new SharedJson(memory, Math.min(16 * 1024 ** 2, Math.floor((limits.heapBytes ?? MODEL_LIMITS.heapBytes!) / 64)));
  const pageBytes = (limits.memoryBytes ?? MODEL_LIMITS.memoryBytes!) < 256 * 1024 ** 2 ? 64 * 1024 : 4 * 1024 ** 2;
  const floats = new TypedPages(size => new Float32Array(size), memory, pageBytes);
  const integer = new TypedPages(size => new Uint32Array(size), memory, pageBytes);
  const matrices = new TypedPages(size => new Float64Array(size), memory, pageBytes);
  const parameterIndices = new TypedPages(size => new Int32Array(size), memory, pageBytes, '参数索引');
  const timings = options.timings;
  const readRecords = (chunks: AsyncIterable<Uint8Array>, array: boolean, where: string) => jsonRecords(chunks, array, where, {
    timings,
    beforeParse: characters => memory.check(characters * 16 + 128, `${where} 单条 JSON 解码估计`, characters * 16 + 128),
  });
  const report = (phase: string, progress: number) => onProgress?.({ phase, progress });
  report('检查模型包', 0.02);
  timings?.phase('archiveInspect');
  const archive = new ModelArchive(bytes, limits, timings);
  const entries = await archive.inspect();
  const directoryMemory = entries.reduce((sum, entry) => sum + 256 + entry.name.length * 4 + entry.nameBytes.length, 0);
  memory.reserve(directoryMemory, 'ZIP 目录索引', directoryMemory);
  const componentEntries = entries.filter(e => /(^|\/)components\/components[^/]*\.json$/u.test(e.name));
  if (!componentEntries.length) {
    if (entries.some(e => /\.zip$/iu.test(e.name))) fail('这是包含多个模型 ZIP 的外层压缩包。请先解压外层，再选择内部的单个模型 ZIP。');
    if (entries.some(e => /\.(max|fbx)$/iu.test(e.name))) fail('这个 ZIP 中是 3ds Max／FBX 文件。本版尚未接入这些格式，请选择已导出的模型 JSON ZIP。');
    if (entries.some(e => /(?:^|\/)assets\/.*\.js$/iu.test(e.name)) && entries.some(e => /(?:^|\/)index\.html$/iu.test(e.name))) fail('这是查看器的网页部署包。请解压后部署网页，或选择 models 文件夹中的模型 ZIP。');
    fail('未找到构件数据。请选择包含构件、几何和属性的单模型 ZIP。');
  }
  const prefixes = new Set(componentEntries.map(e => e.name.slice(0, e.name.lastIndexOf('/components/') + 1)));
  // A root-level components file has no preceding slash.
  if (componentEntries.some(e => e.name.startsWith('components/'))) prefixes.add('');
  if (selectedPrefix === undefined && prefixes.size !== 1) fail('ZIP 中包含多个模型目录，请选择要打开的模型。');
  if (selectedPrefix !== undefined && !prefixes.has(selectedPrefix)) fail('选择的模型目录已失效，请重新打开文件。');
  const prefix = selectedPrefix ?? [...prefixes][0];
  memory.preflight(entries, prefix);
  const selectedComponents = componentEntries.filter(e => e.name.startsWith(prefix) && /^components\/components[^/]*\.json$/u.test(e.name.slice(prefix.length)));
  const isNeeded = (path: string) => {
    if (!path.startsWith(prefix)) return false;
    const relative = path.slice(prefix.length);
    return /^(components|geometries|nodes|materials|properties)\/[^/]+\.json$/u.test(relative)
      || relative === 'LevelInfo.json' || /^texture\/[^/]+\.(png|jpe?g|webp)$/iu.test(relative);
  };
  const geometries = dict<BimGeometry>();
  const nodes = dict<BimNode>();
  const materials = dict<BimMaterial>();
  const properties = dict<PropertyGroups>();
  const indexedProperties = dict<IndexedPropertyRecord>();
  const textures = dict<{ bytes: Uint8Array; mimeType: string }>();
  const imageSizes = new Map<string, ImageDimensions>();
  const components: BimComponent[] = [];
  const warnings: string[] = [];
  let units: BimModel['units'];
  let source: BimSource | undefined;
  const metadata = dict<Record<string, unknown>>();
  const manifest = entries.find(e => e.name === `${prefix}manifest.json`);
  timings?.phase('manifest');
  if (manifest) {
    if (manifest.originalSize > manifestLimit) fail('manifest.json 超过 1 MiB，无法可靠保留模型来源信息。');
    source = dict<unknown>() as BimSource;
    const manifestKeys = new Set<string>();
    for await (const [key, value] of readRecords(archive.chunks(manifest), false, 'manifest.json')) {
      const retained = estimateJsonMemory(value) * 2 + key.length * 2 + 64;
      memory.reserve(retained, '模型来源信息', retained);
      if (manifestKeys.has(key)) fail(`manifest.json 来源字段重复：${key.slice(0, 128)}。`);
      manifestKeys.add(key);
      const invalid = sourceTextFields.has(key) ? typeof value !== 'string' || value.length > 4096
        : sourceBooleanFields.has(key) ? typeof value !== 'boolean'
        : key === 'exportOptions' ? value === null || typeof value !== 'object' || Array.isArray(value) || Object.values(value).some(v => typeof v !== 'boolean')
        : key === 'exportContent' ? value === null || typeof value !== 'object' || Array.isArray(value) || Object.values(value).some(v => typeof v !== 'number' || !Number.isSafeInteger(v) || v < 0)
        : key === 'quantitySnapshot' ? value === null || typeof value !== 'object' || Array.isArray(value) : false;
      if (invalid) warnings.push(`来源字段 ${key.slice(0, 128)} 无效，未作为导出来源保留。`);
      else source[key] = propertyValue(value);
      if (key === 'linkedModels' && value === false) warnings.push('此模型包未包含链接模型，请单独导出并核对链接模型。');
      if (key === 'textureImages' && value === false) warnings.push('此模型包保留材质颜色，未包含材质贴图。');
      if (key === 'lengthUnit' && (value === 'm' || value === 'mm' || value === 'ft')) units = { length: value, source: '模型包 manifest.json' };
      if (key === 'warnings' && Array.isArray(value)) {
        for (const warning of value.slice(0, 100)) if (typeof warning === 'string' && warning.trim()) warnings.push(`导出提示：${warning.slice(0, 4096)}`);
      }
    }
  }
  let recordCount = 0;
  const dictionaryEntries = entries.filter(entry => entry.name.startsWith(`${prefix}parameterDictionary/`));
  if (source?.parameterEncoding !== undefined && source.parameterEncoding !== PARAMETER_ENCODING)
    fail('模型使用了尚未支持的参数编码，请更新 BRIGHT VISION。');
  if (dictionaryEntries.length && source?.parameterEncoding !== PARAMETER_ENCODING)
    fail('共享参数字典缺少对应的参数编码声明。');
  const parameterDictionary = source?.parameterEncoding === PARAMETER_ENCODING ? new ParameterDictionary(memory, limits.records) : undefined;
  const retainParameterIndices = !!parameterDictionary && options.propertyMode === 'indexed';
  const staged = retainParameterIndices && !!options.onGeometry;
  const readDictionary = async () => {
    if (!parameterDictionary) return;
    timings?.phase('parameterDictionary');
    // 属性记录的文件顺序不代表依赖顺序。先读全局共享表，再校验定义前向引用，
    // 后续属性仅通过 int 索引恢复原来的显示值/raw 同名映射；旧包继续走原读取路径。
    for (const entry of dictionaryEntries.sort((a, b) => a.name.localeCompare(b.name))) {
      const relative = entry.name.slice(prefix.length), table = parameterTable(relative);
      for await (const [key, value] of readRecords(archive.chunks(entry), false, relative)) {
        if (++recordCount > limits.records) fail('模型记录数量超过本版本限制。');
        parameterDictionary.add(table, key, value);
      }
    }
    parameterDictionary.finish(source?.parameterDictionary);
  };
  if (!staged) await readDictionary();
  let metadataBytes = 0;
  const binaryEntries = entries.filter(e => e.name.startsWith(prefix) && /^geometries\/[^/]+\.bin$/u.test(e.name.slice(prefix.length)));
  const jsonGeometryEntries = entries.filter(e => e.name.startsWith(prefix) && /^geometries\/[^/]+\.json$/u.test(e.name.slice(prefix.length)));
  if (source?.geometryEncoding !== undefined && source.geometryEncoding !== 'json' && source.geometryEncoding !== BINARY_GEOMETRY_ENCODING)
    fail('模型使用了尚未支持的几何编码，请更新 BRIGHT VISION。');
  if (binaryEntries.length && source?.geometryEncoding !== BINARY_GEOMETRY_ENCODING) fail('二进制几何缺少对应的格式声明。');
  if (source?.geometryEncoding === BINARY_GEOMETRY_ENCODING && (!binaryEntries.length || jsonGeometryEntries.length))
    fail('二进制几何包缺少数据，或混用了不明确的 JSON 几何。');
  const metadataLimit = Math.min(limits.metadataBytes ?? MODEL_LIMITS.metadataBytes!, MODEL_LIMITS.metadataBytes!);
  if (!Number.isSafeInteger(metadataLimit) || metadataLimit < 0) fail('元数据总量限制无效。');
  timings?.phase('metadata');
  for (const entry of entries) {
    if (!entry.name.startsWith(prefix)) continue;
    const relative = entry.name.slice(prefix.length);
    if (!metadataPaths.has(relative)) continue;
    // Skip an optional sidecar before inflating it; geometry remains usable and the loss is explicit.
    if (entry.originalSize > metadataLimit - metadataBytes) {
      warnings.push(`附加元数据未保留（${relative}）：超过元数据总量限制。`);
      continue;
    }
    metadataBytes += entry.originalSize;
    try {
      const document = dict<unknown>();
      for await (const [key, value] of readRecords(archive.chunks(entry), false, relative)) {
        const retained = estimateJsonMemory(value) * 2 + key.length * 2 + 64;
        memory.reserve(retained, relative, retained);
        if (own(document, key)) fail('包含重复的元数据字段。');
        document[key] = propertyValue(value);
      }
      metadata[relative] = document;
    } catch (error) {
      if (error instanceof ResourceCapacityError) throw error;
      // The optional metadata is all-or-nothing: never retain a misleading partial document.
      warnings.push(`附加元数据未保留（${relative}）：${error instanceof Error ? error.message : '读取失败。'}`);
    }
  }
  const missing = new Map<string, number>();
  const countMissing = (kind: string) => missing.set(kind, (missing.get(kind) ?? 0) + 1);
  const jsonFiles = entries.filter(e => isNeeded(e.name) && e.name.endsWith('.json')
    && e.name !== `${prefix}LevelInfo.json` && !componentEntries.includes(e)).sort((a, b) => a.name.localeCompare(b.name));
  let processed = 0;
  timings?.phase('binaryGeometry');
  for (const entry of binaryEntries.sort((a, b) => a.name.localeCompare(b.name))) {
    if (entry.originalSize > BINARY_GEOMETRY_MAX_BYTES) fail('单块二进制几何超过 64 MiB，请使用兼容的导出插件。');
    // A full bounded chunk lets CRC validation finish before any model data is accepted.
    const release = memory.temporary(entry.originalSize * 2, '二进制几何解码缓冲');
    try {
      const data = new Uint8Array(entry.originalSize); let offset = 0;
      for await (const chunk of archive.chunks(entry)) { data.set(chunk, offset); offset += chunk.length; }
      for (const raw of decodeBinaryGeometry(data)) {
        if (++recordCount > limits.records) fail('模型记录数量超过本版本限制。');
        id(raw.id, '几何记录');
        if (own(geometries, raw.id)) fail('几何标识重复，无法可靠关联构件。');
        for (const index of raw.indices) if (index >= raw.positions.length / 3) fail('三角面索引超出顶点范围。');
        memory.reserve(512 + raw.id.length * 2, '二进制几何索引', 512 + raw.id.length * 2);
        const result: BimGeometry = { id: raw.id, positions: floats.copy(raw.positions), indices: integer.copy(raw.indices) };
        if (raw.normals.length) result.normals = floats.copy(raw.normals);
        if (raw.uv.length) result.uv = floats.copy(raw.uv);
        for (const values of [result.positions, result.normals, result.uv])
          if (values?.some(n => !Number.isFinite(n))) fail('二进制几何包含非有限数字或超出支持的浮点范围。');
        geometries[raw.id] = result;
      }
    } finally { release(); }
    report('分段读取二进制几何', 0.08 + 0.62 * (++processed / Math.max(1, jsonFiles.length + binaryEntries.length)));
  }
  async function readEntry(entry: ArchiveEntry) {
    const relative = entry.name.slice(prefix.length);
    const group = relative.split('/')[0];
    timings?.phase(group);
    for await (const [key, value] of readRecords(archive.chunks(entry), false, relative)) {
      if (++recordCount > limits.records) fail('模型记录数量超过本版本限制。');
      id(key, `${group} 记录`);
      if (group === 'geometries') {
        if (own(geometries, key)) fail('几何标识重复，无法可靠关联构件。');
        geometries[key] = geometry(value, key, memory, floats, integer);
      } else if (group === 'nodes') {
        if (own(nodes, key)) fail('节点标识重复，无法可靠关联构件。');
        const raw = object(value, '节点记录');
        const node: BimNode = { id: key, geometryId: id(raw.geometry, '节点几何'), materialId: id(raw.material, '节点材质'), matrix: matrix(raw.matrix, '节点矩阵', matrices) };
        const retained = estimateJsonMemory({ id: node.id, geometryId: node.geometryId, materialId: node.materialId }) * 2 + 256;
        memory.reserve(retained, '节点索引', retained);
        nodes[key] = node;
      } else if (group === 'properties') {
        if (retainParameterIndices) {
          const record = parameterDictionary!.validate(value);
          if (own(indexedProperties, key)) {
            // 少见的跨分块重复 ID 仍按实际值比较：不同但等价的表索引不应被误判为冲突。
            if (!samePropertyValue(decodeParameterRecord(parameterDictionary!.data, indexedProperties[key]),
              decodeParameterRecord(parameterDictionary!.data, record))) fail(`属性标识 ${key} 在不同分块中的数据冲突，无法可靠关联构件。`);
          } else {
            memory.reserve(160 + key.length * 2, '构件属性索引', 160 + key.length * 2);
            indexedProperties[key] = { rows: parameterIndices.copy(record.rows),
              ...(record.source ? { source: parameterIndices.copy(record.source) } : {}) };
          }
        } else {
          const groups = sharedJson.intern(parameterDictionary ? parameterDictionary.decode(value) : propertyGroups(value));
          if (own(properties, key)) {
            if (!samePropertyValue(properties[key], groups)) fail(`属性标识 ${key} 在不同分块中的数据冲突，无法可靠关联构件。`);
          } else { sharedJson.reserve(groups, '构件属性'); properties[key] = groups; }
        }
      } else if (group === 'materials') {
        const retained = estimateJsonMemory(value) * 2;
        memory.reserve(retained, '材质属性', retained);
        materials[key] = { id: key, raw: propertyValue(object(value, '材质记录')) as ObjectValue };
      }
    }
    report('分段读取几何和属性', 0.08 + 0.62 * (++processed / Math.max(1, jsonFiles.length + binaryEntries.length)));
  }
  const propertyFiles: ArchiveEntry[] = [];
  for (const entry of jsonFiles) {
    if (staged && entry.name.slice(prefix.length).startsWith('properties/')) propertyFiles.push(entry);
    else await readEntry(entry);
  }
  for (const [nodeId, node] of Object.entries(nodes)) {
    if (!own(geometries, node.geometryId)) {
      countMissing('节点引用的几何');
      delete nodes[nodeId];
    } else if (!own(materials, node.materialId)) countMissing('节点引用的材质（使用默认材质）');
  }
  const componentById = new Map<string, BimComponent>();
  const emptyIndexedGroups: PropertyGroups = Object.freeze(dict<Record<string, unknown>>());
  const resolvePropertyRef = (reference: unknown, kind: string): string | null => {
    if (reference === undefined || reference === null || reference === '') return null;
    const key = id(reference, kind);
    if (!staged && !own(indexedProperties, key)) { countMissing(kind); return null; }
    return key;
  };
  const resolveProperties = (reference: unknown, kind: string): PropertyGroups => {
    if (reference === undefined || reference === null || reference === '') return dict<Record<string, unknown>>();
    const key = id(reference, kind);
    if (!own(properties, key)) { countMissing(kind); return dict<Record<string, unknown>>(); }
    return properties[key];
  };
  // Quantity snapshots share component JSON entries. Re-read only those entries that
  // actually contain snapshots, after the geometry handoff, instead of retaining raw JSON.
  const quantityFiles = new Set<ArchiveEntry>();
  function attachQuantity(component: BimComponent, raw: unknown) {
    const quantity = parseQuantitySnapshot(raw);
    if (quantity.snapshot) component.quantitySnapshot = sharedJson.internQuantity(quantity.snapshot);
    if (quantity.issue) component.quantityIssue = quantity.issue;
  }
  timings?.phase('components');
  for (const entry of selectedComponents) {
   for await (const [, value] of readRecords(archive.chunks(entry), true, entry.name)) {
    if (components.length >= limits.components) fail('模型构件数量超过本版本限制。');
    const raw = object(value, '构件记录');
    const componentId = id(raw.Id, '构件');
    if (componentById.has(componentId)) fail('构件标识重复，请分别打开不同模型。');
    if (!Array.isArray(raw.Nodes)) fail('构件缺少节点数组。');
    const nodeIds: string[] = [];
    for (const value of raw.Nodes) {
      const nodeId = id(value, '构件节点');
      if (own(nodes, nodeId)) {
        nodeIds.push(nodeId);
      } else countMissing('构件引用的节点');
    }
    const component: BimComponent = {
      id: componentId, name: text(raw.name, componentId), category: text(raw.type, text(raw.BuildInCategory, '未分类')),
      categoryCode: text(raw.BuildInCategory), family: text(raw.familyName), type: text(raw.familySymbol),
      matrix: matrix(raw.matrix, '构件矩阵', matrices), nodeIds,
      properties: retainParameterIndices ? emptyIndexedGroups : resolveProperties(raw.Property, '实例属性'),
      typeProperties: retainParameterIndices ? emptyIndexedGroups : resolveProperties(raw.SymbolProperty, '类型属性'),
      familyProperties: retainParameterIndices ? emptyIndexedGroups : resolveProperties(raw.FamilyProperty, '族属性'),
      levelNames: [],
    };
    if (retainParameterIndices) component.propertyRefs = [resolvePropertyRef(raw.Property, '实例属性'),
      resolvePropertyRef(raw.SymbolProperty, '类型属性'), resolvePropertyRef(raw.FamilyProperty, '族属性')];
    if (raw.QuantitySnapshot !== undefined) {
      if (staged) quantityFiles.add(entry);
      else attachQuantity(component, raw.QuantitySnapshot);
    }
    if (raw.minBoundary !== undefined) component.min = finiteArray(raw.minBoundary, '构件包围盒下界', 3);
    if (raw.maxBoundary !== undefined) component.max = finiteArray(raw.maxBoundary, '构件包围盒上界', 3);
    // Property groups were charged once in their own table. Count the normalized
    // component, not discarded exporter fields or another copy of referenced properties.
    const { properties: _properties, typeProperties: _types, familyProperties: _family, matrix: _matrix, ...owned } = component;
    sharedJson.reserve(owned, '构件与检索索引', 384);
    components.push(component);
    componentById.set(componentId, component);
   }
  }
  report('读取楼层和纹理', 0.82);
  if (!components.length || !Object.keys(geometries).length || !Object.keys(nodes).length) fail('模型包没有可显示的构件几何。');
  const levels: BimLevel[] = [];
  timings?.phase('levels');
  const levelFile = entries.find(e => e.name === `${prefix}LevelInfo.json`);
  if (levelFile) {
    for await (const [levelName, value] of readRecords(archive.chunks(levelFile), false, 'LevelInfo.json')) {
      const retained = estimateJsonMemory(value) * 2;
      memory.reserve(retained, '楼层索引', retained);
      const raw = object(value, '楼层记录');
      const attribute = raw.attribute === undefined ? dict<unknown>() : object(raw.attribute, '楼层属性');
      const level: BimLevel = { name: levelName, componentIds: [] };
      if (typeof attribute.elevation === 'number' && Number.isFinite(attribute.elevation)) level.elevation = attribute.elevation;
      const levelElements = raw.elements === undefined ? dict<unknown>() : object(raw.elements, '楼层构件分类');
      const included = new Set<string>();
      for (const items of Object.values(levelElements)) {
        if (!Array.isArray(items)) fail('楼层分类构件应为数组。');
        for (const item of items) {
          const elementId = id(object(item, '楼层构件').id, '楼层构件');
          const component = componentById.get(elementId);
          if (!component) { countMissing('楼层中未包含在导出构件里的标识'); continue; }
          if (!included.has(elementId)) { included.add(elementId); level.componentIds.push(elementId); component.levelNames.push(levelName); }
        }
      }
      levels.push(level);
    }
  } else warnings.push('模型包没有 LevelInfo.json，暂不提供楼层分类。');
  timings?.phase('textures');
  for (const entry of entries) {
    const relative = entry.name.slice(prefix.length);
    if (isNeeded(entry.name) && relative.startsWith('texture/')) {
      if (entry.originalSize > 256 * 1024 * 1024) fail('单张纹理超过 256 MiB，请降低纹理分辨率。');
      memory.reserve(entry.originalSize * 2, '纹理文件数据');
      const data = new Uint8Array(entry.originalSize); let offset = 0;
      for await (const chunk of archive.chunks(entry)) { data.set(chunk, offset); offset += chunk.length; }
      const extension = relative.split('.').pop()!.toLowerCase();
      const name = relative.slice('texture/'.length);
      try { imageSizes.set(name, imageDimensions(data)); }
      catch (error) { fail(`纹理 ${name}：${error instanceof Error ? error.message : '图片尺寸读取失败。'}`); }
      textures[name] = { bytes: data, mimeType: extension === 'png' ? 'image/png' : extension === 'webp' ? 'image/webp' : 'image/jpeg' };
    }
  }
  report('估计场景和图片内存', 0.95);
  timings?.phase('modelAssembly');
  if (retainParameterIndices) memory.reserve(propertyCacheBytes, '按需属性缓存预算', propertyCacheBytes);
  // Preserve all archive, image header, geometry and property validation. The
  // file writer checks its own transformed buffers and streamed ZIP entries.
  // Never waive display budgets if a caller asks for a preview.
  const renderBudget = options.target === 'scv-file' && !options.onGeometry ? undefined :
    estimateRenderBudget({ components, nodes, geometries, materials, textures }, memory);
  if (renderBudget) for (const [name, copies] of renderBudget.textureCopies) {
    const dimensions = imageSizes.get(name)!;
    // Raw file retention is counted above. Include decoded RGBA, upload/mipmap and
    // transient pixel copies per actual TextureLoader cache key, before any decoder runs.
    memory.reserve((dimensions.pixels * 16 + textures[name]!.bytes.byteLength * 2) * copies,
      `纹理 ${name}（${dimensions.width}×${dimensions.height}，${copies} 份解码）`);
  }
  let triangles = 0;
  for (const g of Object.values(geometries)) triangles += g.indices.length / 3;
  const model: BimModel = {
    name: name.slice(0, 1024), units, source, metadata: Object.keys(metadata).length ? metadata : undefined,
    parameterDictionary: undefined,

    components, geometries, nodes, materials, textures, levels, warnings,
    resourceEstimates: renderBudget && { renderCpuBytes: renderBudget.bytes, renderGpuBytes: renderBudget.gpuBytes, renderObjectBytes: renderBudget.objectBytes },
    stats: { components: components.length, geometries: Object.keys(geometries).length, triangles, nodes: Object.keys(nodes).length },
  };
  if (staged) {
    options.onGeometry!(model);
    await readDictionary();
    let lastProbed: string | null = null;
    for (const [ordinal, entry] of propertyFiles.entries()) {
      const requested = options.requestedProperty?.();
      const selected = options.selectedComponentIndex?.();
      if (requested && requested !== lastProbed && selected !== undefined && !own(indexedProperties, requested)) {
        lastProbed = requested;
        // Exporter shards follow insertion order. This is only a scheduling hint.
        // Publish a hit exclusively by exact record ID after the whole shard passes CRC.
        const hint = Math.floor(selected * propertyFiles.length / components.length);
        const shard = propertyFiles[hint];
        if (hint > ordinal && shard && shard.originalSize <= 512 * 1024) {
          let groups: PropertyGroups | undefined;
          timings?.count('priorityShardReads');
          for await (const [key, raw] of readRecords(archive.chunks(shard), false, shard.name)) {
            if (key === requested) groups = parameterDictionary!.decode(raw);
          }
          if (groups && options.requestedProperty?.() === requested) options.onProperty?.(requested, groups);
        }
      }
      await readEntry(entry);
      const reference = options.requestedProperty?.();
      if (reference && own(indexedProperties, reference))
        options.onProperty?.(reference, decodeParameterRecord(parameterDictionary!.data, indexedProperties[reference]));
    }
    const labels = ['实例属性', '类型属性', '族属性'];
    for (const component of components) {
      const refs = component.propertyRefs!;
      for (let i = 0; i < refs.length; i++) {
        if (refs[i] !== null && !own(indexedProperties, refs[i]!)) { countMissing(labels[i]); refs[i] = null; }
      }
    }
    if (quantityFiles.size) timings?.phase('quantities');
    for (const entry of quantityFiles) {
      for await (const [, value] of readRecords(archive.chunks(entry), true, entry.name)) {
        const raw = object(value, '构件记录');
        if (raw.QuantitySnapshot === undefined) continue;
        const component = componentById.get(id(raw.Id, '构件'));
        if (!component) fail('工程量构件关联失效。');
        attachQuantity(component, raw.QuantitySnapshot);
        sharedJson.reserve({ snapshot: component.quantitySnapshot, issue: component.quantityIssue }, '构件工程量');
      }
    }
  }
  model.parameterDictionary = parameterDictionary?.data;
  if (retainParameterIndices) model.indexedProperties = { records: indexedProperties, maximumCacheBytes: propertyCacheBytes };
  for (const [kind, count] of missing) warnings.push(`${kind}：${count.toLocaleString('zh-CN')} 处未解析。相关信息可能不完整。`);
  const noGeometry = components.filter(c => !c.nodeIds.length).length;
  if (noGeometry) warnings.push(`${noGeometry.toLocaleString('zh-CN')} 个构件没有可显示几何，属性仍予以保留。`);
  report('模型解析完成', 1);
  timings?.finish();
  return model;
}
