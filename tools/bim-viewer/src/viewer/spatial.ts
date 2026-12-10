import { Box3, BufferGeometry, Ray, Vector3 } from 'three';

export function boundsTreeNodeCount(count: number, leafSize = 12): number {
  const memo = new Map<number, number>();
  const nodes = (size: number): number => {
    if (!size) return 0;
    if (size <= leafSize) return 1;
    const cached = memo.get(size); if (cached !== undefined) return cached;
    const result = 1 + nodes(Math.floor(size / 2)) + nodes(Math.ceil(size / 2));
    memo.set(size, result); return result;
  };
  return nodes(count);
}

export function triangleIndexBytes(triangles: number): number {
  return triangles * 4 + boundsTreeNodeCount(triangles) * 40;
}

/** Entry distance (zero for an origin inside the box), unlike exit-only tests. */
export function rayBoxDistance(ray: Ray, box: Box3): number {
  let near = 0;
  let far = Infinity;
  for (const axis of ['x', 'y', 'z'] as const) {
    const direction = ray.direction[axis];
    const origin = ray.origin[axis];
    if (direction === 0) {
      if (origin < box.min[axis] || origin > box.max[axis]) return Infinity;
      continue;
    }
    const a = (box.min[axis] - origin) / direction;
    const b = (box.max[axis] - origin) / direction;
    near = Math.max(near, Math.min(a, b));
    far = Math.min(far, Math.max(a, b));
    if (near > far) return Infinity;
  }
  return near;
}

/** Balanced median BVH. Input bounds are only retained while building it. */
export class BoundsTree {
  private readonly order: Uint32Array;
  private readonly bounds: Float32Array | Float64Array;
  private readonly data: Int32Array;

  constructor(bounds: Float32Array | Float64Array, leafSize = 12) {
    if (bounds.length % 6 !== 0 || !Number.isSafeInteger(leafSize) || leafSize < 1) throw new Error('Invalid spatial bounds.');
    const count = bounds.length / 6;
    if (count > 0x7fffffff) throw new Error('Spatial bounds exceed index range.');
    this.order = new Uint32Array(count);
    for (let index = 0; index < count; index++) this.order[index] = index;
    const nodeCount = boundsTreeNodeCount(count, leafSize);
    this.bounds = bounds instanceof Float64Array ? new Float64Array(nodeCount * 6) : new Float32Array(nodeCount * 6);
    this.data = new Int32Array(nodeCount * 4);
    let nextNode = 0;
    const coordinate = (id: number, axis: number) => bounds[id * 6 + axis]! + bounds[id * 6 + axis + 3]!;
    const swap = (a: number, b: number) => { const id = this.order[a]!; this.order[a] = this.order[b]!; this.order[b] = id; };
    const select = (start: number, end: number, middle: number, axis: number) => {
      let low = start, high = end - 1;
      while (low < high) {
        const pivot = coordinate(this.order[(low + high) >>> 1]!, axis);
        let left = low, right = high;
        while (left <= right) {
          while (coordinate(this.order[left]!, axis) < pivot) left++;
          while (coordinate(this.order[right]!, axis) > pivot) right--;
          if (left <= right) { swap(left, right); left++; right--; }
        }
        if (middle <= right) high = right;
        else if (middle >= left) low = left;
        else break;
      }
    };
    const build = (start: number, end: number): number => {
      let minX = Infinity, minY = Infinity, minZ = Infinity, maxX = -Infinity, maxY = -Infinity, maxZ = -Infinity;
      for (let at = start; at < end; at++) {
        const offset = this.order[at]! * 6;
        minX = Math.min(minX, bounds[offset]!); minY = Math.min(minY, bounds[offset + 1]!); minZ = Math.min(minZ, bounds[offset + 2]!);
        maxX = Math.max(maxX, bounds[offset + 3]!); maxY = Math.max(maxY, bounds[offset + 4]!); maxZ = Math.max(maxZ, bounds[offset + 5]!);
      }
      const index = nextNode++;
      this.bounds.set([minX, minY, minZ, maxX, maxY, maxZ], index * 6);
      const at = index * 4;
      this.data[at] = -1; this.data[at + 1] = -1; this.data[at + 2] = start; this.data[at + 3] = end;
      if (end - start > leafSize) {
        const x = maxX - minX, y = maxY - minY, z = maxZ - minZ;
        const axis = x >= y && x >= z ? 0 : y >= z ? 1 : 2;
        const middle = (start + end) >>> 1;
        select(start, end, middle, axis);
        this.data[at] = build(start, middle);
        this.data[at + 1] = build(middle, end);
      }
      return index;
    };
    if (count > 0) build(0, count);
  }

  static fromBoxes(boxes: readonly Box3[], leafSize = 12): BoundsTree {
    const bounds = new Float64Array(boxes.length * 6);
    boxes.forEach((box, index) => { box.min.toArray(bounds, index * 6); box.max.toArray(bounds, index * 6 + 3); });
    return new BoundsTree(bounds, leafSize);
  }

  get byteLength(): number { return this.order.byteLength + this.bounds.byteLength + this.data.byteLength; }

  private rayDistance(ray: Ray, node: number): number {
    let near = 0, far = Infinity;
    const at = node * 6;
    for (let axis = 0; axis < 3; axis++) {
      const direction = ray.direction.getComponent(axis), origin = ray.origin.getComponent(axis);
      const min = this.bounds[at + axis]!, max = this.bounds[at + axis + 3]!;
      if (direction === 0) { if (origin < min || origin > max) return Infinity; continue; }
      const a = (min - origin) / direction, b = (max - origin) / direction;
      near = Math.max(near, Math.min(a, b)); far = Math.min(far, Math.max(a, b));
      if (near > far) return Infinity;
    }
    return near;
  }

  queryRay(ray: Ray, maxDistance = Infinity): number[] {
    const result: number[] = [];
    const stack = this.data.length ? [0] : [];
    while (stack.length) {
      const index = stack.pop()!, at = index * 4;
      const distance = this.rayDistance(ray, index);
      if (!Number.isFinite(distance) || distance > maxDistance) continue;
      if (this.data[at]! < 0) {
        for (let i = this.data[at + 2]!; i < this.data[at + 3]!; i++) result.push(this.order[i]!);
      } else stack.push(this.data[at]!, this.data[at + 1]!);
    }
    return result;
  }

  queryBox(box: Box3): number[] {
    const result: number[] = [];
    const stack = this.data.length ? [0] : [];
    while (stack.length) {
      const index = stack.pop()!, at = index * 4, b = index * 6;
      if (this.bounds[b + 3]! < box.min.x || this.bounds[b]! > box.max.x
        || this.bounds[b + 4]! < box.min.y || this.bounds[b + 1]! > box.max.y
        || this.bounds[b + 5]! < box.min.z || this.bounds[b + 2]! > box.max.z) continue;
      if (this.data[at]! < 0) {
        for (let i = this.data[at + 2]!; i < this.data[at + 3]!; i++) result.push(this.order[i]!);
      } else stack.push(this.data[at]!, this.data[at + 1]!);
    }
    return result;
  }
}

export interface TriangleHit {
  triangle: number;
  point: Vector3;
  normal: Vector3;
  distance: number;
}

/** Exact two-sided ray/triangle tests after a triangle-level broad phase. */
export class TriangleIndex {
  private tree?: BoundsTree;
  private readonly positions: ArrayLike<number>;
  private readonly indices: ArrayLike<number>;
  lastTriangleTests = 0;

  constructor(geometry: BufferGeometry) {
    this.positions = geometry.getAttribute('position').array;
    if (!geometry.index) throw new Error('Indexed geometry is required.');
    this.indices = geometry.index.array;
    // Build large trees up front to keep the first pick responsive. Small meshes
    // only need their triangle tree once a ray has crossed their outer bounds.
    if (this.indices.length / 3 > 24_000) this.tree = this.buildTree();
  }

  private buildTree(): BoundsTree {
    const triangleCount = this.indices.length / 3;
    const bounds = new Float32Array(triangleCount * 6);
    for (let triangle = 0; triangle < triangleCount; triangle++) {
      for (let axis = 0; axis < 3; axis++) {
        const a = this.positions[this.indices[triangle * 3]! * 3 + axis]!;
        const b = this.positions[this.indices[triangle * 3 + 1]! * 3 + axis]!;
        const c = this.positions[this.indices[triangle * 3 + 2]! * 3 + axis]!;
        bounds[triangle * 6 + axis] = Math.min(a, b, c);
        bounds[triangle * 6 + axis + 3] = Math.max(a, b, c);
      }
    }
    return new BoundsTree(bounds, 12);
  }

  vertices(triangle: number): Vector3[] {
    return [0, 1, 2].map(i => new Vector3().fromArray(this.positions, this.indices[triangle * 3 + i]! * 3));
  }

  // Suppress the triangulation diagonal of a planar face, including duplicated vertices.
  featureEdge(triangle: number, a: Vector3, b: Vector3, n: Vector3, owners?: Uint32Array): boolean {
    const tolerance = Math.max(a.distanceTo(b) * 1e-6, 1e-10);
    const middle = a.clone().lerp(b, 0.5);
    const box = new Box3(middle.clone(), middle.clone()).expandByScalar(tolerance);
    this.tree ??= this.buildTree();
    for (const other of this.tree.queryBox(box)) {
      if (other === triangle || (owners && owners[triangle] !== owners[other])) continue;
      const vertices = this.vertices(other);
      if (!vertices.some(v => v.distanceTo(a) < tolerance) || !vertices.some(v => v.distanceTo(b) < tolerance)) continue;
      const [v, w, z] = vertices as [Vector3,Vector3,Vector3];
      if (Math.abs(w.sub(v).cross(z.sub(v)).normalize().dot(n)) > 0.99999) return false;
    }
    return true;
  }

  get byteLength(): number { return this.tree?.byteLength ?? 0; }

  raycast(ray: Ray, accept: (triangle: number, point: Vector3) => boolean, maxDistance = Infinity): TriangleHit | null {
    const a = new Vector3(), b = new Vector3(), c = new Vector3(), point = new Vector3();
    let result: TriangleHit | null = null;
    this.lastTriangleTests = 0;
    this.tree ??= this.buildTree();
    for (const triangle of this.tree.queryRay(ray, maxDistance)) {
      this.lastTriangleTests++;
      a.fromArray(this.positions, this.indices[triangle * 3]! * 3);
      b.fromArray(this.positions, this.indices[triangle * 3 + 1]! * 3);
      c.fromArray(this.positions, this.indices[triangle * 3 + 2]! * 3);
      if (!ray.intersectTriangle(a, b, c, false, point)) continue;
      const distance = point.distanceTo(ray.origin);
      if (distance > maxDistance || !accept(triangle, point)) continue;
      maxDistance = distance;
      result = { triangle, point: point.clone(), distance, normal: b.clone().sub(a).cross(c.clone().sub(a)).normalize() };
    }
    return result;
  }
}

export function canInstanceTransform(matrix: ArrayLike<number>): boolean {
  if (matrix.length !== 16 || Array.from(matrix).some(value => !Number.isFinite(value))
    || [3, 7, 11].some(index => Math.abs(matrix[index]!) > 1e-12) || Math.abs(matrix[15]! - 1) > 1e-12) return false;
  const a = new Vector3().fromArray(matrix, 0), b = new Vector3().fromArray(matrix, 4), c = new Vector3().fromArray(matrix, 8);
  const determinant = a.dot(b.clone().cross(c));
  if (!Number.isFinite(determinant) || determinant <= 1e-12) return false;
  const tolerance = 1e-7;
  return Math.abs(a.dot(b)) <= tolerance * a.length() * b.length()
    && Math.abs(a.dot(c)) <= tolerance * a.length() * c.length()
    && Math.abs(b.dot(c)) <= tolerance * b.length() * c.length();
}
