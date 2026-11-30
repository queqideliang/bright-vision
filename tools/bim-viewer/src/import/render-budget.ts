import { Box3, Matrix4, Vector3 } from 'three';
import type { BimModel, BimGeometry, BimComponent, BimNode } from '../model.ts';
import { geometryBounds, materialSignature, texturePathCandidates } from '../viewer/geometry.ts';
import { canInstanceTransform, triangleIndexBytes } from '../viewer/spatial.ts';
import { MIN_SHARED_INSTANCES, renderCellSize, renderRegionKey } from '../viewer/batching.ts';
import type { ImportMemoryBudget } from './capacity.ts';

export interface RenderBudget {
  bytes: number; objectBytes: number; instancedPlacements: number; worldPlacements: number;
  gpuBytes: number;
  sharedGeometries: number; instanceGroups: number;
  textureCopies: Map<string, number>;
}
/** Mirrors ModelViewer.load's material/region/transform grouping without constructing render buffers. */
export function estimateRenderBudget(model: Pick<BimModel, 'components' | 'nodes' | 'geometries' | 'materials' | 'textures'>,
  memory: ImportMemoryBudget): RenderBudget {
  const bounds = new Box3(), transformed = new Box3(), transform = new Matrix4(), local = new Matrix4(), position = new Vector3();
  const boxes = new Map<string, Box3>();
  const signatures = new Map<string, string>();
  const buckets = new Map<string, { count: number; raw: Record<string, unknown>; groups: Map<string, { geometry: BimGeometry; count: number }> }>();
  let placements = 0, temporaryBytes = 0;
  const addTemporary = (bytes: number) => { temporaryBytes += bytes; memory.check(temporaryBytes, '渲染分组规划', temporaryBytes); };
  const visit = (callback: (component: BimComponent, node: BimNode, geometry: BimGeometry, signature: string) => void) => {
    for (const component of model.components) for (const nodeId of component.nodeIds) {
      const node = model.nodes[nodeId]; const geometry = node && model.geometries[node.geometryId];
      if (!node || !geometry || !geometry.positions.length || !geometry.indices.length) continue;
      let box = boxes.get(geometry.id);
      if (!box) { addTemporary(384 + geometry.id.length * 2); box = geometryBounds(geometry); boxes.set(geometry.id, box); }
      transform.fromArray(component.matrix).multiply(local.fromArray(node.matrix));
      transformed.copy(box).applyMatrix4(transform);
      if (![transformed.min.x, transformed.min.y, transformed.min.z, transformed.max.x, transformed.max.y, transformed.max.z].every(Number.isFinite))
        throw new Error('世界坐标变换超出有限数值范围，无法估计渲染容量。');
      let signature = signatures.get(node.materialId);
      if (signature === undefined) {
        signature = materialSignature(model.materials[node.materialId]?.raw ?? {});
        addTemporary(signature.length * 2 + 192); signatures.set(node.materialId, signature);
      }
      callback(component, node, geometry, signature);
    }
  };
  visit((_component, node, _geometry, signature) => {
    bounds.union(transformed); placements++;
    let bucket = buckets.get(signature);
    if (!bucket) { addTemporary(256); bucket = { count: 0, raw: model.materials[node.materialId]?.raw ?? {}, groups: new Map() }; buckets.set(signature, bucket); }
    bucket.count++;
  });
  const result: RenderBudget = { bytes: 0, gpuBytes: 0, objectBytes: 0, instancedPlacements: 0, worldPlacements: 0, sharedGeometries: 0, instanceGroups: 0, textureCopies: new Map() };
  let maximumTriangleScratch = 0;
  if (!placements) return result;
  const center = bounds.getCenter(new Vector3());
  bounds.translate(center.clone().negate());
  const diagonal = bounds.getSize(new Vector3()).length();
  if (![center.x, center.y, center.z, diagonal].every(Number.isFinite)) throw new Error('模型世界范围超出有限数值范围，无法估计渲染容量。');
  const cellSize = renderCellSize(diagonal, placements);
  const addWorld = (geometry: BimGeometry, count: number) => {
    const vertices = geometry.positions.length / 3, triangles = geometry.indices.length / 3;
    // CPU attributes and compact typed BVH. GPU buffers are recorded separately:
    // they are not JavaScript objects and must not consume the V8 heap budget.
    result.bytes += count * (vertices * 36 + geometry.indices.byteLength + triangles * 4 + triangleIndexBytes(triangles) + 512);
    result.gpuBytes += count * (vertices * 36 + geometry.indices.byteLength);
    result.objectBytes += count * 256;
    maximumTriangleScratch = Math.max(maximumTriangleScratch, Math.max(300_000, triangles) * 24);
    result.worldPlacements += count;
  };
  visit((_component, _node, geometry, signature) => {
    if (!canInstanceTransform(transform.elements)) { addWorld(geometry, 1); return; }
    const bucket = buckets.get(signature)!;
    transformed.getCenter(position);
    const region = renderRegionKey(position, center, bounds.min, cellSize, bucket.count);
    const key = JSON.stringify([region, geometry.id]);
    let group = bucket.groups.get(key);
    if (!group) { addTemporary(key.length * 2 + 192); group = { geometry, count: 0 }; bucket.groups.set(key, group); }
    group.count++;
  });
  const shared = new Set<string>();
  for (const bucket of buckets.values()) for (const group of bucket.groups.values()) {
    const geometry = group.geometry;
    if (group.count < MIN_SHARED_INSTANCES) { addWorld(geometry, group.count); continue; }
    if (!shared.has(geometry.id)) {
      shared.add(geometry.id);
      const vertices = geometry.positions.length / 3, triangles = geometry.indices.length / 3;
      // Source attributes already remain in the imported model. No second CPU copy.
      result.bytes += triangleIndexBytes(triangles) + (geometry.uv ? 0 : vertices * 8);
      result.gpuBytes += vertices * 32 + geometry.indices.byteLength;
      maximumTriangleScratch = Math.max(maximumTriangleScratch, triangles * 24);
    }
    result.bytes += group.count * 768 + 1024;
    result.gpuBytes += group.count * 68;
    result.objectBytes += group.count * 512 + 512;
    result.instancedPlacements += group.count; result.instanceGroups++;
  }
  for (const id of boxes.keys()) {
    const geometry = model.geometries[id]!;
    if (!geometry.normals) result.bytes += geometry.positions.byteLength;
  }
  result.sharedGeometries = shared.size;
  // TextureLoader creates one decoded image for each actual cache key, including
  // map/bump and different UV transforms. Match that key rather than count filenames.
  const images = new Map<string, string>();
  for (const name of Object.keys(model.textures)) {
    images.set(name.replaceAll('\\', '/').toLowerCase(), name);
    const basename = name.replaceAll('\\', '/').split('/').at(-1)!;
    if (!images.has(basename.toLowerCase())) images.set(basename.toLowerCase(), name);
  }
  const textureKeys = new Set<string>();
  for (const bucket of buckets.values()) for (const prefix of ['map', 'bumpMap']) {
    const path = bucket.raw[prefix]; if (typeof path !== 'string' || !path) continue;
    const imageKey = texturePathCandidates(path).find(candidate => images.has(candidate));
    if (!imageKey) continue;
    const key = `${prefix}:${imageKey}:${JSON.stringify(['ScaleX', 'ScaleY', 'OffsetX', 'OffsetY', 'WAngle'].map(suffix => bucket.raw[`${prefix}${suffix}`]))}`;
    if (textureKeys.has(key)) continue;
    textureKeys.add(key);
    const name = images.get(imageKey)!; result.textureCopies.set(name, (result.textureCopies.get(name) ?? 0) + 1);
  }
  // Per-component visibility texture, selection/bounds/index state and placement planning.
  result.bytes += model.components.length * 512 + placements * 128;
  result.objectBytes += model.components.length * 384 + placements * 128;
  // Each batch builds its triangle bounds and then releases them before the next.
  result.bytes += maximumTriangleScratch;
  memory.reserve(result.bytes, '场景缓冲与实例共享估计', result.objectBytes);
  return result;
}
