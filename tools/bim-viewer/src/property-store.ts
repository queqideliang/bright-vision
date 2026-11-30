import type { BimComponent, BimModel, IndexedPropertiesData, IndexedPropertyRecord, ParameterDictionaryData, PropertyGroups } from './model.ts';
import { decodeParameterRecord } from './import/parameter-dictionary.ts';

export const DEFAULT_PROPERTY_CACHE_BYTES = 8 * 1024 ** 2;
const DEFAULT_PROPERTY_CACHE_ENTRIES = 256;
const emptyGroups: PropertyGroups = Object.freeze(Object.create(null));
const propertyFields = ['properties', 'typeProperties', 'familyProperties'] as const;
const componentStores = new WeakMap<BimComponent, IndexedPropertyStore>();
const dataStores = new WeakMap<IndexedPropertiesData, IndexedPropertyStore>();

/** 一次模型打开的只读属性仓库。类型/族共享同一记录；缓存按字节和条数同时受限。 */
export class IndexedPropertyStore {
  private readonly dictionary: ParameterDictionaryData;
  private readonly records: Record<string, IndexedPropertyRecord>;
  private readonly cache = new Map<string, { groups: PropertyGroups; bytes: number }>();
  private readonly maximumBytes: number;
  private readonly maximumEntries: number;
  private retainedBytes = 0;
  private decodes = 0;
  private hits = 0;
  private evictions = 0;

  constructor(dictionary: ParameterDictionaryData, data: IndexedPropertiesData,
    maximumBytes = DEFAULT_PROPERTY_CACHE_BYTES, maximumEntries = DEFAULT_PROPERTY_CACHE_ENTRIES) {
    if (!Number.isSafeInteger(maximumBytes) || maximumBytes < 0 || !Number.isSafeInteger(maximumEntries) || maximumEntries < 0)
      throw new Error('属性缓存预算无效。');
    this.dictionary = dictionary; this.records = data.records;
    this.maximumBytes = maximumBytes; this.maximumEntries = maximumEntries;
  }

  get(reference: string | null | undefined): PropertyGroups {
    if (reference == null) return emptyGroups;
    const old = this.cache.get(reference);
    if (old) {
      this.hits++; this.cache.delete(reference); this.cache.set(reference, old); return old.groups;
    }
    if (!Object.hasOwn(this.records, reference)) throw new Error('已校验的构件属性引用丢失。');
    const record = this.records[reference];
    const groups = decodeParameterRecord(this.dictionary, record); this.decodes++;
    // 字符串和名称引用全局表，不复制字符。估计新增字典、字段槽、键引用和缓存项开销。
    let fields = 0;
    for (const group of Object.values(groups)) { fields += Object.keys(group).length; Object.freeze(group); }
    Object.freeze(groups);
    const bytes = 256 + reference.length * 2 + Object.keys(groups).length * 96 + fields * 96;
    if (bytes <= this.maximumBytes && this.maximumEntries > 0) {
      while (this.cache.size && (this.cache.size >= this.maximumEntries || this.retainedBytes + bytes > this.maximumBytes)) {
        const first = this.cache.keys().next().value!;
        this.retainedBytes -= this.cache.get(first)!.bytes; this.cache.delete(first); this.evictions++;
      }
      this.cache.set(reference, { groups, bytes }); this.retainedBytes += bytes;
    }
    return groups;
  }

  get stats() {
    return { decodedRecords: this.decodes, cacheHits: this.hits, cachedRecords: this.cache.size,
      retainedBytes: this.retainedBytes, maximumBytes: this.maximumBytes, evictions: this.evictions };
  }
}

function read(component: BimComponent, index: 0 | 1 | 2): PropertyGroups {
  const store = componentStores.get(component);
  if (!store) throw new Error('构件的共享属性仓库尚未绑定。');
  return store.get(component.propertyRefs?.[index]);
}
// 共享 getter 函数，避免每个构件创建三份捕获模型/字典的闭包。
const descriptors: PropertyDescriptorMap = {
  properties: { configurable: true, enumerable: true, get(this: BimComponent) { return read(this, 0); } },
  typeProperties: { configurable: true, enumerable: true, get(this: BimComponent) { return read(this, 1); } },
  familyProperties: { configurable: true, enumerable: true, get(this: BimComponent) { return read(this, 2); } },
};

/** 收到 Worker 紧凑数据后绑定属性接口；绑定本身不解码任何参数。旧 ZIP 直接原样返回。 */
export function bindIndexedProperties(model: BimModel): BimModel {
  const data = model.indexedProperties;
  if (!data) return model;
  if (!model.parameterDictionary) throw new Error('索引属性缺少共享定义表。');
  let store = dataStores.get(data);
  if (!store) {
    store = new IndexedPropertyStore(model.parameterDictionary, data, Math.min(DEFAULT_PROPERTY_CACHE_BYTES, data.maximumCacheBytes ?? DEFAULT_PROPERTY_CACHE_BYTES));
    dataStores.set(data, store);
  }
  for (const component of model.components) {
    if (componentStores.get(component) === store) continue;
    if (!component.propertyRefs || component.propertyRefs.length !== 3) throw new Error('构件的属性引用布局无效。');
    componentStores.set(component, store); Object.defineProperties(component, descriptors);
  }
  return model;
}

export function indexedPropertyStats(model: BimModel): IndexedPropertyStore['stats'] | undefined {
  return model.indexedProperties ? dataStores.get(model.indexedProperties)?.stats : undefined;
}

/**
 * 发送到其他 Worker 前显式构造传输视图。不能直接 structuredClone 带 getter 的模型：
 * 浏览器会调用所有 getter，再次展开全部参数并复制对象图，抵消按需读取的收益。
 * 几何/节点/纹理仍引用原数据；是否 transfer 由具体调用方决定，不擅自分离查看器缓冲。
 */
export function modelForPropertyTransport(model: BimModel): BimModel {
  if (!model.indexedProperties) return model;
  const components = model.components.map(component => {
    const copy: Record<string, unknown> = {};
    for (const key of Object.keys(component)) {
      if (!(propertyFields as readonly string[]).includes(key)) copy[key] = component[key as keyof BimComponent];
    }
    for (const key of propertyFields) copy[key] = emptyGroups;
    return copy as unknown as BimComponent;
  });
  return { ...model, components };
}

/** 缓冲页可能被许多记录共享；发送者必须按底层 ArrayBuffer 去重。 */
export function indexedPropertyBuffers(model: BimModel): ArrayBuffer[] {
  const buffers = new Set<ArrayBuffer>();
  for (const record of Object.values(model.indexedProperties?.records ?? {})) {
    // 空记录没有有效载荷；将每个零长缓冲都加入 transfer 会制造无意义的 IPC 句柄。
    if (record.rows.byteLength) buffers.add(record.rows.buffer as ArrayBuffer);
    if (record.source?.byteLength) buffers.add(record.source.buffer as ArrayBuffer);
  }
  return [...buffers];
}
