import type { BimComponent, BimModel } from './model.ts';
import { bindIndexedProperties } from './property-store.ts';

export interface EngineeringData {
  dictionary: NonNullable<BimModel['parameterDictionary']>;
  properties: NonNullable<BimModel['indexedProperties']>;
  quantities: { id: string; snapshot?: BimComponent['quantitySnapshot']; issue?: string }[];
  warnings: string[];
}

export function finishGeometryPreview(model: BimModel, data: EngineeringData, positions: ReadonlyMap<string, number>, initialWarningCount: number) {
  model.parameterDictionary = data.dictionary;
  model.indexedProperties = data.properties;
  for (const c of model.components) {
    const refs = c.propertyRefs!;
    for (let i = 0; i < refs.length; i++) {
      if (refs[i] !== null && !Object.hasOwn(data.properties.records, refs[i]!)) refs[i] = null;
    }
  }
  for (const q of data.quantities) {
    const index = positions.get(q.id);
    if (index === undefined) throw new Error('工程量构件关联失效。');
    const component = model.components[index];
    if (q.snapshot) component.quantitySnapshot = q.snapshot;
    if (q.issue) component.quantityIssue = q.issue;
  }
  // Rendering may have added its own notices while engineering data was loading.
  const rendererWarnings = model.warnings.slice(initialWarningCount);
  model.warnings.length = 0;
  for (const warning of data.warnings) model.warnings.push(warning);
  for (const warning of rendererWarnings) model.warnings.push(warning);
  bindIndexedProperties(model);
}
