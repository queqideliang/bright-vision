import { Color, Matrix3, Matrix4, SRGBColorSpace, Vector3 } from 'three';
import type { BimComponent, BimGeometry, BimModel } from '../model.ts';
import { bindIndexedProperties } from '../property-store.ts';
import { composeTransform, texturePathCandidates, textureTransform, vertexNormals } from '../viewer/geometry.ts';

export interface GlbExportOptions {
  /** Standard glTF uses Y up; SCV's existing viewer consumes source Z up. */
  coordinateSystem?: 'y-up' | 'source';
  includeProperties?: boolean;
  /** Output size limit, checked before allocating each binary block. Default 512 MiB. */
  maxBytes?: number;
  /** Node disk writer: check actual retained memory before incremental allocations. */
  allocationGuard?: (additionalBytes: number, phase: string) => void;
  /** Encode JSON by top-level records instead of retaining one complete JSON string. */
  segmentedJson?: boolean;
}
export interface GlbExportStats { components: number; instances: number; meshes: number; triangles: number; textures: number; }
export interface GlbExportMetadata {
  warnings: string[];
  stats: GlbExportStats;
  componentNodeNames: Record<string, string>;
  /** Includes both component groups and mesh leaves. */
  elementsByNodeName: Record<string, string>;
  /** Source axes, in metres, irrespective of coordinateSystem. */
  componentBoundsMeters: Record<string, { min: [number, number, number]; max: [number, number, number] }>;
  originMeters: [number, number, number];
}
export interface GlbExportResult extends GlbExportMetadata { bytes: Uint8Array; }
export interface GlbExportPartsResult extends GlbExportMetadata { parts: Uint8Array[]; byteLength: number; }

type JsonObject = Record<string, unknown>;
const encoder = new TextEncoder();
const Z_TO_Y = [1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1];
const pad4 = (n: number) => Math.ceil(n / 4) * 4;

/** ASCII-only and injective, including punctuation, Unicode and unusual source IDs. */
export function glbComponentNodeName(id: string): string {
  // UTF-16 code units also distinguish isolated surrogates; TextEncoder would replace them.
  let encoded = '';
  for (let i = 0; i < id.length; i++) encoded += id.charCodeAt(i).toString(16).padStart(4, '0');
  return `BV_${encoded}`;
}

export function glbUnitScale(model: BimModel): number {
  switch (model.units?.length) {
    case 'm': return 1;
    case 'mm': return 0.001;
    case 'ft': return 0.3048;
    default: throw new Error('GLB 导出需要明确的长度单位（m、mm 或 ft），请先选择源单位。');
  }
}

function finite(value: unknown, fallback: number): number { return typeof value === 'number' && Number.isFinite(value) ? value : fallback; }
function color(value: unknown, fallback: number): number[] {
  const result = new Color(fallback);
  if (typeof value === 'number' && Number.isFinite(value)) result.set(value);
  else if (typeof value === 'string' && /^#(?:[\da-f]{3}|[\da-f]{6})$/iu.test(value)) result.set(value);
  else if (Array.isArray(value) && value.length >= 3 && value.slice(0, 3).every(v => typeof v === 'number' && Number.isFinite(v))) {
    const divisor = Math.max(...value.slice(0, 3) as number[]) > 1 ? 255 : 1;
    result.setRGB(value[0] / divisor, value[1] / divisor, value[2] / divisor, SRGBColorSpace);
  }
  return [result.r, result.g, result.b].map(v => Math.max(0, Math.min(1, v)));
}
function checkMatrix(value: ArrayLike<number>, label: string): Matrix4 {
  if (value.length !== 16 || Array.from(value).some(v => !Number.isFinite(v))) throw new Error(`${label}: invalid matrix.`);
  if (Math.abs(value[3]) > 1e-12 || Math.abs(value[7]) > 1e-12 || Math.abs(value[11]) > 1e-12 || Math.abs(value[15] - 1) > 1e-12)
    throw new Error(`${label}: perspective transforms are not supported.`);
  const matrix = new Matrix4().fromArray(value);
  const determinant = matrix.determinant();
  if (!Number.isFinite(determinant) || Math.abs(determinant) < 1e-20) throw new Error(`${label}: singular or overflowing transform.`);
  return matrix;
}
function hasShear(matrix: Matrix4): boolean {
  const e = matrix.elements;
  const a = new Vector3(e[0], e[1], e[2]).normalize();
  const b = new Vector3(e[4], e[5], e[6]).normalize();
  const c = new Vector3(e[8], e[9], e[10]).normalize();
  return Math.max(Math.abs(a.dot(b)), Math.abs(a.dot(c)), Math.abs(b.dot(c))) > 1e-7;
}
function checkGeometry(geometry: BimGeometry): void {
  const { positions, indices, normals, uv } = geometry;
  if (positions.length === 0 || positions.length % 3 || indices.length === 0 || indices.length % 3)
    throw new Error(`Geometry ${geometry.id}: expected indexed triangles.`);
  if (positions.some(v => !Number.isFinite(v)) || indices.some(v => !Number.isInteger(v) || v < 0 || v >= positions.length / 3))
    throw new Error(`Geometry ${geometry.id}: invalid position or index.`);
  if (normals && (normals.length !== positions.length || normals.some(v => !Number.isFinite(v)))) throw new Error(`Geometry ${geometry.id}: invalid normals.`);
  if (uv && (uv.length !== positions.length / 3 * 2 || uv.some(v => !Number.isFinite(v)))) throw new Error(`Geometry ${geometry.id}: invalid UV coordinates.`);
}
function componentExtras(component: BimComponent, properties: boolean): JsonObject {
  return { componentId: component.id, name: component.name, category: component.category, categoryCode: component.categoryCode,
    family: component.family, type: component.type, levelNames: component.levelNames,
    ...(properties ? { properties: component.properties, typeProperties: component.typeProperties, familyProperties: component.familyProperties,
      quantitySnapshot: component.quantitySnapshot, quantityIssue: component.quantityIssue } : {}) };
}
function utf8Length(value: string): number {
  let bytes = 0;
  for (let i = 0; i < value.length; i++) {
    const c = value.charCodeAt(i);
    if (c < 0x80) bytes++; else if (c < 0x800) bytes += 2;
    else if (c >= 0xd800 && c <= 0xdbff && value.charCodeAt(i + 1) >= 0xdc00 && value.charCodeAt(i + 1) <= 0xdfff) { bytes += 4; i++; }
    else bytes += 3;
  }
  return bytes;
}

/** Exact extra typed buffers for the same cache keys used below; borrowed source buffers are separate. */
export function estimateGlbPartsBuffers(model: BimModel) {
  const geometries = new Set<string>(), uvs = new Set<string>();
  let allocatedBinaryBytes = 0, outputBinaryBytes = 0, normalScratchBytes = 0;
  for (const component of model.components) for (const nodeId of component.nodeIds) {
    const node = model.nodes[nodeId], geometry = node && model.geometries[node.geometryId];
    if (!node || !geometry) throw new Error('Cannot plan missing export geometry or node.');
    const combined = composeTransform(component.matrix, node.matrix), bake = hasShear(combined);
    const key = JSON.stringify([node.geometryId, bake ? combined.elements : null]);
    if (!geometries.has(key)) {
      geometries.add(key);
      allocatedBinaryBytes += geometry.positions.byteLength * 2 + (bake && combined.determinant() < 0 ? geometry.indices.byteLength : 0);
      outputBinaryBytes += geometry.positions.byteLength * 2 + geometry.indices.byteLength;
      if (geometry.normals?.length !== geometry.positions.length) normalScratchBytes = Math.max(normalScratchBytes, geometry.positions.byteLength);
    }
    if (geometry.uv) {
      const uvKey = JSON.stringify([node.geometryId, textureTransform(model.materials[node.materialId]?.raw ?? {}, 'map')]);
      if (!uvs.has(uvKey)) { uvs.add(uvKey); allocatedBinaryBytes += geometry.uv.byteLength; outputBinaryBytes += geometry.uv.byteLength; }
    }
  }
  // Textures are referenced directly, not copied; not all source textures need be used.
  const borrowedTextureUpperBytes = Object.values(model.textures).reduce((sum, image) => sum + pad4(image.bytes.byteLength), 0);
  return { allocatedBinaryBytes, outputBinaryBytes, normalScratchBytes, borrowedTextureUpperBytes, uniqueGeometryBuffers: geometries.size, uniqueUvBuffers: uvs.size };
}

// A JSON value's serialization upper bound, without first creating its string.
function jsonRecordBound(value: unknown): number {
  if (typeof value === 'string') return 2 + value.length * 6;
  if (typeof value === 'number') return 32;
  if (value === null || typeof value !== 'object') return 5;
  let bytes = 2;
  if (Array.isArray(value)) for (const item of value) bytes += 1 + jsonRecordBound(item);
  else for (const [key, item] of Object.entries(value)) if (item !== undefined) bytes += key.length * 6 + 4 + jsonRecordBound(item);
  return bytes;
}

/** Byte-identical JSON encoding with only one record's string alive at a time. */
function segmentedJsonParts(json: JsonObject, maximum: number, guard?: GlbExportOptions['allocationGuard']) {
  const parts: Uint8Array[] = []; let byteLength = 0, pieces: string[] = [], chars = 0;
  const flush = () => {
    if (!chars) return;
    guard?.(chars * 5, 'GLB JSON chunk encoding');
    const text = pieces.join(''), length = utf8Length(text);
    if (byteLength + length > maximum) throw new Error(`GLB output exceeds maxBytes (${maximum} metadata bytes available).`);
    const bytes = encoder.encode(text); parts.push(bytes); byteLength += bytes.byteLength; pieces = []; chars = 0;
  };
  const append = (text: string) => { pieces.push(text); chars += text.length; if (chars >= 256 * 1024 || pieces.length >= 4096) flush(); };
  const record = (value: unknown) => { guard?.(jsonRecordBound(value) * 2, 'GLB JSON record serialization'); append(JSON.stringify(value)); };
  append('{'); let first = true;
  for (const [key, value] of Object.entries(json)) {
    append(`${first ? '' : ','}${JSON.stringify(key)}:`); first = false;
    if (Array.isArray(value)) { append('['); for (let i = 0; i < value.length; i++) { if (i) append(','); record(value[i]); } append(']'); }
    else record(value);
  }
  append('}'); flush();
  const padding = pad4(byteLength) - byteLength;
  if (byteLength + padding > maximum) throw new Error(`GLB output exceeds maxBytes (${maximum} metadata bytes available).`);
  if (padding) { const bytes = new Uint8Array(padding); bytes.fill(0x20); parts.push(bytes); }
  return { parts, byteLength: byteLength + padding };
}

/** No DOM, network, canvas or FileReader: usable in the browser worker and the Node CLI. */
export function exportGlbParts(model: BimModel, options: GlbExportOptions = {}): GlbExportPartsResult {
  const maxBytes = options.maxBytes ?? 512 * 1024 ** 2;
  if (!Number.isSafeInteger(maxBytes) || maxBytes < 28 || maxBytes > 0xffffffff) throw new Error('GLB maxBytes must be an integer between 28 and 4294967295.');
  if (options.coordinateSystem !== undefined && options.coordinateSystem !== 'source' && options.coordinateSystem !== 'y-up') throw new Error('Invalid GLB coordinate system.');
  const scale = glbUnitScale(model);
  if (options.includeProperties !== false) bindIndexedProperties(model);
  const warnings = new Set<string>();
  const bufferViews: JsonObject[] = [], accessors: JsonObject[] = [], meshes: JsonObject[] = [], nodes: JsonObject[] = [];
  const materials: JsonObject[] = [], images: JsonObject[] = [], textures: JsonObject[] = [];
  const binary: Uint8Array[] = [];
  let binaryLength = 0;
  const ensure = (extra: number): void => {
    if (!Number.isSafeInteger(extra) || extra < 0 || binaryLength + pad4(extra) + 28 > maxBytes)
      throw new Error(`GLB output exceeds maxBytes (${maxBytes} bytes).`);
  };
  const view = (bytes: Uint8Array, target?: number): number => {
    ensure(bytes.byteLength);
    const index = bufferViews.length;
    bufferViews.push({ buffer: 0, byteOffset: binaryLength, byteLength: bytes.byteLength, ...(target ? { target } : {}) });
    binary.push(bytes); const padding = pad4(bytes.byteLength) - bytes.byteLength;
    if (padding) binary.push(new Uint8Array(padding));
    binaryLength += pad4(bytes.byteLength); return index;
  };
  const attribute = (data: Float32Array | Uint32Array, type: string, count: number, bounds?: { min: number[]; max: number[] }): number => {
    const index = accessors.length;
    const isIndex = data instanceof Uint32Array;
    accessors.push({ bufferView: view(new Uint8Array(data.buffer, data.byteOffset, data.byteLength), isIndex ? 34963 : 34962),
      componentType: isIndex ? 5125 : 5126, count, type, ...bounds }); return index;
  };
  const imageByPath = new Map<string, { bytes: Uint8Array; mimeType: string; path: string }>();
  // Exact package-relative path wins; basename aliases only provide the existing viewer's fallback.
  for (const [path, image] of Object.entries(model.textures)) imageByPath.set(path.replaceAll('\\', '/').replace(/^\.\//u, '').toLowerCase(), { ...image, path });
  for (const [path, image] of Object.entries(model.textures)) for (const key of texturePathCandidates(path)) if (!imageByPath.has(key)) imageByPath.set(key, { ...image, path });
  const textureCache = new Map<string, number>();
  const getTexture = (path: string): number | undefined => {
    const image = texturePathCandidates(path).map(p => imageByPath.get(p)).find(Boolean);
    if (!image) { warnings.add(`贴图未包含在模型包中：${path}`); return undefined; }
    const old = textureCache.get(image.path); if (old !== undefined) return old;
    const mime = image.mimeType.toLowerCase().replace('image/jpg', 'image/jpeg');
    const bytes = image.bytes;
    const png = bytes.length >= 8 && [137, 80, 78, 71, 13, 10, 26, 10].every((v, i) => bytes[i] === v);
    const jpeg = bytes.length >= 3 && bytes[0] === 255 && bytes[1] === 216 && bytes[2] === 255;
    if (!(mime === 'image/png' && png || mime === 'image/jpeg' && jpeg)) {
      warnings.add(`GLB 仅嵌入有效的 PNG/JPEG 贴图，已保留材质颜色：${path}`); return undefined;
    }
    ensure(bytes.byteLength);
    const imageIndex = images.length;
    images.push({ name: image.path, mimeType: mime, bufferView: view(bytes) });
    const index = textures.length; textures.push({ sampler: 0, source: imageIndex }); textureCache.set(image.path, index); return index;
  };
  const materialCache = new Map<string, number>();
  const getMaterial = (id: string, hasUv: boolean): number => {
    const cacheKey = JSON.stringify([id, hasUv]); const old = materialCache.get(cacheKey); if (old !== undefined) return old;
    const raw = model.materials[id]?.raw ?? {};
    if (!Object.hasOwn(model.materials, id)) warnings.add(`材质 ${id} 缺失，使用默认颜色。`);
    const opacity = Math.max(0, Math.min(1, finite(raw.opacity, 1)));
    const baseColorTexture = hasUv && typeof raw.map === 'string' && raw.map ? getTexture(raw.map) : undefined;
    if (!hasUv && raw.map) warnings.add(`材质 ${id} 的几何没有 UV，使用材质颜色。`);
    if (raw.bumpMap) warnings.add('源凹凸贴图是高度图，GLB 不将其冒充法线贴图；贴图路径保留在材质 extras。');
    const emissive = color(raw.emissive, 0).map(v => v * Math.max(0, finite(raw.emissiveIntensity, 1)));
    const strength = Math.max(1, ...emissive);
    if (strength > 1) warnings.add('部分自发光强度超出 glTF 核心范围，已归一化并保留原材质参数。');
    const index = materials.length;
    materials.push({ name: id, doubleSided: true, alphaMode: opacity < 1 ? 'BLEND' : 'OPAQUE',
      pbrMetallicRoughness: { baseColorFactor: [...color(raw.color, 0xb5c4d5), opacity], metallicFactor: 0,
        roughnessFactor: Math.sqrt(2 / (Math.max(0, Math.min(200, finite(raw.shininess, 24))) + 2)),
        ...(baseColorTexture !== undefined ? { baseColorTexture: { index: baseColorTexture } } : {}) },
      emissiveFactor: emissive.map(v => v / strength), extras: { sourceMaterial: raw } });
    materialCache.set(cacheKey, index); return index;
  };

  const geometryChecked = new Set<string>();
  const geometryCache = new Map<string, { position: number; normal: number; indices: number }>();
  const uvCache = new Map<string, number>();
  const meshCache = new Map<string, number>();
  const componentNodeNames: Record<string, string> = Object.create(null);
  const elementsByNodeName: Record<string, string> = Object.create(null);
  const componentBoundsMeters: GlbExportMetadata['componentBoundsMeters'] = Object.create(null);
  const stats: GlbExportStats = { components: 0, instances: 0, meshes: 0, triangles: 0, textures: 0 };
  let maximumQuantizationError = 0;
  const roots: number[] = [];
  for (const component of model.components) {
    if (stats.components % 128 === 0) options.allocationGuard?.(0, `GLB component metadata ${stats.components}/${model.components.length}`);
    if (!component.id) throw new Error('GLB component ID must not be empty.');
    if (Object.hasOwn(componentNodeNames, component.id)) throw new Error(`Duplicate component ID: ${component.id}`);
    checkMatrix(component.matrix, `Component ${component.id}`);
    const parentName = glbComponentNodeName(component.id);
    componentNodeNames[component.id] = parentName; elementsByNodeName[parentName] = component.id;
    const parent = nodes.length, children: number[] = [];
    nodes.push({ name: parentName, extras: componentExtras(component, options.includeProperties !== false) }); roots.push(parent);
    const min: [number, number, number] = [Infinity, Infinity, Infinity];
    const max: [number, number, number] = [-Infinity, -Infinity, -Infinity];
    for (let occurrence = 0; occurrence < component.nodeIds.length; occurrence++) {
      if (stats.instances % 128 === 0) options.allocationGuard?.(0, `GLB node metadata ${stats.instances}`);
      const nodeId = component.nodeIds[occurrence], node = model.nodes[nodeId];
      if (!node) throw new Error(`Component ${component.id}: missing node ${nodeId}.`);
      const geometry = model.geometries[node.geometryId];
      if (!geometry) throw new Error(`Node ${nodeId}: missing geometry ${node.geometryId}.`);
      if (!geometryChecked.has(node.geometryId)) { checkGeometry(geometry); geometryChecked.add(node.geometryId); }
      checkMatrix(node.matrix, `Node ${nodeId}`);
      const combined = composeTransform(component.matrix, node.matrix);
      checkMatrix(combined.elements, `Combined node ${nodeId}`);
      const bake = hasShear(combined);
      const metresMatrix = combined.clone(); metresMatrix.elements[12] *= scale; metresMatrix.elements[13] *= scale; metresMatrix.elements[14] *= scale;
      const point = new Vector3();
      for (let i = 0; i < geometry.positions.length; i += 3) {
        point.fromArray(geometry.positions, i).applyMatrix4(combined).multiplyScalar(scale);
        for (let axis = 0; axis < 3; axis++) { const v = point.getComponent(axis); if (!Number.isFinite(v)) throw new Error(`Node ${nodeId}: world coordinate overflow.`); min[axis] = Math.min(min[axis], v); max[axis] = Math.max(max[axis], v); }
      }
      const geometryKey = JSON.stringify([node.geometryId, bake ? combined.elements : null]);
      let attributes = geometryCache.get(geometryKey);
      if (!attributes) {
        // Plan the complete geometry allocation before creating the transformed buffers.
        ensure(geometry.positions.byteLength * 2 + geometry.indices.byteLength);
        options.allocationGuard?.(geometry.positions.byteLength * 2 +
          (geometry.normals?.length === geometry.positions.length ? 0 : geometry.positions.byteLength) +
          (bake && combined.determinant() < 0 ? geometry.indices.byteLength : 0), 'GLB transformed geometry buffers');
        const positions = new Float32Array(geometry.positions.length), normals = new Float32Array(geometry.positions.length);
        const sourceNormals = vertexNormals(geometry), normalMatrix = new Matrix3().getNormalMatrix(combined);
        const positionMin = [Infinity, Infinity, Infinity], positionMax = [-Infinity, -Infinity, -Infinity];
        for (let i = 0; i < positions.length; i += 3) {
          point.fromArray(geometry.positions, i); if (bake) point.applyMatrix4(combined); point.multiplyScalar(scale); point.toArray(positions, i);
          for (let axis = 0; axis < 3; axis++) {
            const v = positions[i + axis]; if (!Number.isFinite(v)) throw new Error(`Geometry ${geometry.id}: Float32 coordinate overflow.`);
            positionMin[axis] = Math.min(positionMin[axis], v); positionMax[axis] = Math.max(positionMax[axis], v);
          }
          maximumQuantizationError = Math.max(maximumQuantizationError, Math.hypot(positions[i] - point.x, positions[i + 1] - point.y, positions[i + 2] - point.z));
          point.fromArray(sourceNormals, i); if (bake) point.applyMatrix3(normalMatrix);
          if (!point.lengthSq()) point.set(0, 0, 1); else point.normalize(); point.toArray(normals, i);
        }
        let indices = geometry.indices;
        if (bake && combined.determinant() < 0) {
          indices = geometry.indices.slice();
          for (let i = 0; i < indices.length; i += 3) { const temp = indices[i + 1]; indices[i + 1] = indices[i + 2]; indices[i + 2] = temp; }
        }
        attributes = { position: attribute(positions, 'VEC3', positions.length / 3, { min: positionMin, max: positionMax }),
          normal: attribute(normals, 'VEC3', normals.length / 3), indices: attribute(indices, 'SCALAR', indices.length) };
        geometryCache.set(geometryKey, attributes);
        if (bake) warnings.add('含剪切的组合变换已烘焙到几何，以满足 glTF 的节点变换要求。');
      }
      let uvIndex: number | undefined;
      if (geometry.uv) {
        const raw = model.materials[node.materialId]?.raw ?? {}, transform = textureTransform(raw, 'map');
        const uvKey = JSON.stringify([node.geometryId, transform]); uvIndex = uvCache.get(uvKey);
        if (uvIndex === undefined) {
          options.allocationGuard?.(geometry.uv.byteLength, 'GLB transformed UV buffer');
          ensure(geometry.uv.byteLength); const uv = new Float32Array(geometry.uv.length);
          const c = Math.cos(transform.rotation), s = Math.sin(transform.rotation);
          for (let i = 0; i < uv.length; i += 2) {
            const u = geometry.uv[i], v = geometry.uv[i + 1];
            // Match the source Three TextureLoader (flipY=true) and texture matrix exactly.
            uv[i] = transform.repeat[0] * (c * u + s * v) + transform.offset[0];
            uv[i + 1] = 1 - (transform.repeat[1] * (-s * u + c * v) + transform.offset[1]);
            if (!Number.isFinite(uv[i]) || !Number.isFinite(uv[i + 1])) throw new Error(`Geometry ${geometry.id}: UV transform overflow.`);
          }
          uvIndex = attribute(uv, 'VEC2', uv.length / 2); uvCache.set(uvKey, uvIndex);
        }
      }
      const material = getMaterial(node.materialId, uvIndex !== undefined);
      const meshKey = JSON.stringify([geometryKey, material, uvIndex]); let mesh = meshCache.get(meshKey);
      if (mesh === undefined) {
        mesh = meshes.length; meshes.push({ name: geometry.id, primitives: [{ attributes: { POSITION: attributes.position, NORMAL: attributes.normal,
          ...(uvIndex !== undefined ? { TEXCOORD_0: uvIndex } : {}) }, indices: attributes.indices, material, mode: 4 }] }); meshCache.set(meshKey, mesh);
      }
      const name = `${parentName}_N_${glbComponentNodeName(nodeId).slice(3)}_${occurrence}`;
      elementsByNodeName[name] = component.id; children.push(nodes.length);
      // Negative determinants remain on TRS-decomposable nodes: glTF renderers reverse front-face winding.
      nodes.push({ name, mesh, ...(bake ? {} : { matrix: metresMatrix.toArray() }), extras: { componentId: component.id, nodeId, geometryId: node.geometryId } });
      stats.instances++; stats.triangles += geometry.indices.length / 3;
    }
    if (children.length) { nodes[parent].children = children; componentBoundsMeters[component.id] = { min, max }; }
    stats.components++;
  }
  let sceneNodes = roots;
  if (maximumQuantizationError > 0.001) warnings.add(`GLB Float32 顶点转换产生的最大新增位置误差为 ${maximumQuantizationError.toPrecision(6)} m（超过 1 mm）；请核对远离原点的几何和包围盒。`);
  if (roots.length && options.coordinateSystem !== 'source') {
    sceneNodes = [nodes.length]; nodes.push({ name: 'BV_Z_UP_TO_Y_UP', matrix: Z_TO_Y, children: roots });
  }
  const json: JsonObject = { asset: { version: '2.0', generator: 'Bright Vision GLB exporter', extras: { sourceUnits: model.units?.length,
    coordinateSystem: options.coordinateSystem ?? 'y-up', source: model.source } }, scene: 0, scenes: [{ name: model.name, ...(sceneNodes.length ? { nodes: sceneNodes } : {}) }],
    ...(nodes.length ? { nodes } : {}), ...(meshes.length ? { meshes, materials, accessors, bufferViews, buffers: [{ byteLength: binaryLength }] } : {}),
    ...(images.length ? { images, textures, samplers: [{ magFilter: 9729, minFilter: 9987, wrapS: 10497, wrapT: 10497 }] } : {}) };
  let jsonParts: Uint8Array[], jsonPadded: number;
  if (options.segmentedJson) {
    const encoded = segmentedJsonParts(json, maxBytes - 20 - (binaryLength ? 8 + binaryLength : 0), options.allocationGuard);
    jsonParts = encoded.parts; jsonPadded = encoded.byteLength;
  } else {
    let jsonText: string;
    try { jsonText = JSON.stringify(json); } catch (cause) { throw new Error('GLB metadata cannot be serialized to JSON.', { cause }); }
    const jsonLength = utf8Length(jsonText); jsonPadded = pad4(jsonLength);
    if (20 + jsonPadded + (binaryLength ? 8 + binaryLength : 0) > maxBytes) throw new Error(`GLB output exceeds maxBytes (${maxBytes} bytes).`);
    options.allocationGuard?.(jsonPadded, 'GLB JSON buffer');
    const jsonBytes = new Uint8Array(jsonPadded); jsonBytes.fill(0x20); encoder.encodeInto(jsonText, jsonBytes); jsonParts = [jsonBytes];
  }
  const byteLength = 12 + 8 + jsonPadded + (binaryLength ? 8 + binaryLength : 0);
  if (byteLength > maxBytes) throw new Error(`GLB output exceeds maxBytes (${maxBytes} bytes).`);
  const header = new Uint8Array(20), headerView = new DataView(header.buffer);
  headerView.setUint32(0, 0x46546c67, true); headerView.setUint32(4, 2, true); headerView.setUint32(8, byteLength, true);
  headerView.setUint32(12, jsonPadded, true); headerView.setUint32(16, 0x4e4f534a, true);
  const parts: Uint8Array[] = [header]; for (const part of jsonParts) parts.push(part);
  if (binaryLength) {
    const chunk = new Uint8Array(8), dv = new DataView(chunk.buffer); dv.setUint32(0, binaryLength, true); dv.setUint32(4, 0x004e4942, true); parts.push(chunk);
    for (const part of binary) parts.push(part);
  }
  stats.meshes = meshes.length; stats.textures = textures.length;
  return { parts, byteLength, warnings: [...warnings], stats, componentNodeNames, elementsByNodeName, componentBoundsMeters, originMeters: [0, 0, 0] };
}

export function exportGlb(model: BimModel, options: GlbExportOptions = {}): GlbExportResult {
  const { parts, byteLength, ...metadata } = exportGlbParts(model, options);
  const bytes = new Uint8Array(byteLength); let offset = 0;
  for (const part of parts) { bytes.set(part, offset); offset += part.length; }
  return { bytes, ...metadata };
}
