import { Color, Matrix4, SRGBColorSpace } from 'three';
import type { BimComponent, BimGeometry, BimModel, PropertyGroups } from './model.ts';
import { bindIndexedProperties } from './property-store.ts';
import { QUANTITY_KEYS, summarizeQuantities, type QuantitySourceElement } from './quantities.ts';
import { bfastParts, flattenVim, vimOutputLimit, vimStringParts, VimOutputLimitError, type BinaryParts, type BufferEntry } from './vim-buffers.ts';
export { VIM_EXPORT_MAX_BYTES, VIM_EXPORT_DEFAULT_MAX_BYTES } from './vim-buffers.ts';

/** Independent writer for the published VIM 1.0 / object-model 5.7 specification.
 * References: https://github.com/vimaec/vim-format/tree/develop/docs
 * BFAST range records start at byte 32, as implemented by the official readers.
 * The older prose description's byte-64 range offset is incorrect.
 */
export const VIM_EXPORT_VERSION = '1.0.0';
export interface VimExportOptions {
  createdAt?: Date;
  modelId?: string;
  revisionId?: string;
  sourceManifest?: Record<string, unknown>;
  maxBytes?: number;
}
export interface VimExportResult {
  bytes: Uint8Array;
  warnings: string[];
  stats: { elements: number; instances: number; meshes: number; triangles: number };
}
export interface VimExportPartsResult extends BinaryParts {
  warnings: string[];
  stats: VimExportResult['stats'];
}
type Cell = string | number | bigint;
type Row = Record<string, Cell>;
type Table = { columns: string[]; rows: Row[] };
const encoder = new TextEncoder();
const littleEndian = new Uint8Array(new Uint32Array([1]).buffer)[0] === 1;
const own = (value: object, key: string) => Object.hasOwn(value, key);
const json = (value: unknown): string => JSON.stringify(value) ?? '';
const label = (value: unknown): string => typeof value === 'string' ? value : '';
const safeText = (value: string): string => {
  if (value.includes('\0')) throw new Error('VIM export cannot store text containing a NUL character.');
  return value;
};
const pipeEscape = (value: string): string => value.replaceAll('\\', '\\\\').replaceAll('|', '\\|');
const numericId = (value: string | undefined): bigint => {
  if (!value || !/^-?\d+$/u.test(value)) return -1n;
  const number = BigInt(value);
  return number >= -(2n ** 63n) && number < 2n ** 63n ? number : -1n;
};

function integers(values: ArrayLike<number>, width = 4): Uint8Array {
  const direct = littleEndian && width === 4 && values instanceof Int32Array;
  const bytes = direct ? new Uint8Array(values.buffer, values.byteOffset, values.byteLength) : new Uint8Array(values.length * width);
  const view = direct ? null : new DataView(bytes.buffer);
  for (let i = 0; i < values.length; i++) {
    const value = values[i]!;
    if (!Number.isSafeInteger(value) || value < (width === 4 ? -2147483648 : 0) || value > (width === 4 ? 2147483647 : 65535))
      throw new Error('VIM integer index is outside the supported range.');
    if (view) { if (width === 4) view.setInt32(i * 4, value, true); else view.setUint16(i * 2, value, true); }
  }
  return bytes;
}

function floats(values: ArrayLike<number>, width = 4): Uint8Array {
  const direct = littleEndian && (width === 4 && values instanceof Float32Array || width === 8 && values instanceof Float64Array);
  const typed = values as Float32Array | Float64Array;
  const bytes = direct ? new Uint8Array(typed.buffer, typed.byteOffset, typed.byteLength) : new Uint8Array(values.length * width);
  const view = direct ? null : new DataView(bytes.buffer);
  for (let i = 0; i < values.length; i++) {
    const value = values[i]!;
    if (!Number.isFinite(value) || (width === 4 && !Number.isFinite(Math.fround(value)))) throw new Error('VIM numeric data contains a non-finite value.');
    if (view) { if (width === 4) view.setFloat32(i * 4, value, true); else view.setFloat64(i * 8, value, true); }
  }
  return bytes;
}

function sourceIdentity(component: BimComponent): QuantitySourceElement | undefined {
  if (component.quantitySnapshot) return component.quantitySnapshot.sourceElement;
  const group = component.properties['来源标识'];
  if (!group || !label(group.UniqueId) || !label(group.DocumentScope)) return undefined;
  return {
    uniqueId: label(group.UniqueId), elementId: label(group.ElementId),
    documentScope: label(group.DocumentScope), linkInstanceScope: label(group.LinkInstanceScope),
  };
}

function checkMatrix(matrix: ArrayLike<number>): Matrix4 {
  if (matrix.length !== 16 || Array.from(matrix).some(n => !Number.isFinite(n))) throw new Error('VIM export requires a finite 4×4 transform.');
  if (matrix[3] !== 0 || matrix[7] !== 0 || matrix[11] !== 0 || matrix[15] !== 1) throw new Error('VIM export requires affine transforms.');
  const result = new Matrix4().fromArray(matrix);
  if (Math.abs(result.determinant()) < 1e-20) throw new Error('VIM export cannot preserve a singular transform.');
  return result;
}

interface ElementGroup { components: BimComponent[]; source?: QuantitySourceElement; elementIndex: number }
interface Placement { nodeIndex: number; elementIndex: number; componentId: string; nodeId: string; meshIndex: number; mirrored: boolean; matrix: number[] }
interface Mesh { geometry: BimGeometry; materialIndex: number; mirrored: boolean }

/** Exports the complete loaded snapshot. Visibility/selection never silently changes its scope. */
export function exportVim(model: BimModel, options: VimExportOptions = {}): VimExportResult {
  const result = exportVimParts(model, options);
  return { bytes: flattenVim(result), warnings: result.warnings, stats: result.stats };
}
export function exportVimParts(model: BimModel, options: VimExportOptions = {}): VimExportPartsResult {
  // VIM Worker 接收紧凑属性传输视图，转换时按记录读取；不要求 UI 预先展开全部属性。
  bindIndexedProperties(model);
  const limit = vimOutputLimit(options.maxBytes);
  const unit = model.units?.length;
  const scale = unit === 'm' ? 1 : unit === 'mm' ? 0.001 : unit === 'ft' ? 0.3048 : undefined;
  if (scale === undefined) throw new Error('Confirm the model length unit before exporting VIM.');
  if (!model.components.length) throw new Error('There is no model to export.');
  const warnings = [...model.warnings];
  const warn = (message: string) => { if (!warnings.includes(message)) warnings.push(message); };
  const source = options.sourceManifest ?? model.source;
  const groups = new Map<string, ElementGroup>(); const componentIds = new Set<string>();
  for (const component of model.components) {
    if (!component.id || componentIds.has(component.id)) throw new Error('Duplicate or empty BV component identity.');
    componentIds.add(component.id);
    const identity = sourceIdentity(component);
    const key = identity ? json([identity.documentScope, identity.linkInstanceScope, identity.uniqueId, identity.elementId]) : json(['scene', component.id]);
    const group = groups.get(key);
    if (group) group.components.push(component);
    else groups.set(key, { components: [component], source: identity, elementIndex: groups.size });
  }
  const elementGroups = [...groups.values()];
  const tables = new Map<string, Table>();
  const table = (name: string, columns: string[]): Table => { const value = { columns, rows: [] as Row[] }; tables.set(name, value); return value; };
  const elements = table('Vim.Element', ['long:Id', 'string:UniqueId', 'string:Name', 'string:Type', 'string:FamilyName',
    'float:Location.X', 'float:Location.Y', 'float:Location.Z', 'index:Vim.BimDocument:BimDocument', 'index:Vim.Category:Category', 'index:Vim.Level:Level']);
  // Real source objects come first; synthetic organizational records never carry geometry or quantities.
  elements.rows.push(...elementGroups.map(() => ({})));
  const documents = table('Vim.BimDocument', ['string:Name', 'string:Title', 'string:Guid', 'string:Product', 'string:Version', 'byte:IsMetric', 'byte:IsLinked', 'index:Vim.BimDocument:Parent', 'index:Vim.Element:Element']);
  const categories = table('Vim.Category', ['long:Id', 'string:Name', 'string:BuiltInCategory', 'index:Vim.Category:Parent']);
  const levels = table('Vim.Level', ['double:Elevation', 'double:ProjectElevation', 'index:Vim.Element:Element']);
  const families = table('Vim.Family', ['index:Vim.Element:Element', 'index:Vim.Category:FamilyCategory']);
  const types = table('Vim.FamilyType', ['index:Vim.Element:Element', 'index:Vim.Family:Family']);
  const familyInstances = table('Vim.FamilyInstance', ['index:Vim.Element:Element', 'index:Vim.FamilyType:FamilyType']);
  const nodes = table('Vim.Node', ['index:Vim.Element:Element']);
  const materials = table('Vim.Material', ['string:Name', 'double:Color.X', 'double:Color.Y', 'double:Color.Z', 'double:Transparency', 'index:Vim.Element:Element']);
  const descriptors = table('Vim.ParameterDescriptor', ['string:Name', 'string:Group', 'string:ParameterType', 'int:StorageType', 'byte:IsInstance', 'index:Vim.DisplayUnit:DisplayUnit']);
  const parameters = table('Vim.Parameter', ['index:Vim.Element:Element', 'index:Vim.ParameterDescriptor:ParameterDescriptor', 'string:Value']);
  const displayUnits = table('Vim.DisplayUnit', ['string:Spec', 'string:Type', 'string:Label']);
  const descriptorIds = new Map<string, number>(); const displayUnitIds = new Map<string, number>();
  // Flex 1.4.2.3 dereferences this relation when reading parameters. The public
  // schema allows -1, but official exporter files use a real empty DisplayUnit
  // row for text/unknown units. Preserve that convention instead of a null link.
  displayUnits.rows.push({ 'string:Spec': '', 'string:Type': '', 'string:Label': '' });
  displayUnitIds.set('', 0);
  const addParameter = (element: number, group: string, name: string, value: unknown, unitName = '') => {
    let unitIndex = 0;
    if (unitName) {
      unitIndex = displayUnitIds.get(unitName) ?? displayUnits.rows.length;
      if (!displayUnitIds.has(unitName)) {
        displayUnitIds.set(unitName, unitIndex);
        displayUnits.rows.push({ 'string:Spec': 'BV.SI', 'string:Type': unitName, 'string:Label': unitName });
      }
    }
    const number = typeof value === 'number' && Number.isFinite(value);
    const key = json([group, name, number, unitName]);
    let descriptor = descriptorIds.get(key);
    if (descriptor === undefined) {
      descriptor = descriptors.rows.length; descriptorIds.set(key, descriptor);
      descriptors.rows.push({ 'string:Name': name, 'string:Group': group, 'string:ParameterType': unitName ? 'BV.SI snapshot' : 'BV exported property',
        'int:StorageType': number ? 2 : 3, 'byte:IsInstance': 1, 'index:Vim.DisplayUnit:DisplayUnit': unitIndex });
    }
    const native = typeof value === 'string' ? value : json(value);
    const display = unitName && number ? `${native} ${unitName}` : native;
    parameters.rows.push({ 'index:Vim.Element:Element': element, 'index:Vim.ParameterDescriptor:ParameterDescriptor': descriptor,
      'string:Value': pipeEscape(native) + (display === native ? '' : `|${pipeEscape(display)}`) });
  };
  const synthetic = (name: string, kind: string, document = -1, category = -1): number => {
    const index = elements.rows.length;
    elements.rows.push({ 'long:Id': -1n, 'string:UniqueId': `BV:${kind}:${index}`, 'string:Name': name, 'string:Type': kind,
      'index:Vim.BimDocument:BimDocument': document, 'index:Vim.Category:Category': category, 'index:Vim.Level:Level': -1 });
    addParameter(index, 'BRIGHT VISION', 'BV.RecordKind', `synthetic-${kind}`);
    return index;
  };
  const docIds = new Map<string, number>(); const categoryIds = new Map<string, number>(); const levelIds = new Map<string, number>();
  const documentIndex = (identity?: QuantitySourceElement): number => {
    const key = json([identity?.documentScope ?? label(source?.documentScope), identity?.linkInstanceScope ?? 'root']);
    let index = docIds.get(key);
    if (index !== undefined) return index;
    index = documents.rows.length; docIds.set(key, index);
    const linked = !!identity?.linkInstanceScope && identity.linkInstanceScope !== 'root';
    const title = !linked ? label(source?.sourceDocument) || model.name : identity?.documentScope || model.name;
    const element = synthetic(title, 'BimDocument', index);
    documents.rows.push({ 'string:Name': title, 'string:Title': title, 'string:Guid': key, 'string:Product': 'BRIGHT VISION',
      'string:Version': label(source?.exporterVersion), 'byte:IsMetric': 1, 'byte:IsLinked': linked ? 1 : 0,
      'index:Vim.BimDocument:Parent': -1, 'index:Vim.Element:Element': element });
    addParameter(element, 'BRIGHT VISION', 'BV.Source', source ?? { scope: 'unknown', modelName: model.name });
    return index;
  };
  const categoryIndex = (component: BimComponent): number => {
    const key = json([component.categoryCode, component.category]);
    let index = categoryIds.get(key); if (index !== undefined) return index;
    index = categories.rows.length; categoryIds.set(key, index);
    categories.rows.push({ 'long:Id': numericId(component.categoryCode), 'string:Name': component.category || 'Unclassified',
      'string:BuiltInCategory': component.categoryCode ?? '', 'index:Vim.Category:Parent': -1 });
    return index;
  };
  const levelIndex = (name: string, document: number): number => {
    const key = json([document, name]); let index = levelIds.get(key); if (index !== undefined) return index;
    index = levels.rows.length; levelIds.set(key, index);
    const candidates = model.levels.filter(level => level.name === name);
    const known = candidates.length === 1 && Number.isFinite(candidates[0]!.elevation) ? candidates[0]!.elevation! * scale : undefined;
    const element = synthetic(name, 'Level', document);
    // The target numeric field cannot encode missingness; retain explicit status alongside it.
    levels.rows.push({ 'double:Elevation': known ?? 0, 'double:ProjectElevation': known ?? 0, 'index:Vim.Element:Element': element });
    addParameter(element, 'BRIGHT VISION', 'BV.ElevationStatus', known === undefined ? 'unavailable; VIM numeric placeholder is zero' : 'available');
    if (known !== undefined) addParameter(element, 'BRIGHT VISION', 'BV.Elevation', known, 'm');
    else warn('Some level elevations are unavailable; their numeric VIM elevation is a zero placeholder with an explicit status parameter.');
    return index;
  };
  const addGroups = (element: number, prefix: string, props: PropertyGroups) => {
    for (const [group, values] of Object.entries(props)) for (const [name, value] of Object.entries(values))
      addParameter(element, `${prefix} / ${group}`, name, value);
  };
  for (const group of elementGroups) {
    const first = group.components[0]!; const index = group.elementIndex;
    const document = documentIndex(group.source); const category = categoryIndex(first);
    const names = [...new Set(group.components.flatMap(component => component.levelNames))];
    const level = names.length === 1 ? levelIndex(names[0]!, document) : -1;
    if (group.components.some(component => component.category !== first.category || component.family !== first.family || component.type !== first.type))
      warn('Some records of the same source object disagree on classification; the first display classification is used and all source properties are preserved separately.');
    const matrix = checkMatrix(first.matrix).elements;
    elements.rows[index] = { 'long:Id': numericId(group.source?.elementId), 'string:UniqueId': group.source?.uniqueId ?? `BV:${first.id}`,
      'string:Name': first.name, 'string:Type': first.type, 'string:FamilyName': first.family,
      'float:Location.X': matrix[12]! * scale, 'float:Location.Y': matrix[13]! * scale, 'float:Location.Z': matrix[14]! * scale,
      'index:Vim.BimDocument:BimDocument': document, 'index:Vim.Category:Category': category, 'index:Vim.Level:Level': level };
    addParameter(index, 'BRIGHT VISION', 'BV.RecordKind', 'source-object');
    addParameter(index, 'BRIGHT VISION', 'BV.SceneComponentIds', group.components.map(component => component.id));
    addParameter(index, 'BRIGHT VISION', 'BV.LevelNames', names);
    addParameter(index, 'BRIGHT VISION', 'BV.ExportScope', label(source?.scope) || 'unknown');
    if (group.source) for (const [key, value] of Object.entries(group.source)) addParameter(index, 'BRIGHT VISION', `BV.Source.${key}`, value);
    else warn('Some components have no native Revit identity; BV scene identity is retained instead.');
    // No native family/type IDs are guaranteed in this ZIP contract. Do not merge by display name.
    if (first.family || first.type) {
      let family = -1;
      if (first.family) {
        family = families.rows.length;
        const element = synthetic(first.family, 'Family', document, category);
        families.rows.push({ 'index:Vim.Element:Element': element, 'index:Vim.Category:FamilyCategory': category });
        addGroups(element, 'Family', first.familyProperties);
      }
      if (first.type) {
        const type = types.rows.length; const element = synthetic(first.type, 'FamilyType', document, category);
        types.rows.push({ 'index:Vim.Element:Element': element, 'index:Vim.Family:Family': family });
        familyInstances.rows.push({ 'index:Vim.Element:Element': index, 'index:Vim.FamilyType:FamilyType': type });
        addGroups(element, 'Type', first.typeProperties);
      }
    }
    const seenProps = new Set<string>();
    for (const component of group.components) {
      const signature = json([component.properties, component.typeProperties, component.familyProperties]);
      if (seenProps.has(signature)) continue;
      const suffix = group.components.length > 1 ? ` [${component.id}]` : '';
      addGroups(index, `Instance${suffix}`, component.properties);
      addGroups(index, `Type${suffix}`, component.typeProperties);
      addGroups(index, `Family${suffix}`, component.familyProperties);
      seenProps.add(signature);
    }
    const quantity = summarizeQuantities(group.components);
    addParameter(index, 'BV Raw quantities', 'Source', 'Revit parameter snapshot; not mesh-derived or regional net quantities');
    for (const metric of QUANTITY_KEYS) {
      const summary = quantity.metrics[metric];
      const status = summary.invalid ? 'invalid' : summary.unavailable ? 'unavailable' : summary.missing ? 'missing' : summary.available ? 'available' : 'missing';
      addParameter(index, 'BV Raw quantities', `${metric}.status`, status);
      if (status === 'available' && summary.value !== null) addParameter(index, 'BV Raw quantities', metric, summary.value, metric === 'length' ? 'm' : metric === 'area' ? 'm2' : 'm3');
    }
  }

  const materialIds = new Map<string, number>(); const colors: number[] = [];
  const materialIndex = (id: string): number => {
    let index = materialIds.get(id); if (index !== undefined) return index;
    const material = model.materials[id]; if (!material) throw new Error(`Missing material ${id}.`);
    index = materials.rows.length; materialIds.set(id, index);
    const raw = material.raw; const value = raw.color; const color = new Color('#b5c4d5');
    if (typeof value === 'string' && /^#(?:[0-9a-f]{3}|[0-9a-f]{6})$/iu.test(value)) color.set(value);
    else if (typeof value === 'number' && Number.isFinite(value)) color.set(value);
    else if (Array.isArray(value) && value.length >= 3 && value.slice(0, 3).every(n => typeof n === 'number' && Number.isFinite(n))) {
      const divisor = Math.max(...value.slice(0, 3)) > 1 ? 255 : 1;
      color.setRGB(value[0] / divisor, value[1] / divisor, value[2] / divisor, SRGBColorSpace);
    }
    const opacity = typeof raw.opacity === 'number' && Number.isFinite(raw.opacity) ? Math.min(1, Math.max(0, raw.opacity)) : 1;
    colors.push(color.r, color.g, color.b, opacity);
    materials.rows.push({ 'string:Name': typeof raw.name === 'string' ? raw.name : id, 'double:Color.X': color.r,
      'double:Color.Y': color.g, 'double:Color.Z': color.b, 'double:Transparency': 1 - opacity, 'index:Vim.Element:Element': -1 });
    if (raw.map || raw.bumpMap) warn('VIM preview exports base material color and opacity. Texture images are embedded as assets, but texture bindings and procedural appearance are not converted.');
    return index;
  };
  const meshIds = new Map<string, number>(); const meshes: Mesh[] = []; const placements: Placement[] = [];
  const mirror = new Matrix4().makeScale(-1, 1, 1);
  let vertices = 0; let corners = 0; let placedTriangles = 0;
  for (const group of elementGroups) for (const component of group.components) {
    const componentMatrix = checkMatrix(component.matrix);
    for (const id of component.nodeIds) {
      const node = model.nodes[id]; if (!node) throw new Error(`Missing scene node ${id}.`);
      const geometry = model.geometries[node.geometryId]; if (!geometry) throw new Error(`Missing geometry ${node.geometryId}.`);
      const world = componentMatrix.clone().multiply(checkMatrix(node.matrix));
      const mirrored = world.determinant() < 0;
      if (mirrored) world.multiply(mirror);
      const material = materialIndex(node.materialId);
      const key = json([node.geometryId, material, mirrored]);
      let mesh = meshIds.get(key);
      if (mesh === undefined) {
        if (!geometry.positions.length || geometry.positions.length % 3 || !geometry.indices.length || geometry.indices.length % 3)
          throw new Error('VIM export requires nonempty triangular meshes.');
        mesh = meshes.length; meshIds.set(key, mesh); meshes.push({ geometry, materialIndex: material, mirrored });
        vertices += geometry.positions.length / 3; corners += geometry.indices.length;
        if (vertices > 2147483647 || corners > 2147483647) throw new Error('VIM geometry exceeds the supported integer index range.');
        if (vertices * 32 + corners * 4 > limit) throw new VimOutputLimitError(vertices * 32 + corners * 4, limit);
      }
      // Three.js uses column vectors/column-major; VIM uses row vectors/row-major.
      // The numeric flat arrays are identical: transpose of the mathematical matrix
      // cancels the storage-order change. Translation remains at indices 12..14.
      const values = world.elements.slice();
      values[12] *= scale; values[13] *= scale; values[14] *= scale;
      if (values.some(value => Math.abs(Math.fround(value) - value) > 0.001)) warn('Some world transforms lose more than 1 mm or equivalent matrix precision when stored in VIM float32.');
      placements.push({ nodeIndex: placements.length, elementIndex: group.elementIndex, componentId: component.id, nodeId: id, meshIndex: mesh, mirrored, matrix: values });
      nodes.rows.push({ 'index:Vim.Element:Element': group.elementIndex });
      placedTriangles += geometry.indices.length / 3;
    }
  }
  if (!placements.length) throw new Error('The model has no renderable geometry to export.');
  const positions = new Float32Array(vertices * 3); const normals = new Float32Array(vertices * 3); const uv = new Float32Array(vertices * 2);
  const indices = new Int32Array(corners); const submeshOffsets: number[] = []; const submeshMaterials: number[] = [];
  let vertexOffset = 0; let indexOffset = 0; let hasNormals = true; let hasUv = false;
  for (const mesh of meshes) {
    const geometry = mesh.geometry; const count = geometry.positions.length / 3;
    submeshOffsets.push(indexOffset); submeshMaterials.push(mesh.materialIndex);
    for (let i = 0; i < geometry.positions.length; i++) {
      const n = geometry.positions[i]! * scale * (mesh.mirrored && i % 3 === 0 ? -1 : 1);
      if (!Number.isFinite(n) || !Number.isFinite(Math.fround(n))) throw new Error('Mesh positions cannot be represented by VIM.');
      positions[vertexOffset * 3 + i] = n;
    }
    if (geometry.normals?.length === geometry.positions.length) {
      for (let i = 0; i < geometry.normals.length; i++) normals[vertexOffset * 3 + i] = geometry.normals[i]! * (mesh.mirrored && i % 3 === 0 ? -1 : 1);
    } else hasNormals = false;
    if (geometry.uv?.length === count * 2) { uv.set(geometry.uv, vertexOffset * 2); hasUv = true; }
    for (let i = 0; i < geometry.indices.length; i += 3) for (let j = 0; j < 3; j++) {
      const local = geometry.indices[i + (mesh.mirrored && j > 0 ? 3 - j : j)]!;
      if (!Number.isInteger(local) || local < 0 || local >= count) throw new Error('Mesh triangle index is outside its vertex range.');
      indices[indexOffset + i + j] = local + vertexOffset;
    }
    vertexOffset += count; indexOffset += geometry.indices.length;
  }
  const geometryEntries: BufferEntry[] = [
    ['meta', new Uint8Array([0x63, 0xd0, 109, 0, 2, 0, 1, 0])], // metres, Z-up, right-handed
    ['g3d:vertex:position:0:float32:3', floats(positions)],
    ['g3d:corner:index:0:int32:1', integers(indices)],
    ['g3d:mesh:submeshoffset:0:int32:1', integers(meshes.map((_, i) => i))],
    ['g3d:submesh:indexoffset:0:int32:1', integers(submeshOffsets)],
    ['g3d:submesh:material:0:int32:1', integers(submeshMaterials)],
    ['g3d:instance:transform:0:float32:16', floats(placements.flatMap(p => p.matrix))],
    ['g3d:instance:mesh:0:int32:1', integers(placements.map(p => p.meshIndex))],
    ['g3d:instance:parent:0:int32:1', integers(placements.map(() => -1))],
    ['g3d:instance:flags:0:uint16:1', integers(placements.map(() => 0), 2)],
    ['g3d:instance:element:0:int32:1', integers(placements.map(p => p.elementIndex))],
    ['g3d:material:color:0:float32:4', floats(colors)],
    ['g3d:material:glossiness:0:float32:1', floats(materials.rows.map(() => 0))],
    ['g3d:material:smoothness:0:float32:1', floats(materials.rows.map(() => 0))],
  ];
  if (hasNormals) geometryEntries.push(['g3d:vertex:normal:0:float32:3', floats(normals)]);
  if (hasUv) geometryEntries.push(['g3d:vertex:uv:0:float32:2', floats(uv)]);
  if (Object.keys(model.metadata ?? {}).length) warn('BV supplemental metadata is embedded as JSON assets; native VIM system, space and drawing relationships are not reconstructed.');
  if (model.metadata?.['metadata/drawings.json']) warn('The drawing index is preserved, but source DWG drawing attachments are not embedded in this VIM export.');
  warn('This VIM contains the complete loaded BV snapshot, not the complete original Revit document.');
  warn('Family and type organizational records are synthetic per source object because native type identities are not guaranteed by the BV ZIP contract.');
  const strings: string[] = []; const stringIds = new Map<string, number>();
  const stringIndex = (value: string): number => {
    safeText(value); let index = stringIds.get(value); if (index !== undefined) return index;
    index = strings.length; strings.push(value); stringIds.set(value, index); return index;
  };
  const serializedTables: BufferEntry[] = [];
  for (const [name, value] of tables) {
    if (!value.rows.length) continue;
    const columns: BufferEntry[] = [];
    for (const column of value.columns) {
      const values = value.rows.map(row => own(row, column) ? row[column]! : column.startsWith('string:') ? '' : column.startsWith('index:') ? -1 : 0);
      let data: Uint8Array;
      if (column.startsWith('string:')) data = integers(values.map(cell => stringIndex(String(cell))));
      else if (column.startsWith('long:')) {
        data = new Uint8Array(values.length * 8); const view = new DataView(data.buffer);
        values.forEach((cell, i) => view.setBigInt64(i * 8, BigInt(cell), true));
      } else if (column.startsWith('byte:')) data = Uint8Array.from(values.map(Number));
      else if (column.startsWith('float:') || column.startsWith('double:')) data = floats(values.map(Number), column.startsWith('double:') ? 8 : 4);
      else data = integers(values.map(Number));
      columns.push([column, data]);
    }
    serializedTables.push([name, bfastParts(columns, limit)]);
  }
  const assets: BufferEntry[] = [
    ['bright-vision/source.json', encoder.encode(json({ schema: 'BV.Vim.Source/1', source: source ?? null, metadata: model.metadata ?? {}, modelName: model.name, sourceUnits: model.units, outputUnits: 'm', warnings }))],
    ['bright-vision/mapping.json', encoder.encode(json({ schema: 'BV.Vim.Mapping/1',
      elements: elementGroups.map(group => ({ elementIndex: group.elementIndex, componentIds: group.components.map(c => c.id), source: group.source ?? null })),
      instances: placements.map(({ matrix: _matrix, ...placement }) => placement) }))],
  ];
  for (const [name, texture] of Object.entries(model.textures)) {
    const path = name.startsWith('texture/') ? name : `texture/${name}`;
    if (!/^texture\/[^/\\]+\.(png|jpe?g|webp)$/iu.test(path)) { warn('A nonstandard texture asset path was omitted.'); continue; }
    assets.push([path, texture.bytes]);
  }
  assets[0] = ['bright-vision/source.json', encoder.encode(json({ schema: 'BV.Vim.Source/1', source: source ?? null, metadata: model.metadata ?? {}, modelName: model.name, sourceUnits: model.units, outputUnits: 'm', warnings }))];
  const uuid = (value?: string) => {
    const result = value ?? crypto.randomUUID();
    if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/iu.test(result)) throw new Error('Invalid VIM document or revision GUID.');
    return result;
  };
  const created = (options.createdAt ?? new Date()).toISOString();
  const header = `vim=1.0.0\nschema=5.7.0\nid=${uuid(options.modelId)}\nrevision=${uuid(options.revisionId)}\ngenerator=BRIGHT VISION ZIP to VIM ${VIM_EXPORT_VERSION}\ncreated=${created}\n`;
  const output = bfastParts([
    ['header', encoder.encode(header)], ['assets', bfastParts(assets, limit)], ['entities', bfastParts(serializedTables, limit)],
    ['strings', vimStringParts(strings)], ['geometry', bfastParts(geometryEntries, limit)],
  ], limit);
  return { ...output, warnings, stats: { elements: elementGroups.length, instances: placements.length, meshes: meshes.length, triangles: placedTriangles } };
}
