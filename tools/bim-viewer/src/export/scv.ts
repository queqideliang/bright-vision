import { strToU8, zipSync } from 'fflate';
import type { BimComponent, BimModel, PropertyGroups } from '../model.ts';
import { bindIndexedProperties } from '../property-store.ts';
import { exportGlb, type GlbExportResult, type GlbExportMetadata } from './glb.ts';

/** Independent format adapter. Contract evidence is recorded in
 * research/scv-exporter-20261113/cloud-compatibility.txt. No vendor code is used. */
export const SCV_EXPORT_VERSION = '1.0.0';
export const SCV_EXPORT_DEFAULT_MAX_BYTES = 512 * 1024 ** 2;
export type ScvHierarchyField = 'level' | 'category' | 'family' | 'type';
export interface ScvParameterMapping {
  source: string;
  target: string;
  scope?: 'instance' | 'type' | 'family';
  group?: string;
}
export interface ScvExportOptions {
  basename?: string;
  createdAt?: Date;
  maxBytes?: number;
  includeProperties?: boolean;
  hierarchy?: readonly ScvHierarchyField[];
  parameterMappings?: readonly ScvParameterMapping[];
  onProgress?: (progress: { phase: string; progress: number }) => void;
}
export interface ScvParameterDetail { n: string; v: string; g: string }
export interface ScvElement {
  uniqueId: string;
  category: string;
  family: string;
  type: string;
  typeId: string;
  level: string;
  levelInferred: boolean;
  room: string;
  space: string;
  fbx_node_name: string;
  bbox?: [number[], number[]];
  parameters: Record<string, string>;
  param_details: ScvParameterDetail[];
  bv_source: { componentId: string; elementId: string; documentScope: string; linkInstanceScope: string };
}
export interface ScvData {
  schemaVersion: 3;
  project: { project: string; export_view: string; export_time: string; fbx_path: string; glb_path: string };
  fbx_node_name_hint: string;
  site: Record<string, unknown>;
  levels: { id: string; name: string; elevationMeters?: number; projectElevationMeters?: number; included: boolean }[];
  spaces: unknown[];
  analyticalSchemes: unknown[];
  analytical: { entities: unknown[] };
  phases: unknown[];
  types: Record<string, { category: string; family: string; type: string; param_details: ScvParameterDetail[] }>;
  elements: Record<string, ScvElement>;
  elementsByFbxName: Record<string, string>;
  groups: Record<string, unknown>;
  families: Record<string, string[]>;
  bv: { converter: string; version: string; coordinates: string; originMeters: number[]; source: BimModel['source']; omitted: string[] };
}
export type ScvGeometryMetadata = Pick<GlbExportResult, 'componentNodeNames' | 'elementsByNodeName' | 'componentBoundsMeters' | 'originMeters'>;
export interface ScvExportResult {
  bytes: Uint8Array;
  filename: string;
  files: { glbName: string; dataName: string; manifestName: string };
  warnings: string[];
  stats: { elements: number; nodes: number; triangles: number; glbBytes: number; dataBytes: number; packageBytes: number };
}

const dict = <T>(): Record<string, T> => Object.create(null) as Record<string, T>;
const omitted = ['2D raster sheets and registration', 'analytical boundaries and simulation configuration'];
const defaultHierarchy: readonly ScvHierarchyField[] = ['level', 'category', 'family', 'type'];
const text = (value: unknown): string => value == null ? '' : typeof value === 'string' ? value : JSON.stringify(value) ?? '';
function outputLimit(value = SCV_EXPORT_DEFAULT_MAX_BYTES): number {
  if (!Number.isSafeInteger(value) || value < 1 || value > 0x7fffffff) throw new Error('SCV maxBytes must be a positive integer no larger than 2 GiB − 1.');
  return value;
}
function checkSize(size: number, limit: number): void {
  if (!Number.isSafeInteger(size) || size > limit) throw new Error(`SCV output exceeds the configured limit (${limit} bytes).`);
}
function utf8Size(value: string, limit: number): number {
  checkSize(value.length, limit);
  let bytes = 0;
  for (let i = 0; i < value.length; i++) {
    const code = value.charCodeAt(i);
    if (code < 0x80) bytes++;
    else if (code < 0x800) bytes += 2;
    else if (code >= 0xd800 && code <= 0xdbff && i + 1 < value.length && value.charCodeAt(i + 1) >= 0xdc00 && value.charCodeAt(i + 1) <= 0xdfff) { bytes += 4; i++; }
    else bytes += 3;
    if (bytes > limit) checkSize(bytes, limit);
  }
  return bytes;
}
export function scvBasename(value: string): string {
  let name = value.split(/[\\/]/u).at(-1)!.replace(/\.(?:zip|scv|glb|rvt)$/iu, '')
    .replace(/[<>:"/\\|?*\u0000-\u001f\u007f]/gu, '_').replace(/^[. ]+|[. ]+$/gu, '');
  name = Array.from(name).slice(0, 100).join('').replace(/[. ]+$/u, '') || 'model';
  return /^(?:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|$)/iu.test(name) ? `model_${name}` : name;
}
function scaleMeters(model: BimModel): number {
  const scale = model.units?.length === 'm' ? 1 : model.units?.length === 'mm' ? .001 : model.units?.length === 'ft' ? .3048 : undefined;
  if (scale === undefined) throw new Error('Confirm the model length unit before exporting SCV.');
  return scale;
}
function createdAt(options: ScvExportOptions): Date {
  const date = options.createdAt ?? new Date();
  if (!Number.isFinite(date.getTime())) throw new Error('SCV export time is invalid.');
  return date;
}

interface Detail extends ScvParameterDetail { scope: 'instance' | 'type' | 'family' }
function propertyDetails(model: BimModel, component: BimComponent, scope: Detail['scope']): Detail[] {
  const index = scope === 'instance' ? 0 : scope === 'type' ? 1 : 2;
  const reference = component.propertyRefs?.[index];
  // Use the shared property store for values and provenance. Its decode cache is bounded.
  const groups: PropertyGroups = index === 0 ? component.properties : index === 1 ? component.typeProperties : component.familyProperties;
  const data = model.parameterDictionary;
  const record = reference == null ? undefined : model.indexedProperties?.records[reference];
  const details: Detail[] = [];
  if (data && record) {
    for (let i = 0; i < record.rows.length; i += 4) {
      const definition = data.definitions[record.rows[i]];
      const name = data.names[definition[0]];
      const value = groups['参数']?.[name];
      details.push({ n: name, v: text(value), g: data.groups[definition[2]] || '参数', scope });
    }
    // Raw values and source identity have their own names and groups; do not mix units.
    for (const group of ['数值原始值（Revit 内部单位）', '来源标识'])
      for (const [name, value] of Object.entries(groups[group] ?? {})) details.push({ n: name, v: text(value), g: group, scope });
  } else {
    for (const [group, values] of Object.entries(groups))
      for (const [name, value] of Object.entries(values)) details.push({ n: name, v: text(value), g: group, scope });
  }
  return details.sort((a, b) => a.g < b.g ? -1 : a.g > b.g ? 1 : a.n < b.n ? -1 : a.n > b.n ? 1 : 0);
}
function detailOutput(detail: Detail): ScvParameterDetail {
  return { n: detail.n, v: detail.v, g: detail.scope === 'instance' ? detail.g : `${detail.scope === 'type' ? 'Type' : 'Family'} / ${detail.g}` };
}
function sourceIdentity(component: BimComponent) {
  const source = component.quantitySnapshot?.sourceElement;
  const group = component.properties['来源标识'] ?? {};
  return { uniqueId: source?.uniqueId || text(group.UniqueId) || component.id,
    elementId: source?.elementId || text(group.ElementId), documentScope: source?.documentScope || text(group.DocumentScope),
    linkInstanceScope: source?.linkInstanceScope || text(group.LinkInstanceScope) };
}
function keyToken(value: string): string {
  // Hash only organizational type keys, with explicit collision checks below. Element IDs are never hashed.
  let hash = 0xcbf29ce484222325n;
  for (const byte of strToU8(value)) hash = BigInt.asUintN(64, (hash ^ BigInt(byte)) * 0x100000001b3n);
  return hash.toString(16).padStart(16, '0');
}

/** One element at a time; the caller owns element retention or disk serialization. */
export function createScvDataBuilder(model: BimModel, geometry: ScvGeometryMetadata, options: ScvExportOptions = {}, dataLimit = outputLimit(options.maxBytes)) {
  bindIndexedProperties(model);
  if (!Number.isSafeInteger(dataLimit) || dataLimit < 1 || dataLimit > 0xffffffff) throw new Error('SCV raw JSON entry limit must fit ZIP32.');
  const scale = scaleMeters(model), limit = dataLimit;
  const hierarchy = options.hierarchy ?? defaultHierarchy;
  if (hierarchy.length > 8 || hierarchy.some(field => !defaultHierarchy.includes(field))) throw new Error('SCV hierarchy must contain at most eight supported fields.');
  for (const mapping of options.parameterMappings ?? [])
    if (!mapping.source || !mapping.target || mapping.scope && !['instance', 'type', 'family'].includes(mapping.scope)) throw new Error('SCV parameter mapping is invalid.');
  const data: ScvData = {
    schemaVersion: 3, project: { project: model.source?.modelName || model.name, export_view: model.source?.viewName || '',
      export_time: createdAt(options).toISOString(), fbx_path: '', glb_path: `${scvBasename(options.basename ?? model.name)}.glb` },
    fbx_node_name_hint: 'Stable BV component node names', site: {}, levels: [], spaces: [], analyticalSchemes: [], analytical: { entities: [] },
    phases: [], types: dict(), elements: dict(), elementsByFbxName: dict(), groups: dict(), families: dict(),
    bv: { converter: 'BRIGHT VISION SCV adapter', version: SCV_EXPORT_VERSION, coordinates: 'source axes, metres; element bbox in feet',
      originMeters: [...geometry.originMeters], source: model.source, omitted: [...omitted] },
  };
  const typeKeys = new Map<string, string>(), familyTypes = new Map<string, Set<string>>();
  const indexedTypes = new Map<string, string>();
  const seen = new Set<string>();
  let approximateBytes = 1024;
  let finished = false;
  function makeElement(component: BimComponent): ScvElement {
    if (finished) throw new Error('SCV data builder is already finished.');
    if (!component.id || seen.has(component.id)) throw new Error('Duplicate or empty BV component identity.');
    seen.add(component.id);
    const name = geometry.componentNodeNames[component.id];
    if (!name) throw new Error(`SCV geometry is missing the component node: ${component.id}`);
    const identity = sourceIdentity(component);
    const details = options.includeProperties === false ? [] : (['family', 'type', 'instance'] as const).flatMap(scope => propertyDetails(model, component, scope));
    // Immutable dictionary references identify shared type/family values. Avoid
    // stringifying and hashing the same large type key for every instance;
    // every element still keeps its complete parameter details in the output.
    const typeReference = model.parameterDictionary && model.indexedProperties && component.propertyRefs
      ? JSON.stringify([identity.documentScope, component.category, component.family, component.type, component.propertyRefs[1], component.propertyRefs[2]]) : undefined;
    let typeId = typeReference === undefined ? undefined : indexedTypes.get(typeReference);
    if (typeId === undefined) {
      const typeDetails = details.filter(detail => detail.scope !== 'instance').map(detailOutput);
      const typeKey = JSON.stringify([identity.documentScope, component.category, component.family, component.type, typeDetails]);
      typeId = `bvtype_${keyToken(typeKey)}`;
      if (typeKeys.has(typeId) && typeKeys.get(typeId) !== typeKey) throw new Error('SCV organizational type identity collision.');
      typeKeys.set(typeId, typeKey);
      if (!Object.hasOwn(data.types, typeId)) data.types[typeId] = { category: component.category, family: component.family, type: component.type, param_details: typeDetails };
      if (typeReference !== undefined) indexedTypes.set(typeReference, typeId);
    }
    const parameters = dict<string>();
    // Raw Revit values remain visible in param_details, separate from their display values.
    for (const detail of details) if (detail.g !== '数值原始值（Revit 内部单位）' && detail.g !== '来源标识') parameters[detail.n] = detail.v;
    const level = component.levelNames[0] ?? '';
    Object.assign(parameters, { Category: component.category, Family: component.family, Type: component.type, Level: level });
    hierarchy.forEach((field, index) => { parameters[`HierarchyL${index + 1}`] = field === 'level' ? level : component[field]; });
    for (const mapping of options.parameterMappings ?? []) {
      let found: Detail | undefined;
      for (let index = details.length - 1; index >= 0; index--) {
        const detail = details[index];
        if (detail.n === mapping.source && (!mapping.scope || detail.scope === mapping.scope) && (!mapping.group || detail.g === mapping.group)) { found = detail; break; }
      }
      if (found) parameters[mapping.target] = found.v;
    }
    const bounds = geometry.componentBoundsMeters[component.id];
    const element: ScvElement = { uniqueId: identity.uniqueId, category: component.category, family: component.family, type: component.type,
      typeId, level, levelInferred: false, room: parameters.Room || parameters.RoomName || '', space: parameters.Space || parameters.SpaceName || '',
      fbx_node_name: name, parameters, param_details: details.map(detailOutput),
      bv_source: { componentId: component.id, elementId: identity.elementId, documentScope: identity.documentScope, linkInstanceScope: identity.linkInstanceScope } };
    if (bounds) {
      if ([...bounds.min, ...bounds.max].some(value => !Number.isFinite(value))) throw new Error('SCV element bounds are not finite.');
      element.bbox = [bounds.min.map(value => value / .3048), bounds.max.map(value => value / .3048)];
    }
    if (!familyTypes.has(component.family)) familyTypes.set(component.family, new Set());
    familyTypes.get(component.family)!.add(component.type);
    return element;
  }
  function element(component: BimComponent): ScvElement {
    const row = makeElement(component);
    approximateBytes += utf8Size(JSON.stringify(row), limit - approximateBytes);
    checkSize(approximateBytes, limit);
    return row;
  }
  // The disk writer already accounts for every encoded UTF-8 byte, including
  // the key and separators. Do not stringify and count the same row twice.
  function serializedElement(component: BimComponent): string {
    return JSON.stringify(makeElement(component));
  }
  function finish(): ScvData {
  if (finished) throw new Error('SCV data builder is already finished.');
  if (seen.size !== model.components.length) throw new Error('SCV data builder did not export every component.');
  finished = true;
  for (const [name, id] of Object.entries(geometry.elementsByNodeName)) {
    if (!seen.has(id)) throw new Error('SCV node references an unknown component.');
    data.elementsByFbxName[name] = id;
  }
  for (const component of model.components)
    if (data.elementsByFbxName[geometry.componentNodeNames[component.id]] !== component.id) throw new Error('SCV parent node and element mapping do not agree.');
  data.levels = model.levels.map((level, index) => {
    if (level.elevation !== undefined && !Number.isFinite(level.elevation)) throw new Error('SCV level elevation is not finite.');
    return { id: `bvlevel_${index}`, name: level.name, included: true, ...(level.elevation === undefined ? {} : {
      elevationMeters: level.elevation * scale - geometry.originMeters[2], projectElevationMeters: level.elevation * scale }) };
  });
  for (const [family, types] of familyTypes) data.families[family] = [...types].sort();
  return data;
  }
  return { data, element, serializedElement, finish };
}

/** Constructs the same schema in memory for the browser API. */
export function buildScvData(model: BimModel, geometry: ScvGeometryMetadata, options: ScvExportOptions = {}): ScvData {
  const builder = createScvDataBuilder(model, geometry, options);
  for (const component of model.components) builder.data.elements[component.id] = builder.element(component);
  return builder.finish();
}

function jsonBytes(value: unknown, limit: number): Uint8Array {
  const json = JSON.stringify(value);
  utf8Size(json, limit); // Count before allocating the UTF-8 output buffer.
  const bytes = strToU8(json);
  checkSize(bytes.byteLength, limit);
  return bytes;
}

export function createScvPackageMetadata(model: BimModel, glb: GlbExportMetadata, options: ScvExportOptions = {}) {
  const date = createdAt(options), basename = scvBasename(options.basename ?? model.name);
  const files = { glbName: `${basename}.glb`, dataName: `${basename}_data.json`, manifestName: `${basename}_manifest.json` };
  const warnings = [...new Set([...model.warnings, ...glb.warnings,
    'SCV includes 3D geometry and BIM properties; 2D raster sheets and analytical/simulation data are not included.',
    'Compatibility follows the inspected cloud format; server ingestion has not been verified.'])];
  const manifest = {
    ProjectTitle: model.source?.modelName || model.name, ExportTimestampUtc: date.toISOString(),
    ExporterVersion: `BRIGHT VISION SCV ${SCV_EXPORT_VERSION}`, RevitVersion: model.source?.revitVersion || '',
    Selected3DView: { Name: model.source?.viewName || '', Id: model.source?.viewUniqueId || '' },
    GlbFileName: files.glbName, JsonFileName: files.dataName, ScreenshotFileName: null,
    Placeables: {}, HierarchyMapping: {},
    ParameterMapping: (options.parameterMappings ?? []).map(mapping => ({ RevitParameterName: mapping.source, JsonName: mapping.target, Include: true, Source: mapping.scope || 'BV parameter', SampleValue: '' })),
    ElementsScanned: model.components.length, ElementsExportedToJson: model.components.length,
    GlbNodesExported: Object.keys(glb.elementsByNodeName).length, SkippedElementCount: 0, SkippedElements: [], Warnings: warnings,
    BV: { converter: 'BRIGHT VISION', schema: 'BV.SCV/1', hierarchy: [...(options.hierarchy ?? defaultHierarchy)], limitations: omitted },
  };
  return { date, basename, files, warnings, manifest };
}

/** Produces a local ordinary-ZIP SCV package. Upload is a separate, explicit user action. */
export async function exportScv(model: BimModel, options: ScvExportOptions = {}): Promise<ScvExportResult> {
  const limit = outputLimit(options.maxBytes), date = createdAt(options), basename = scvBasename(options.basename ?? model.name);
  options.onProgress?.({ phase: 'Exporting SCV geometry', progress: .05 });
  const glb = await exportGlb(model, { coordinateSystem: 'source', maxBytes: limit, includeProperties: false });
  checkSize(glb.bytes.byteLength, limit);
  options.onProgress?.({ phase: 'Mapping SCV properties', progress: .6 });
  const settings = { ...options, createdAt: date, basename };
  const data = buildScvData(model, glb, settings);
  const { files, warnings, manifest } = createScvPackageMetadata(model, glb, settings);
  const dataBytes = jsonBytes(data, limit - glb.bytes.byteLength), manifestBytes = jsonBytes(manifest, limit - glb.bytes.byteLength - dataBytes.byteLength);
  const rawBytes = glb.bytes.byteLength + dataBytes.byteLength + manifestBytes.byteLength;
  // Conservative deflate expansion + ZIP headers. Check before allocating the archive.
  const overhead = Object.values(files).reduce((sum, name) => sum + 128 + strToU8(name).length * 2, 22);
  checkSize(rawBytes + Math.ceil(rawBytes / 1000) + overhead, limit);
  options.onProgress?.({ phase: 'Packing SCV', progress: .85 });
  const zipDate = new Date(Math.min(new Date('2099-12-31T00:00:00Z').getTime(), Math.max(new Date('1980-01-02T00:00:00Z').getTime(), date.getTime())));
  const bytes = zipSync({ [files.glbName]: glb.bytes, [files.dataName]: dataBytes, [files.manifestName]: manifestBytes }, { level: 6, mtime: zipDate });
  checkSize(bytes.byteLength, limit);
  options.onProgress?.({ phase: 'SCV ready', progress: 1 });
  return { bytes, filename: `${basename}.scv`, files, warnings,
    stats: { elements: model.components.length, nodes: Object.keys(glb.elementsByNodeName).length,
      triangles: glb.stats.triangles, glbBytes: glb.bytes.byteLength, dataBytes: dataBytes.byteLength, packageBytes: bytes.byteLength } };
}
