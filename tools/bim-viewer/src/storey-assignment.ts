import type { BimModel } from './model.ts';

/** BRIGHT's Revit exporter keeps unassigned components in a browseable LevelInfo group. */
export function unassignedStoreyGroups(model: BimModel): Set<string> {
  const groups = new Set<string>();
  const source = model.source;
  if (source?.format === 'IFC' || source?.schema !== 'Bright.Vision.Model/1' || source.independentExporter !== true) return groups;
  for (const level of model.levels) {
    // A real storey may have this exact name. A finite elevation (including zero)
    // preserves its identity. Other names may legitimately lack a global elevation.
    if (Number.isFinite(level.elevation)) continue;
    if (level.name === '未指定楼层' || (source.linkedModels === true && level.name.endsWith(' · 未指定楼层'))) groups.add(level.name);
  }
  return groups;
}
