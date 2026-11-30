import test from 'node:test';
import assert from 'node:assert/strict';
import { BufferAttribute, BufferGeometry, Ray, Vector3 } from 'three';
import { ImportMemoryBudget, MODEL_LIMITS, MiB } from '../src/import/capacity.ts';
import { TypedPages } from '../src/import/typed-pages.ts';
import { TriangleIndex, triangleIndexBytes } from '../src/viewer/spatial.ts';
import { SharedJson } from '../src/import/shared-json.ts';

test('page-backed geometry transfers once and preserves adjacent slices without a packing copy', () => {
  const pages = new TypedPages(n => new Float32Array(n), new ImportMemoryBudget(MODEL_LIMITS), 64);
  const first = pages.copy([1, 2, 3]), second = pages.copy([4, 5, 6]);
  assert.equal(first.buffer, second.buffer);
  const originals = new Set([first.buffer, second.buffer]);
  const moved = structuredClone({ first, second }, { transfer: [...originals] });
  assert.equal(first.byteLength, 0);
  assert.deepEqual([...moved.first], [1, 2, 3]); assert.deepEqual([...moved.second], [4, 5, 6]);
  assert.equal(moved.first.buffer, moved.second.buffer);
  moved.second[0] = 99; assert.deepEqual([...moved.first], [1, 2, 3]);
});

test('allocation pages and oversized dedicated buffers both respect the real byte budget', () => {
  const pages = new TypedPages(n => new Uint32Array(n), new ImportMemoryBudget({ ...MODEL_LIMITS, memoryBytes: 128 }), 64);
  pages.copy(new Uint32Array(20)); // dedicated 80-byte buffer
  assert.throws(() => pages.copy([1]), /缓冲页.*144 bytes.*128 bytes/u);
});

test('repeated property subgroups share storage while distinct source values and inert keys survive', () => {
  const memory = new ImportMemoryBudget({ ...MODEL_LIMITS, memoryBytes: 16 * MiB, heapBytes: 8 * MiB });
  const shared = new SharedJson(memory);
  const values = Array.from({ length: 1000 }, (_, index) => shared.intern(JSON.parse(JSON.stringify({
    dimensions: { width: 1.25, height: 3.5, unit: 'm' },
    source: { id: String(index), scope: 'linked-document' },
    ['__proto__']: { value: 'inert' },
  }))));
  for (let index = 0; index < values.length; index++) {
    shared.reserve(values[index], 'properties');
    assert.equal(values[index].source.id, String(index));
    assert.equal(values[index].dimensions, values[0].dimensions);
    assert.equal(Object.getPrototypeOf(values[index]), null);
    assert.equal(values[index]['__proto__'].value, 'inert');
  }
  const cloned = structuredClone(values);
  assert.equal(cloned[0].dimensions, cloned[999].dimensions);
  assert.equal(cloned[999].source.id, '999');
});

test('large triangle BVH uses compact buffers and still picks an exact interior triangle', () => {
  const count = 100_000;
  const positions = new Float32Array(count * 9), indices = new Uint32Array(count * 3);
  for (let i = 0; i < count; i++) {
    const x = (i % 1000) * 3, y = Math.floor(i / 1000) * 3;
    positions.set([x, y, 0, x + 1, y, 0, x, y + 1, 0], i * 9);
    indices.set([i * 3, i * 3 + 1, i * 3 + 2], i * 3);
  }
  const geometry = new BufferGeometry();
  geometry.setAttribute('position', new BufferAttribute(positions, 3)); geometry.setIndex(new BufferAttribute(indices, 1));
  const index = new TriangleIndex(geometry);
  assert.equal(index.byteLength, triangleIndexBytes(count));
  assert(index.byteLength < 2 * MiB, `${index.byteLength} bytes for 100,000 triangles`);
  const target = 42_345, x = (target % 1000) * 3, y = Math.floor(target / 1000) * 3;
  const hit = index.raycast(new Ray(new Vector3(x + .2, y + .2, 10), new Vector3(0, 0, -1)), () => true);
  assert.equal(hit?.triangle, target); assert.equal(hit.distance, 10);
  assert(index.lastTriangleTests < 100);
});
