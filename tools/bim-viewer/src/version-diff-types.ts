import type { QuantityKey, QuantityMetricSummary, QuantityStatus } from './quantities.ts';

export type ChangeKind = 'added' | 'removed' | 'modified' | 'unchanged' | 'conflict';
export interface FieldChange {
  kind: 'attribute' | 'property' | 'quantity';
  field: string;
  before: string | null;
  after: string | null;
  beforeUnit?: string | null;
  afterUnit?: string | null;
  delta?: number | null;
  beforeSI?: number | null;
  afterSI?: number | null;
  siUnit?: string;
  reason?: string;
}
export interface QuantityEvidence {
  group:string;
  name:string;
  metric:QuantityKey;
  measurementMethod?:string;
  before:import('./model.ts').IfcModelQuantity | null;
  after:import('./model.ts').IfcModelQuantity | null;
  delta:number | null;
  reason:string;
}
export interface VersionChange {
  kind: ChangeKind;
  globalId: string | null;
  beforeId: string | null;
  afterId: string | null;
  beforeIds: string[];
  afterIds: string[];
  beforeGlobalIds: (string | null)[];
  afterGlobalIds: (string | null)[];
  beforeTag: string | null;
  afterTag: string | null;
  quantityEvidence: QuantityEvidence[];
  name: string;
  category: string;
  changes: FieldChange[];
  reason?: string;
}
export interface QuantityDifference {
  group: string;
  name: string;
  metric: QuantityKey;
  measurementMethod?: string;
  unit: string;
  /** Null denotes the all-category result. */
  category: string | null;
  before: QuantityMetricSummary;
  after: QuantityMetricSummary;
  /** Delta between the two valid subtotals (after minus before). */
  delta: number | null;
  /** Each contribution has a sign consistent with after minus before. */
  matchedDelta: number;
  added: number;
  removed: number;
  gainedCoverage: number;
  lostCoverage: number;
  unresolvedDelta: number;
  comparable: number;
  transitions: Partial<Record<`${QuantityStatus}->${QuantityStatus}`, number>>;
}
export interface VersionDiff {
  beforeName: string;
  afterName: string;
  projectGlobalId: string;
  rows: VersionChange[];
  quantities: QuantityDifference[];
  counts: Record<ChangeKind, number>;
  rawIdentity:{ common:number;added:number;removed:number };
  warnings: string[];
  /** Informational candidates for manual review; never included as identity matches. */
  reviewCandidates: {
    reason: 'same_asset_id' | 'same_ifc_tag' | 'same_name_type_level';
    category: string;
    value: string;
    beforeIds: string[];
    afterIds: string[];
  }[];
}
export interface AssetRevisionSide {
  projectId: string;
  modelId: string;
  modelVersion: string;
  elements: {elementId: string; globalId: string | null; assetId: string | null; tag:string|null; category:string; label: string}[];
}
