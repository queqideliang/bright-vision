import assert from 'node:assert/strict';
import test from 'node:test';
import { SharedJson } from '../src/import/shared-json.ts';
import { ImportMemoryBudget, MODEL_LIMITS } from '../src/import/capacity.ts';

const memory = () => new ImportMemoryBudget(MODEL_LIMITS);

test('warm hits preserve identity without deleting or reinserting Map entries', () => {
  const shared = new SharedJson(memory(), 4096);
  const first = shared.intern([1]), second = shared.intern([2]);
  const cache = (shared as unknown as { cache: Map<string, unknown> }).cache;
  const set = cache.set.bind(cache), remove = cache.delete.bind(cache);
  let inserted = 0, deleted = 0;
  cache.set = (key, value) => { inserted++; return set(key, value); };
  cache.delete = key => { deleted++; return remove(key); };
  // Sustained alternating promotions reproduce the former tombstone-producing hit pattern.
  for (let i = 0; i < 10_000; i++) {
    assert.equal(shared.intern([1]), first); assert.equal(shared.intern([2]), second);
  }
  assert.equal(inserted, 0); assert.equal(deleted, 0);
});

test('sustained eviction and promotion follow LRU identity and remain within a byte budget', () => {
  const maximum = 4096, budget = memory(), shared = new SharedJson(budget, maximum);
  const order: { key: string; value: number[]; bytes: number }[] = [];
  let retained = 0;
  for (let i = 0; i < 20_000; i++) {
    const value = i % 3 === 0 ? 0 : i % 71;
    const key = `o:[${value}]`, bytes = key.length * 2 + 128;
    const index = order.findIndex(item => item.key === key);
    const actual = shared.intern([value]);
    if (index >= 0) {
      const [hit] = order.splice(index, 1); assert.equal(actual, hit.value); order.push(hit);
    } else {
      while (retained + bytes > maximum) retained -= order.shift()!.bytes;
      order.push({ key, value: actual, bytes }); retained += bytes;
    }
    assert.deepEqual(actual, [value]);
    const state = shared as unknown as { cacheBytes: number; cache: Map<string, unknown> };
    assert.equal(state.cacheBytes, retained); assert.equal(state.cache.size, order.length);
    assert(state.cacheBytes <= maximum);
  }
  const charged = budget as unknown as { retained: number; objects: number };
  assert(charged.retained <= maximum); assert.equal(charged.objects, charged.retained);
});

test('evicted identities are released while recently used entries remain shared', () => {
  const shared = new SharedJson(memory(), 3 * 138);
  const a = shared.intern([1]), b = shared.intern([2]), c = shared.intern([3]);
  assert.equal(shared.intern([1]), a);
  shared.intern([4]);
  assert.equal(shared.intern([1]), a); assert.equal(shared.intern([3]), c);
  assert.notEqual(shared.intern([2]), b);
});

test('nested signed zero and unsafe keys retain exact values without changing caller objects', () => {
  const shared = new SharedJson(memory());
  const input = Object.freeze({ nested: Object.freeze({ negative: -0, positive: 0 }), ['__proto__']: Object.freeze({ value: 'inert' }) });
  const first = shared.intern(input), second = shared.intern(input);
  assert.notEqual(first, second); assert.equal(first['__proto__'], second['__proto__']);
  assert.equal(Object.getPrototypeOf(first), null);
  assert(Object.is(first.nested.negative, -0)); assert(Object.is(first.nested.positive, 0));
  assert(Object.is(input.nested.negative, -0)); assert.equal(first['__proto__'].value, 'inert');
  assert.deepEqual(structuredClone(first), structuredClone(input));
});

test('oversized entries are uncached and added link slots still consume the import memory limit', () => {
  const budget = memory(), tooSmall = new SharedJson(budget, 128);
  assert.notEqual(tooSmall.intern([1]), tooSmall.intern([1]));
  assert.equal((budget as unknown as { retained: number }).retained, 0);
  const limited = new SharedJson(new ImportMemoryBudget({ ...MODEL_LIMITS, memoryBytes: 100, heapBytes: 100 }), 4096);
  assert.throws(() => limited.intern([1]), /属性共享缓存.*138 bytes.*100 bytes/u);
});
