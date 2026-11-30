// Copyright 2026 BRIGHT VISION. Licensed under Apache-2.0; see ../LICENSE.
import naming from './shared/compliance/naming-rules.json' with { type: 'json' };
import uniclass from './shared/compliance/uniclass-2015.json' with { type: 'json' };
import eir from './shared/compliance/eir-templates.json' with { type: 'json' };
import type { BimComponent, PropertyGroups } from './model.ts';

export interface DeliveryCheck {
  field: string; actual: unknown; expected: string; suggestion: string; severity?: 'ERROR' | 'WARNING';
}
export const deliveryTemplate = eir.templates.default.rules;
const eirMap = new Map(deliveryTemplate.map(rule => [rule.ifc_class.toLowerCase(), rule]));
const categoryMap: Record<string, string> = {
  '墙':'IfcWall', '墙体':'IfcWall', walls:'IfcWall', ost_walls:'IfcWall',
  '门':'IfcDoor', doors:'IfcDoor', ost_doors:'IfcDoor', '窗':'IfcWindow', windows:'IfcWindow', ost_windows:'IfcWindow',
  '楼板':'IfcSlab', floors:'IfcSlab', ost_floors:'IfcSlab', '柱':'IfcColumn', '结构柱':'IfcColumn', '建筑柱':'IfcColumn',
  columns:'IfcColumn', ost_columns:'IfcColumn', ost_structuralcolumns:'IfcColumn', '楼梯':'IfcStair', stairs:'IfcStair', ost_stairs:'IfcStair',
  '房间':'IfcSpace', rooms:'IfcSpace', ost_rooms:'IfcSpace', '空间':'IfcSpace', ost_mep_spaces:'IfcSpace',
  '梁':'IfcBeam', beams:'IfcBeam', '幕墙':'IfcCurtainWall', '屋顶':'IfcRoof', roofs:'IfcRoof', ost_roofs:'IfcRoof',
};
const knownCodes = new Set([...Object.keys(uniclass.products), ...Object.keys(uniclass.systems)]);
const prefix = new RegExp(uniclass.lookup_prefix_rules.valid_top_level_regex);
const syntax = /^[A-Za-z]{2}_[0-9]{2}(?:_[0-9]{2})*$/u;

export function eirScope(component: BimComponent, properties: PropertyGroups | null) {
  const sourceClass = properties?.IFC?.IfcType;
  const types = typeof sourceClass === 'string' && /^Ifc[a-z]+$/iu.test(sourceClass)
    ? [sourceClass] : [component.category, component.categoryCode ?? ''];
  for (const type of types) {
    const name = type.trim().toLowerCase().replace(/(?:standardcase|elementedcase)$/u, '');
    const mapped = Object.hasOwn(categoryMap, name) ? categoryMap[name] : name;
    const rule = eirMap.get(mapped!.toLowerCase());
    if (rule) return rule;
  }
}

export function deliveryFileChecks(fileName: string): DeliveryCheck[] {
  const fields = fileName.replace(/\.(?:zip|ifc)$/iu,'').split(naming.container_naming.separator);
  if (fields.length !== 7) return [{field:'文件名段数', actual:fields.length, expected:'7 段，按 项目-创建方-体量-楼层-类型-角色-编号 排列',
    suggestion:'按项目批准的代码表调整容器文件名，再重新审核。', severity:'ERROR'}];
  return naming.container_naming.fields.map(spec => {
    const value = fields[spec.position-1]!;
    const codes = 'valid_values' in spec && spec.valid_values ? Object.keys(spec.valid_values) : [];
    const known = codes.includes(value);
    // The original template explicitly lists M2 and M3, although its Type pattern accepts only letters.
    const matchesFormat = known || new RegExp(spec.regex).test(value);
    return {field:spec.name,actual:value,expected:codes.length ? codes.join('、') : spec.regex+'（如 '+spec.example+'）',
      suggestion:'核对文件名第 '+spec.position+' 段（'+spec.description+'）与项目代码表。',
      severity:!matchesFormat ? 'ERROR' : codes.length && !known ? 'WARNING' : undefined};
  });
}

function isUniclassField(name: string) {
  return /^uniclass(?:[\s_-]*2015)?(?:[\s_-]+(?:pr|ss|en|ac|sl|ef|pm|zz|fi|ro))?(?:[\s_-]*(?:code|number|编号|编码|分类码))?$/iu.test(name.trim());
}
export function deliveryClassificationChecks(groups: PropertyGroups): DeliveryCheck[] {
  const values: {field:string;value:unknown}[] = [];
  for (const [group, fields] of Object.entries(groups)) {
    for (const [key, raw] of Object.entries(fields)) {
      if (!isUniclassField(key) && !(isUniclassField(group) && /^(?:code|number|编号|编码|分类码)$/iu.test(key))) continue;
      if (Array.isArray(raw) && raw.length) raw.forEach((value,i) => values.push({field:group+'.'+key+'['+(i+1)+']',value}));
      else values.push({field:group+'.'+key,value:raw});
    }
  }
  if (!values.length) values.push({field:'Classification.Uniclass 2015',value:undefined});
  return values.map(({field,value}) => {
    const code = typeof value === 'string' ? value.trim() : '';
    const valid = syntax.test(code) && prefix.test(code);
    return {field,actual:value, expected:'Uniclass 2015 分类编码，例如 Pr_20；使用项目确认的适用编码',
      suggestion:valid ? '该编码未收录于内置精简字典，请对照项目使用的分类表确认。' : '在源模型中填写适用的 Uniclass 编码，并明确分类体系。',
      severity:!valid ? 'ERROR' : !knownCodes.has(code) ? 'WARNING' : undefined};
  });
}

export function deliveryPropertyChecks(rule: typeof deliveryTemplate[number], groups: PropertyGroups): DeliveryCheck[] {
  return rule.required_properties.map(({pset, property, description}) => {
    const value = groups[pset]?.[property];
    const absent = value === undefined || value === null;
    const blank = typeof value === 'string' && !value.trim() || Array.isArray(value) && !value.length;
    return {field:pset+'.'+property,actual:value,expected:description,
      suggestion:'按项目交付要求填写 '+pset+'.'+property+' 并重新导出模型。',
      severity:absent ? 'ERROR' : blank ? 'WARNING' : undefined};
  });
}
