import type { QuantityKey, QuantitySnapshot, QuantityStatus } from './quantities.ts';

/** Named instance quantity from IfcElementQuantity. Never combined with a differently named net/gross quantity. */
export interface IfcModelQuantity {
  group: string;
  name: string;
  metric: QuantityKey;
  status: QuantityStatus;
  /** SI value in m, m² or m³ when available. */
  value: number | null;
  /** IFC source provenance. Older stored records can lack these fields. */
  setId?: number;
  quantityId?: number;
  ifcType?: string;
  rawValue?: number | null;
  sourceUnit?: string | null;
  unitSource?: 'explicit' | 'project' | 'missing' | 'ambiguous';
  factorToSI?: number | null;
  measurementMethod?: string;
}

export type PropertyGroups = Record<string, Record<string, unknown>>;

/** 包内共享参数定义；索引只属于当前模型，组/单位身份保留供后续属性查询使用。 */
export interface ParameterDictionaryData {
  readonly names: readonly string[];
  readonly groups: readonly string[];
  readonly units: readonly string[];
  readonly strings: readonly string[];
  readonly numbers: readonly number[];
  readonly definitions: readonly (readonly number[])[];
}

/** 已校验的紧凑属性行；可跨 Worker 转移，不能在发送前恢复为重复的属性对象图。 */
export interface IndexedPropertyRecord {
  rows: Int32Array;
  source?: Int32Array;
}
export interface IndexedPropertiesData {
  records: Record<string, IndexedPropertyRecord>;
  maximumCacheBytes?: number;
}

export interface BimComponent {
  id: string;
  /** True for schema-derived IfcElement occurrences; spatial context stays in the viewer. */
  ifcIsElement?: boolean;
  /** Instance property groups originating from IfcElementQuantity, including unsupported nested quantities. */
  ifcQuantityGroups?: string[];
  /** Explicitly typed instance pressure measurements, keyed by JSON [group, field]. */
  ifcPressureUnits?: Record<string, { sourceUnit: string | null; factorToPa: number | null }>;
  name: string;
  category: string;
  categoryCode?: string;
  family: string;
  type: string;
  matrix: Float64Array;
  nodeIds: string[];
  properties: PropertyGroups;
  typeProperties: PropertyGroups;
  familyProperties: PropertyGroups;
  /** 仅新索引格式使用。依次对应实例、类型和族；null 表示未提供或引用缺失。 */
  propertyRefs?: [string | null, string | null, string | null];
  levelNames: string[];
  quantitySnapshot?: QuantitySnapshot;
  ifcQuantities?: IfcModelQuantity[];
  quantityIssue?: string;
  min?: number[];
  max?: number[];
}

export interface BimGeometry {
  id: string;
  positions: Float32Array;
  indices: Uint32Array;
  normals?: Float32Array;
  uv?: Float32Array;
}

export interface BimNode {
  id: string;
  geometryId: string;
  materialId: string;
  matrix: Float64Array;
}

export interface BimMaterial {
  id: string;
  raw: Record<string, unknown>;
}

export interface BimLevel {
  name: string;
  elevation?: number;
  componentIds: string[];
}

/** Package provenance, not a claim that a view snapshot covers the complete source document. */
export interface BimSource {
  [key: string]: unknown;
  schema?: string;
  product?: string;
  publisher?: string;
  exporterVersion?: string;
  revitVersion?: string;
  revitBuild?: string;
  modelName?: string;
  sourceDocument?: string;
  documentScope?: string;
  viewUniqueId?: string;
  viewName?: string;
  scope?: string;
  coordinates?: string;
  matrixLayout?: string;
  exportMethod?: string;
  lengthUnit?: string;
  linkedModels?: boolean;
  rpcGeometry?: boolean;
  independentExporter?: boolean;
  textureImages?: boolean;
  exportOptions?: Record<string, boolean>;
  exportContent?: Record<string, number>;
  quantitySnapshot?: Record<string, unknown>;
}

export interface BimModel {
  name: string;
  units?: { length: 'm' | 'mm' | 'ft' | 'unknown'; source?: string };
  source?: BimSource;
  /** Bounded, inert JSON sidecars keyed by their relative package path; not rendered HTML. */
  metadata?: Record<string, Record<string, unknown>>;
  parameterDictionary?: ParameterDictionaryData;
  indexedProperties?: IndexedPropertiesData;
  components: BimComponent[];
  geometries: Record<string, BimGeometry>;
  nodes: Record<string, BimNode>;
  materials: Record<string, BimMaterial>;
  textures: Record<string, { bytes: Uint8Array; mimeType: string }>;
  levels: BimLevel[];
  warnings: string[];
  resourceEstimates?: { renderCpuBytes: number; renderGpuBytes: number; renderObjectBytes: number };
  stats: { components: number; geometries: number; triangles: number; nodes: number };
}

export interface LoadProgress {
  phase: string;
  progress: number;
}
