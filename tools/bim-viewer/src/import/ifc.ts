import {
  IfcAPI, IFCPRODUCT, IFCELEMENT, IFCPROJECT, IFCBUILDINGSTOREY, IFCRELDEFINESBYPROPERTIES,
  IFCRELDEFINESBYTYPE, IFCRELCONTAINEDINSPATIALSTRUCTURE, IFCRELAGGREGATES,
  IFCRELNESTS, IFCRELASSOCIATESCLASSIFICATION, IFCSTYLEDITEM, IFCRELASSOCIATESMATERIAL, IFCINDEXEDCOLOURMAP, REF,
} from 'web-ifc';
import { Matrix4 } from 'three';
import type { BimComponent, BimModel, IfcModelQuantity, LoadProgress, PropertyGroups } from '../model.ts';

const namedMetricTypes: Readonly<Record<string, IfcModelQuantity['metric'] | undefined>> = {
  IFCQUANTITYLENGTH: 'length', IFCQUANTITYAREA: 'area', IFCQUANTITYVOLUME: 'volume',
};
const namedQuantityUnits = { length: ['LENGTHUNIT', 'METRE', 1], area: ['AREAUNIT', 'SQUARE_METRE', 2], volume: ['VOLUMEUNIT', 'CUBIC_METRE', 3] } as const;
const otherDimensions = ['MassExponent', 'TimeExponent', 'ElectricCurrentExponent', 'ThermodynamicTemperatureExponent', 'AmountOfSubstanceExponent', 'LuminousIntensityExponent'];

export interface IfcImportLimits {
  fileBytes: number;
  products: number;
  lines: number;
  propertyValues: number;
  propertyTextBytes: number;
  triangles: number;
  geometryBytes: number;
  placements: number;
}
export const IFC_IMPORT_LIMITS: Readonly<IfcImportLimits> = Object.freeze({
  fileBytes: 100 * 1024 ** 2, products: 200_000, lines: 2_000_000,
  propertyValues: 2_000_000, propertyTextBytes: 64 * 1024 ** 2,
  triangles: 5_000_000, geometryBytes: 256 * 1024 ** 2, placements: 500_000,
});
export interface IfcImportOptions {
  /** Read IFC product records and their relationships without creating render meshes. */
  metadataOnly?: boolean;
  /** A directory URL in browsers; an absolute filesystem directory in Node. */
  wasmPath?: string;
  onProgress?: (progress: LoadProgress) => void;
  /** Overrides may only lower the built-in budgets. Exceeding a budget fails the import. */
  limits?: Partial<IfcImportLimits>;
}
type Line = Record<string, unknown> & { expressID: number; type: number };
type Values = Record<string, unknown>;
const dict = <T>(): Record<string, T> => Object.create(null) as Record<string, T>;
const identity = () => new Float64Array([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);
const Y_TO_Z = new Matrix4().set(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1);
function record(value: unknown): value is Values { return value !== null && typeof value === 'object' && !Array.isArray(value); }
function ref(value: unknown): number | undefined {
  return record(value) && value.type === REF && Number.isSafeInteger(value.value) && Number(value.value) > 0 ? Number(value.value) : undefined;
}
function refs(value: unknown): number[] {
  return (Array.isArray(value) ? value : [value]).flatMap(item => { const id = ref(item); return id === undefined ? [] : [id]; });
}
function simple(value: unknown): unknown { return record(value) && 'value' in value ? value.value : value; }
function text(value: unknown): string { const v = simple(value); return typeof v === 'string' ? v : ''; }
function release(value: unknown): void {
  const disposable = value as { delete?: () => void } | undefined;
  disposable?.delete?.();
}

/** IFC2X3/IFC4 STEP -> shared viewer model. No network or AI requests are made.
 * Geometry is in metre-based IFC placement coordinates, Z-up; Qto/property
 * numbers retain their source values and carry separate unit descriptions.
 * This is an importer, not a complete IFC schema or design compliance validator.
 */
export async function parseIfc(bytes: Uint8Array, name: string, options: IfcImportOptions): Promise<BimModel> {
  const limits = { ...IFC_IMPORT_LIMITS, ...options.limits };
  for (const key of Object.keys(IFC_IMPORT_LIMITS) as (keyof IfcImportLimits)[]) {
    if (!Number.isSafeInteger(limits[key]) || limits[key] <= 0 || limits[key] > IFC_IMPORT_LIMITS[key])
      throw new Error(`IFC 导入预算无效：${key}`);
  }
  if (!bytes.byteLength || bytes.byteLength > limits.fileBytes) throw new Error('IFC 文件为空或超过当前导入大小上限。');
  const header = new TextDecoder().decode(bytes.subarray(0, Math.min(bytes.length, 256 * 1024)));
  if (!/^\s*ISO-10303-21\s*;/iu.test(header)) throw new Error('仅支持 IFC STEP 文件；此文件不是有效的 STEP 开头。');
  const tail = new TextDecoder().decode(bytes.subarray(Math.max(0, bytes.length - 4096)));
  if (!/ENDSEC\s*;\s*END-ISO-10303-21\s*;\s*$/iu.test(tail)) throw new Error('IFC STEP 结束标记缺失，文件可能不完整。');
  const declaredSchema = /FILE_SCHEMA\s*\(\s*\(\s*'([^']+)'\s*\)\s*\)\s*;/iu.exec(header)?.[1]?.toUpperCase();
  if (declaredSchema !== 'IFC2X3' && declaredSchema !== 'IFC4')
    throw new Error(`当前仅支持 IFC2X3 和 IFC4，文件声明为 ${declaredSchema ?? '未知或无效 schema'}。`);
  if (!(options.metadataOnly && options.wasmPath === undefined) &&
      (typeof options.wasmPath !== 'string' || !options.wasmPath.trim() || /[\u0000-\u001f]/u.test(options.wasmPath)))
    throw new Error('IFC 解析器 WASM 目录未配置。');
  const progress = (phase: string, value: number) => options.onProgress?.({ phase, progress: value });
  const api = new IfcAPI();
  let modelID: number | undefined;
  let valueCount = 0, textBytes = 0, lineReads = 0, placementCount = 0, geometryBytes = 0, triangles = 0;
  const warnings: string[] = [];
  let warningCount = 0, unsupportedDefinitions = 0, allocatedBufferBytes = 0;
  const warn = (message: string) => { warningCount++; if (warnings.length < 200) warnings.push(message); };
  const failBudget = (kind: string): never => { throw new Error(`IFC ${kind}超过当前导入预算；未生成部分审核结果，请拆分模型后重试。`); };
  // Small objects share transferable backing pages, rather than producing
  // hundreds of thousands of IPC handles. Large individual arrays stay bounded.
  const allocator = <T extends Float32Array | Uint32Array | Float64Array>(create: (length: number) => T, bytesPerElement: number) => {
    const capacity = 256 * 1024 / bytesPerElement;
    let page = create(0), offset = 0;
    const allocate = (length: number) => {
      allocatedBufferBytes += length * bytesPerElement;
      if (allocatedBufferBytes > limits.geometryBytes + limits.placements * 128 + 3 * 256 * 1024) failBudget('输出缓冲内存');
      return create(length);
    };
    return (length: number): T => {
      if (length > capacity) return allocate(length);
      if (offset + length > page.length) { page = allocate(capacity); offset = 0; }
      const result = page.subarray(offset, offset + length) as T; offset += length; return result;
    };
  };
  const floats = allocator(length => new Float32Array(length), 4);
  const integers = allocator(length => new Uint32Array(length), 4);
  const matrices = allocator(length => new Float64Array(length), 8);
  const identityMatrix = identity();
  const countValue = (v: unknown) => {
    if (++valueCount > limits.propertyValues) failBudget('属性数据');
    if (typeof v === 'string') { textBytes += v.length * 2; if (textBytes > limits.propertyTextBytes) failBudget('属性文本'); }
  };
  const scalar = (value: unknown, depth = 0): unknown => {
    countValue(value);
    if (depth > 16) throw new Error('IFC 属性嵌套超过支持深度。');
    if (value == null) return null;
    if (typeof value === 'number') { if (!Number.isFinite(value)) throw new Error('IFC 属性包含无效数字。'); return value; }
    if (typeof value === 'string' || typeof value === 'boolean') return value;
    if (Array.isArray(value)) return value.map(v => scalar(v, depth + 1));
    if (record(value) && value.type === REF) return { expressID: ref(value), reference: true };
    if (record(value) && 'value' in value) return scalar(value.value, depth + 1);
    throw new Error('IFC 属性值无法可靠读取。');
  };
  try {
    progress('初始化 IFC 解析器', 0.01);
    const directory = options.wasmPath?.replaceAll('\\', '/').replace(/\/?$/u, '/');
    await api.Init(directory ? file => `${directory}${file}` : undefined, true);
    progress('解析 IFC STEP 数据', 0.04);
    modelID = api.OpenModel(bytes, { COORDINATE_TO_ORIGIN: true, ALLOW_INCOMPATIBLE_SCHEMA_ALIASES: false,
      MEMORY_LIMIT: 512 * 1024 ** 2, CIRCLE_SEGMENTS: 24 });
    if (modelID < 0) { modelID = undefined; throw new Error('IFC 解析失败；请检查文件完整性和 schema。'); }
    const mid = modelID;
    if (api.GetModelSchema(mid) !== declaredSchema) throw new Error('IFC 解析 schema 与文件声明不一致。');
    const allLines = api.GetAllLines(mid);
    try { if (allLines.size() > limits.lines) failBudget('实体行数'); } finally { release(allLines); }
    const read = (id: number): Line => {
      if (++lineReads > limits.lines * 4) failBudget('实体读取次数');
      const result = api.GetLine(mid, id, false) as Line | undefined;
      if (!result || result.expressID !== id) throw new Error(`无法读取 IFC 实体 #${id}。`);
      return result;
    };
    const ids = (type: number, inherited = false): number[] => {
      const vector = api.GetLineIDsWithType(mid, type, inherited);
      try { if (vector.size() > limits.lines) failBudget('实体集合'); return Array.from({ length: vector.size() }, (_, i) => vector.get(i)); }
      finally { release(vector); }
    };
    const typeName = (line: Line) => api.GetNameFromTypeCode(line.type).toUpperCase();
    const projects = ids(IFCPROJECT);
    if (projects.length !== 1) throw new Error('当前 IFC 导入要求一个 IfcProject，以明确模型单位。');
    const unitAssignment = ref(read(projects[0]!).UnitsInContext);
    if (!unitAssignment) throw new Error('IFC 项目未声明单位，不能可靠确定几何尺度。');
    const unitLines = refs(read(unitAssignment).Units).map(read);
    const lengthUnits = unitLines.filter(line => text(line.UnitType) === 'LENGTHUNIT');
    if (lengthUnits.length !== 1) throw new Error('IFC 项目长度单位缺失或不唯一。');
    const prefixes: Record<string, number> = { EXA: 1e18, PETA: 1e15, TERA: 1e12, GIGA: 1e9, MEGA: 1e6, KILO: 1e3,
      HECTO: 1e2, DECA: 10, '': 1, DECI: .1, CENTI: .01, MILLI: .001, MICRO: 1e-6, NANO: 1e-9, PICO: 1e-12, FEMTO: 1e-15, ATTO: 1e-18 };
    const lengthFactor = (line: Line, visited = new Set<number>()): number => {
      if (visited.has(line.expressID) || visited.size > 8) throw new Error('IFC 长度单位转换包含循环或过深引用。');
      visited.add(line.expressID);
      if (typeName(line) === 'IFCSIUNIT') {
        const factor = prefixes[text(line.Prefix)];
        if (text(line.Name) !== 'METRE' || factor === undefined) throw new Error('当前不支持该 IFC SI 长度单位。');
        return factor;
      }
      if (typeName(line) !== 'IFCCONVERSIONBASEDUNIT') throw new Error('当前不支持该 IFC 长度单位转换。');
      const conversionID = ref(line.ConversionFactor);
      if (!conversionID) throw new Error('IFC 长度单位缺少转换系数。');
      const conversion = read(conversionID), baseID = ref(conversion.UnitComponent), number = simple(conversion.ValueComponent);
      if (!baseID || typeof number !== 'number' || !Number.isFinite(number) || number <= 0) throw new Error('IFC 长度单位转换系数无效。');
      return number * lengthFactor(read(baseID), visited);
    };
    const metresPerUnit = lengthFactor(lengthUnits[0]!);
    if (!Number.isFinite(metresPerUnit) || metresPerUnit < 1e-9 || metresPerUnit > 1e6) throw new Error('IFC 长度单位尺度超出支持范围。');
    const unitLabel = (unit: Line) => [text(unit.Prefix), text(unit.Name) || typeName(unit)].filter(Boolean).join(' ');
    const projectUnitLines = new Map<string, Line[]>();
    for (const unit of unitLines) {
      const key = text(unit.UnitType);
      const list = projectUnitLines.get(key) ?? [];
      list.push(unit);
      projectUnitLines.set(key, list);
    }
    const projectUnits = Object.fromEntries([...projectUnitLines].map(([key, lines]) =>
      [key, lines.length === 1 ? unitLabel(lines[0]!) : '单位不唯一 / ambiguous']));
    const explicitUnit = (value: unknown, fallback?: string) => {
      const id = ref(value); return id ? unitLabel(read(id)) : fallback ?? '未声明单位';
    };
    type Metric = IfcModelQuantity['metric'];
    const quantityFactor = (unit: Line, metric: Metric, visited = new Set<number>()): number | null => {
      const [unitType, siName, power] = namedQuantityUnits[metric];
      if (text(unit.UnitType) !== unitType || visited.has(unit.expressID) || visited.size > 8) return null;
      const kind = typeName(unit);
      if (kind === 'IFCSIUNIT') {
        const prefix = prefixes[text(unit.Prefix)];
        return text(unit.Name) === siName && prefix !== undefined ? prefix ** power : null;
      }
      const dimId = ref(unit.Dimensions), conversionId = ref(unit.ConversionFactor);
      if (kind !== 'IFCCONVERSIONBASEDUNIT' || !dimId || !conversionId) return null;
      const dim = read(dimId);
      if (typeName(dim) !== 'IFCDIMENSIONALEXPONENTS' || simple(dim.LengthExponent) !== power ||
          otherDimensions.some(key => simple(dim[key]) !== 0)) return null;
      const conversion = read(conversionId), amount = simple(conversion.ValueComponent), baseId = ref(conversion.UnitComponent);
      if (typeName(conversion) !== 'IFCMEASUREWITHUNIT' || !baseId || typeof amount !== 'number' || !Number.isFinite(amount) || amount <= 0) return null;
      // Some exporters use an untyped real for the factor. A dimensioned
      // measure must agree with the base unit, even when its number looks plausible.
      const valueKind = record(conversion.ValueComponent) ? conversion.ValueComponent.name : undefined;
      const scalarFactors = ['IFCREAL', 'IFCINTEGER', 'IFCRATIOMEASURE', 'IFCPOSITIVERATIOMEASURE'];
      if (!scalarFactors.includes(String(valueKind)) && valueKind !== `IFC${metric.toUpperCase()}MEASURE` &&
          !(metric === 'length' && (valueKind === 'IFCPOSITIVELENGTHMEASURE' || valueKind === 'IFCNONNEGATIVELENGTHMEASURE'))) return null;
      visited.add(unit.expressID);
      const base = quantityFactor(read(baseId), metric, visited);
      const factor = base === null ? null : amount * base;
      return factor !== null && Number.isFinite(factor) && factor > 0 ? factor : null;
    };
    type QuantityUnit = Pick<IfcModelQuantity, 'unitSource' | 'sourceUnit' | 'factorToSI'>;
    const quantityUnitCache = new Map<string, QuantityUnit>();
    const quantityUnit = (metric: Metric, unitId?: number): QuantityUnit => {
      const key = `${metric}:${unitId ?? 'project'}`;
      const cached = quantityUnitCache.get(key);
      if (cached) return cached;
      const matches = unitId ? [read(unitId)] : projectUnitLines.get(namedQuantityUnits[metric][0]) ?? [];
      const unit = matches.length === 1 ? matches[0] : undefined;
      const resolved: QuantityUnit = {
        unitSource: unitId ? 'explicit' : unit ? 'project' : matches.length ? 'ambiguous' : 'missing',
        sourceUnit: unit ? unitLabel(unit) : null,
        factorToSI: unit ? quantityFactor(unit, metric) : null,
      };
      quantityUnitCache.set(key, resolved);
      return resolved;
    };
    const productIDs = ids(IFCPRODUCT, true);
    const elementIDs = new Set(ids(IFCELEMENT, true));
    if (!productIDs.length) throw new Error('IFC 中没有可读取的 IfcProduct 实体。');
    if (productIDs.length > limits.products) failBudget('构件数量');
    const components: BimComponent[] = [], componentMap = new Map<number, BimComponent>();
    progress('读取 IFC 构件与标识', 0.12);
    for (let i = 0; i < productIDs.length; i++) {
      const id = productIDs[i]!, line = read(id), ifcType = api.GetNameFromTypeCode(line.type);
      const core: Values = dict();
      for (const key of ['GlobalId', 'Name', 'Description', 'ObjectType', 'Tag', 'PredefinedType']) core[key] = scalar(line[key]);
      core.ExpressId = id; core.IfcType = ifcType;
      const component: BimComponent = { id: String(id), ifcIsElement: elementIDs.has(id), name: text(line.Name) || `${ifcType} #${id}`, category: ifcType,
        categoryCode: ifcType, family: '', type: '', matrix: identityMatrix, nodeIds: [], levelNames: [],
        properties: { IFC: core }, typeProperties: dict(), familyProperties: dict() };
      components.push(component); componentMap.set(id, component);
      if (i % 1000 === 0) progress('读取 IFC 构件与标识', .12 + .1 * i / productIDs.length);
    }
    const merge = (target: PropertyGroups, source: PropertyGroups) => {
      for (const [group, values] of Object.entries(source)) {
        countValue(group);
        if (!target[group]) target[group] = values;
        else if (target[group] !== values) {
          for (const [key, value] of Object.entries(values)) {
            if (Object.hasOwn(target[group], key) && !Object.is(target[group][key], value))
              throw new Error(`IFC 同名属性 ${group}.${key} 存在多个不同值，不能无损合并。`);
          }
          target[group] = { ...target[group], ...values };
        }
      }
    };
    const definitions = new Map<number, PropertyGroups>();
    const quantityGroupNames = new Map<number, string>();
    const namedQuantities = new Map<number, IfcModelQuantity[]>();
    const pressureUnits = new Map<number, NonNullable<BimComponent['ifcPressureUnits']>>();
    const definition = (id: number): PropertyGroups => {
      const cached = definitions.get(id); if (cached) return cached;
      const line = read(id), kind = typeName(line), groups: PropertyGroups = dict(), values: Values = dict(), units: Values = dict();
      const group = text(line.Name) || `${kind} #${id}`;
      if (kind === 'IFCELEMENTQUANTITY') quantityGroupNames.set(id, group);
      const property = (propertyID: number, depth = 0): unknown => {
        if (depth > 12) throw new Error('IFC 复合属性嵌套超过支持深度。');
        const p = read(propertyID), t = typeName(p), propertyName = text(p.Name) || `#${propertyID}`;
        countValue(propertyName);
        if (p.Unit != null) units[`${group}.${propertyName}`] = explicitUnit(p.Unit);
        if (t === 'IFCPROPERTYSINGLEVALUE') {
          if (depth === 0 && record(p.NominalValue) && p.NominalValue.name === 'IFCPRESSUREMEASURE') {
            const unitId = ref(p.Unit);
            const candidates = unitId ? [read(unitId)] : projectUnitLines.get('PRESSUREUNIT') ?? [];
            const unit = candidates.length === 1 ? candidates[0] : undefined;
            const sourceUnit = unit ? unitLabel(unit) : null;
            const factorToPa = unit && typeName(unit) === 'IFCSIUNIT' && text(unit.Name) === 'PASCAL' && text(unit.UnitType) === 'PRESSUREUNIT'
              ? prefixes[text(unit.Prefix)] ?? null : null;
            if (sourceUnit) units[`${group}.${propertyName}`] = sourceUnit;
            if (!pressureUnits.has(id)) pressureUnits.set(id, dict());
            pressureUnits.get(id)![JSON.stringify([group,propertyName])] = {sourceUnit,factorToPa};
          }
          return scalar(p.NominalValue);
        }
        if (t === 'IFCPROPERTYENUMERATEDVALUE') return scalar(p.EnumerationValues);
        if (t === 'IFCPROPERTYLISTVALUE') return scalar(p.ListValues);
        if (t === 'IFCPROPERTYBOUNDEDVALUE') return { lower: scalar(p.LowerBoundValue), upper: scalar(p.UpperBoundValue), setPoint: scalar(p.SetPointValue) };
        if (t === 'IFCPROPERTYTABLEVALUE') return { defining: scalar(p.DefiningValues), defined: scalar(p.DefinedValues) };
        if (t === 'IFCPROPERTYREFERENCEVALUE') return scalar(p.PropertyReference);
        if (t === 'IFCCOMPLEXPROPERTY' || t === 'IFCPHYSICALCOMPLEXQUANTITY') {
          const nested: Values = dict();
          for (const child of refs(p.HasProperties ?? p.HasQuantities)) nested[text(read(child).Name) || `#${child}`] = property(child, depth + 1);
          return nested;
        }
        const quantityKeys: Record<string, [string, string | undefined]> = {
          IFCQUANTITYLENGTH: ['LengthValue', projectUnits.LENGTHUNIT], IFCQUANTITYAREA: ['AreaValue', projectUnits.AREAUNIT],
          IFCQUANTITYVOLUME: ['VolumeValue', projectUnits.VOLUMEUNIT], IFCQUANTITYCOUNT: ['CountValue', 'count'],
          IFCQUANTITYWEIGHT: ['WeightValue', projectUnits.MASSUNIT], IFCQUANTITYTIME: ['TimeValue', projectUnits.TIMEUNIT],
        };
        const quantity = quantityKeys[t];
        if (quantity) {
          units[`${group}.${propertyName}`] = explicitUnit(p.Unit, quantity[1]);
          const value = scalar(p[quantity[0]]);
          const metric = namedMetricTypes[t];
          if (metric && depth === 0 && kind === 'IFCELEMENTQUANTITY') {
            const unit = quantityUnit(metric, ref(p.Unit));
            const rawValue = typeof value === 'number' && Number.isFinite(value) ? value : null;
            const normalized = rawValue !== null && unit.factorToSI != null ? rawValue * unit.factorToSI : null;
            const status = value == null ? 'missing' : rawValue === null || rawValue < 0 ? 'invalid' :
              normalized === null ? 'unavailable' : Number.isFinite(normalized) ? 'available' : 'invalid';
            if (!namedQuantities.has(id)) namedQuantities.set(id, []);
            namedQuantities.get(id)!.push({ group, name: propertyName, metric, status, value: status === 'available' ? normalized : null,
              setId: id, quantityId: propertyID, ifcType: t, rawValue, ...unit, measurementMethod: text(line.MethodOfMeasurement) || undefined });
          }
          return value;
        }
        throw new Error(`当前不能可靠读取属性实体 ${t} #${propertyID}，未生成不完整审核模型。`);
      };
      if (kind !== 'IFCPROPERTYSET' && kind !== 'IFCELEMENTQUANTITY') {
        unsupportedDefinitions++;
        warn(`未解析属性定义 ${kind} #${id}；该定义不在本次属性覆盖范围内。`);
        definitions.set(id, groups); return groups;
      }
      for (const propertyID of refs(line.HasProperties ?? line.Quantities)) {
        const key = text(read(propertyID).Name) || `#${propertyID}`;
        if (Object.hasOwn(values, key)) throw new Error(`IFC 属性组 ${group} 中存在重复名称 ${key}，不能无损合并。`);
        values[key] = property(propertyID);
      }
      groups[group] = values;
      if (Object.keys(units).length) groups['IFC source units'] = units;
      definitions.set(id, groups); return groups;
    };
    const attachDefinitions = (target: PropertyGroups, assigned: Set<number>, component?: BimComponent) => {
      const seen = new Set<string>(), collisions = new Set<string>();
      for (const id of assigned) {
        const groups = definition(id);
        for (const group of Object.keys(groups)) {
          if (seen.has(group)) collisions.add(group);
          seen.add(group);
        }
      }
      for (const id of assigned) {
        const groups = definitions.get(id)!;
        const group = quantityGroupNames.get(id);
        if (component && pressureUnits.has(id)) {
          const resolved = component.ifcPressureUnits ??= dict();
          for (const [field,unit] of Object.entries(pressureUnits.get(id)!)) {
            const old = resolved[field];
            resolved[field] = old && (old.sourceUnit !== unit.sourceUnit || old.factorToPa !== unit.factorToPa)
              ? {sourceUnit:null,factorToPa:null} : unit;
          }
        }
        if (component && group) (component.ifcQuantityGroups ??= []).push(collisions.has(group) ? `${group} [#${id}]` : group);
        if (group && collisions.has(group)) {
          // Distinct measurement methods may legally assign same-named sets
          // to one element. Keep their raw properties and unit labels separate.
          const qualified = `${group} [#${id}]`;
          const renamed: PropertyGroups = { [qualified]: groups[group]! };
          const labels = groups['IFC source units'];
          if (labels) renamed['IFC source units'] = Object.fromEntries(Object.entries(labels).map(([key, label]) =>
            [qualified + key.slice(group.length), label]));
          merge(target, renamed);
        } else merge(target, groups);
        const quantities = component && namedQuantities.get(id);
        if (component && quantities?.length) {
          component.ifcQuantities ??= [];
          for (const quantity of quantities) { countValue(quantity.quantityId); component.ifcQuantities.push(quantity); }
        }
      }
    };
    progress('读取 IFC 属性与原始数量', .23);
    const assignedSets = new Map<number, Set<number>>();
    for (const id of ids(IFCRELDEFINESBYPROPERTIES)) {
      const relation = read(id), select = relation.RelatingPropertyDefinition;
      // IFC4 IfcPropertySetDefinitionSet is a typed aggregate whose web-ifc
      // representation stores numeric express IDs instead of individual handles.
      const definitionIds: number[] = record(select) && select.type === REF && Array.isArray(select.value)
        ? select.value.filter((value): value is number => Number.isSafeInteger(value) && value > 0)
        : refs(select);
      for (const target of refs(relation.RelatedObjects)) {
        if (!componentMap.has(target)) continue;
        let assigned = assignedSets.get(target);
        if (!assigned) { assigned = new Set(); assignedSets.set(target, assigned); }
        for (const definitionId of definitionIds) { countValue(definitionId); assigned.add(definitionId); }
      }
    }
    for (const [target, assigned] of assignedSets) {
      const component = componentMap.get(target)!;
      attachDefinitions(component.properties, assigned, component);
    }
    assignedSets.clear();
    const types = new Map<number, number>(), typeGroups = new Map<number, PropertyGroups>();
    progress('读取 IFC 类型继承与分类', .32);
    for (const id of ids(IFCRELDEFINESBYTYPE)) {
      const relation = read(id), typeID = ref(relation.RelatingType); if (!typeID) throw new Error(`IFC 类型关系 #${id} 缺少目标。`);
      const type = read(typeID);
      let groups = typeGroups.get(typeID);
      if (!groups) {
        groups = { IFC: { ExpressId: typeID, IfcType: api.GetNameFromTypeCode(type.type), GlobalId: scalar(type.GlobalId), Name: scalar(type.Name) } };
        attachDefinitions(groups, new Set(refs(type.HasPropertySets)));
        typeGroups.set(typeID, groups);
      }
      for (const target of refs(relation.RelatedObjects)) {
        const component = componentMap.get(target); if (!component) continue;
        if (types.has(target) && types.get(target) !== typeID) throw new Error(`IFC 构件 #${target} 被关联到多个类型。`);
        types.set(target, typeID); component.type = text(type.Name); component.typeProperties = groups;
      }
    }
    const classifications = new Map<number, Values>();
    for (const id of ids(IFCRELASSOCIATESCLASSIFICATION)) {
      const relation = read(id), classID = ref(relation.RelatingClassification); if (!classID) throw new Error(`IFC 分类关系 #${id} 缺少目标。`);
      const classification = read(classID);
      const code = text(classification.Identification ?? classification.ItemReference);
      let root = classification; const visited = new Set<number>();
      while (typeName(root) !== 'IFCCLASSIFICATION') {
        if (visited.has(root.expressID) || visited.size > 32) throw new Error('IFC 分类引用包含循环或过深引用。');
        visited.add(root.expressID); const parent = ref(root.ReferencedSource); if (!parent) break; root = read(parent);
      }
      const system = typeName(root) === 'IFCCLASSIFICATION' ? text(root.Name) : '';
      if (!system || !code) warn(`分类关系 #${id} 缺少明确体系或编码，已保留原始分类信息，不能视为分类通过。`);
      for (const target of refs(relation.RelatedObjects)) {
        countValue(code);
        let values = classifications.get(target); if (!values) { values = dict(); classifications.set(target, values); }
        const key = system || `未声明分类体系 #${root.expressID}`;
        const value = code || null;
        if (!(key in values)) values[key] = value;
        else if (values[key] !== value) values[key] = [...(Array.isArray(values[key]) ? values[key] as unknown[] : [values[key]]), value];
      }
    }
    for (const [id, values] of classifications) {
      const target = componentMap.get(id)?.properties ?? typeGroups.get(id);
      if (target) {
        if (target.Classification) throw new Error('IFC 属性组名称 Classification 与分类关系冲突，不能无损合并。');
        target.Classification = values;
      }
    }
    progress('读取 IFC 空间层级', .4);
    const parents = new Map<number, Set<number>>();
    for (const relationType of [IFCRELCONTAINEDINSPATIALSTRUCTURE, IFCRELAGGREGATES, IFCRELNESTS]) {
      for (const id of ids(relationType)) {
        const relation = read(id), parent = ref(relation.RelatingStructure ?? relation.RelatingObject);
        if (!parent) throw new Error(`IFC 空间关系 #${id} 缺少父实体。`);
        for (const child of refs(relation.RelatedElements ?? relation.RelatedObjects)) {
          countValue(child); if (!parents.has(child)) parents.set(child, new Set()); parents.get(child)!.add(parent);
        }
      }
    }
    const levels = ids(IFCBUILDINGSTOREY).map(id => {
      const line = read(id), elevation = simple(line.Elevation);
      return { id, name: text(line.Name) || `IfcBuildingStorey #${id}`,
        elevation: typeof elevation === 'number' && Number.isFinite(elevation) ? elevation * metresPerUnit : undefined,
        componentIds: [] as string[] };
    });
    const levelMap = new Map(levels.map(level => [level.id, level]));
    for (const [id, component] of componentMap) {
      const pending = [id], visited = new Set<number>();
      while (pending.length) {
        const at = pending.pop()!; if (visited.has(at)) continue;
        if (visited.size >= 256) throw new Error(`IFC 构件 #${id} 空间祖先超过支持范围。`);
        visited.add(at); countValue(at);
        const level = levelMap.get(at);
        if (level) { if (!component.levelNames.includes(level.name)) component.levelNames.push(level.name); level.componentIds.push(component.id); }
        else pending.push(...(parents.get(at) ?? []));
      }
    }
    const model: BimModel = {
      name, units: { length: 'm', source: `IFC placement coordinates; source length unit ${unitLabel(lengthUnits[0]!)}` },
      source: { format: 'IFC', schema: declaredSchema, product: 'web-ifc', exporterVersion: api.GetVersion(), modelName: name,
        projectGlobalId: text(read(projects[0]!).GlobalId),
        coordinates: 'IFC placement coordinates in metres, Z-up; no map/CRS conversion', matrixLayout: 'column-major', lengthUnit: 'm',
        scope: 'IfcProduct records; IFC property sets, quantities, type inheritance, containment and classifications',
        sourceLengthUnit: unitLabel(lengthUnits[0]!), metresPerSourceUnit: metresPerUnit },
      components, geometries: dict(), nodes: dict(), materials: dict(), textures: dict(),
      levels: levels.map(({ id: _id, ...level }) => level), warnings,
      stats: { components: components.length, geometries: 0, triangles: 0, nodes: 0 },
    };
    if (options.metadataOnly) return model;
    // web-ifc supplies a colour per placement, including a default for unstyled solids.
    // Direct surface styles can also recover transparency lost in tessellation.
    const styled=new Map<number,number[]>();
    const visitedStyle=new Set<number>();
    function surface(id:number,depth=0):number[]|undefined {
      if(depth>6 || visitedStyle.has(id))return;
      visitedStyle.add(id);
      const line=read(id), colour=ref(line.SurfaceColour);
      if(colour){
        const rgb=read(colour), values=[rgb.Red,rgb.Green,rgb.Blue].map(v=>Number(simple(v)));
        const alpha=1-Number(simple(line.Transparency)??0);
        if([...values,alpha].every(v=>Number.isFinite(v)&&v>=0&&v<=1))return [...values,alpha];
      }
      for(const child of refs(line.Styles)){const result=surface(child,depth+1);if(result)return result;}
      return;
    }
    const styleItems=ids(IFCSTYLEDITEM);
    let hasInheritedStyle=false;
    const hasIndirect=ids(IFCRELASSOCIATESMATERIAL).length>0 || ids(IFCINDEXEDCOLOURMAP).length>0;
    for(const id of styleItems){
      const line=read(id), item=ref(line.Item);
      if(item){if(typeName(read(item))==='IFCMAPPEDITEM')hasInheritedStyle=true; visitedStyle.clear();const rgba=surface(id);if(rgba)styled.set(item,rgba);}
    }
    let unstyled=0,unresolved=0;
    progress('生成 IFC 几何', .47);
    api.StreamAllMeshes(mid, (mesh, index, total) => {
      const component = componentMap.get(mesh.expressID);
      if (!component) throw new Error(`IFC 几何 #${mesh.expressID} 没有对应 IfcProduct 记录。`);
      for (let i = 0; i < mesh.geometries.size(); i++) {
        if (++placementCount > limits.placements) failBudget('几何放置数量');
        const placement = mesh.geometries.get(i), geometryID = String(placement.geometryExpressID);
        if (!model.geometries[geometryID]) {
          const geometry = api.GetGeometry(mid, placement.geometryExpressID);
          try {
            const vertexSize = geometry.GetVertexDataSize(), indexSize = geometry.GetIndexDataSize();
            if (!vertexSize || !indexSize) { warn(`构件 #${mesh.expressID} 的几何 #${geometryID} 没有三角面。`); continue; }
            if (vertexSize % 6 || indexSize % 3) throw new Error(`IFC 几何 #${geometryID} 的缓冲布局无效。`);
            geometryBytes += vertexSize * 4 + indexSize * 4;
            triangles += indexSize / 3;
            if (geometryBytes > limits.geometryBytes) failBudget('几何内存');
            if (triangles > limits.triangles) failBudget('唯一几何三角面');
            const vertices = api.GetVertexArray(geometry.GetVertexData(), vertexSize);
            const count = vertexSize / 6, positions = floats(count * 3), normals = floats(count * 3);
            for (let v = 0; v < count; v++) {
              for (let axis = 0; axis < 3; axis++) {
                const position = vertices[v * 6 + axis]!, normal = vertices[v * 6 + axis + 3]!;
                if (!Number.isFinite(position) || !Number.isFinite(normal)) throw new Error('IFC 几何包含非有限坐标。');
                positions[v * 3 + axis] = position; normals[v * 3 + axis] = normal;
              }
            }
            const indices = integers(indexSize); indices.set(api.GetIndexArray(geometry.GetIndexData(), indexSize));
            if (indices.some(vertex => vertex >= count)) throw new Error('IFC 几何索引超出顶点范围。');
            model.geometries[geometryID] = { id: geometryID, positions, normals, indices };
          } finally { geometry.delete(); }
        }
        const color=placement.color, parsed=[color.x,color.y,color.z,color.w];
        if(!parsed.every(Number.isFinite)) throw new Error('IFC 材质包含无效颜色。');
        const source=styled.get(placement.geometryExpressID);
        const defaultWhite=parsed.every(v=>Math.abs(v-1)<1e-6);
        const geometryType=api.GetNameFromTypeCode(api.GetLineType(mid,placement.geometryExpressID)).toUpperCase();
        const directSolid=['IFCEXTRUDEDAREASOLID','IFCREVOLVEDAREASOLID','IFCFACETEDBREP','IFCBLOCK'].includes(geometryType);
        const missing=!source && defaultWhite && !hasIndirect && (styleItems.length===0 || directSolid && !hasInheritedStyle);
        const origin=source?'surface-style':missing?'missing':'parsed-appearance';
        if(missing)unstyled++;else if(!source)unresolved++;
        const rgba=source && defaultWhite?source:parsed;
        const materialID=[origin,...rgba,missing?component.category:''].join(':');
        model.materials[materialID] ??= {id:materialID,raw:{color:rgba.slice(0,3),opacity:rgba[3],
          ifcAppearance:origin, ...(missing?{fallbackCategory:component.category}:{})}};
        const nodeID = `${component.id}:${i}`;
        if (model.nodes[nodeID]) throw new Error('IFC 几何放置编号重复。');
        const matrix = placement.flatTransformation;
        if (matrix.length !== 16 || !matrix.every(Number.isFinite)) throw new Error('IFC 几何变换矩阵无效。');
        const nodeMatrix = matrices(16); nodeMatrix.set(matrix);
        model.nodes[nodeID] = { id: nodeID, geometryId: geometryID, materialId: materialID, matrix: nodeMatrix };
        component.nodeIds.push(nodeID);
      }
      if (index % 100 === 0) progress('生成 IFC 几何', .47 + .4 * (index + 1) / Math.max(1, total));
    }, true);
    if(unstyled)warn('IFC · '+unstyled+' 个几何放置缺少源外观，可在视点面板选择类别着色。');
    if(unresolved)warn('IFC · '+unresolved+' 个几何放置采用解析器外观，未确认直接表面样式。');
    progress('恢复 IFC 坐标并核对模型', .9);
    const coordinationValues = api.GetCoordinationMatrix(mid);
    if (coordinationValues.length !== 16 || !coordinationValues.every(Number.isFinite)) throw new Error('IFC 协调矩阵无效。');
    const coordination = new Matrix4().fromArray(coordinationValues);
    if (Math.abs(coordination.determinant()) < 1e-12) throw new Error('IFC 协调矩阵不可逆。');
    // web-ifc applies source-length -> metres in flatTransformation already.
    // Restore COORDINATE_TO_ORIGIN before converting its Y-up output to Z-up.
    const restore = Y_TO_Z.clone().multiply(coordination.invert());
    const matrix = new Matrix4(); let placedTriangles = 0;
    for (const node of Object.values(model.nodes)) {
      matrix.fromArray(node.matrix).premultiply(restore);
      if (!matrix.elements.every(Number.isFinite)) throw new Error('IFC 还原坐标包含非有限数字。');
      node.matrix.set(matrix.elements);
      placedTriangles += model.geometries[node.geometryId]!.indices.length / 3;
      if (placedTriangles > limits.triangles) failBudget('放置后三角面');
    }
    const withGeometry = components.filter(c => c.nodeIds.length).length;
    if (withGeometry < components.length) warn(`${components.length - withGeometry} 个 IfcProduct 记录没有已生成的几何，已保留属性用于审核；不代表几何完整。`);
    if (warningCount > warnings.length) warnings.push(`共 ${warningCount} 项导入提示，仅列出前 ${warnings.length} 项；覆盖统计见 IFC 导入元数据。`);
    model.metadata = { 'ifc-import.json': {
      schema: declaredSchema, engine: `web-ifc ${api.GetVersion()}`, products: components.length, productsWithGeometry: withGeometry,
      uniqueGeometryTriangles: triangles, placedTriangles,
      coordinationMatrix: coordinationValues, sourceUnits: projectUnits, quantities: 'Original IFC values, units in IFC source units groups; not Revit quantity snapshots',
      propertyCoverage: unsupportedDefinitions ? 'partial-see-warnings' : 'supported-property-sets-and-quantities',
      unsupportedPropertyDefinitions: unsupportedDefinitions, warningCount,
      scope: 'IFC2X3/IFC4 common products; not full IFC validation; no geographic CRS/map conversion',
    } };
    model.stats = { components: components.length, nodes: Object.keys(model.nodes).length,
      geometries: Object.keys(model.geometries).length, triangles };
    progress('IFC 模型读取完成', 1);
    return model;
  } catch (error) {
    throw new Error(`IFC 导入失败：${error instanceof Error ? error.message : String(error)}`);
  } finally {
    try { if (modelID !== undefined) api.CloseModel(modelID); }
    finally { if (api.wasmModule) api.Dispose(); }
  }
}
