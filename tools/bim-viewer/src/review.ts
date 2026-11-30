// Copyright 2026 BRIGHT VISION. Licensed under Apache-2.0; see ../LICENSE.
// Model information checks. These are project-selected rules, not certification.
import type { BimComponent, BimModel, PropertyGroups } from './model.ts';
import { deliveryClassificationChecks, deliveryFileChecks, deliveryPropertyChecks, deliveryTemplate, eirScope, type DeliveryCheck } from './delivery-review.ts';

export type ReviewCategory = 'NAME' | 'CLASSIFICATION' | 'PROPERTY' | 'FILE' | 'UNICLASS' | 'EIR';
export interface RequiredPropertyRule {
  /** Exact category names, or an explicit '*' for every component. */
  categories: string[];
  group: string;
  property: string;
}
export interface ReviewOptions {
  delivery?: boolean;
  checkNames: boolean;
  checkClassification: boolean;
  classificationCategories: string[];
  requiredProperties: RequiredPropertyRule[];
  checkUkFileName: boolean;
}
export interface ReviewIssue {
  id: string;
  ruleId: string;
  category: ReviewCategory;
  componentIds: string[];
  componentName: string;
  componentCategory: string;
  field: string;
  actual: string;
  expected: string;
  suggestion: string;
  severity?: 'ERROR' | 'WARNING';
  globalId?: string;
}
export interface ReviewRuleResult {
  id: string;
  category: ReviewCategory;
  label: string;
  scope: string;
  enabled: boolean;
  applicable: number;
  checked: number;
  passed: number;
  failed: number;
  notChecked: number;
  status: 'disabled' | 'not-applicable' | 'complete' | 'partial';
  note: string;
}
export interface ReviewReport {
  schema: 'bright-vision-review/1';
  modelName: string;
  checkedAt: string;
  totalComponents: number;
  options: ReviewOptions;
  scopeNote: string;
  rules: ReviewRuleResult[];
  issues: ReviewIssue[];
  score?: number;
}

export const REVIEW_SCOPE_NOTE = '仅检查本次打开模型中的构件记录及已启用规则；不代表完整源文档、完整 Uniclass 校验、工程规范认证或几何碰撞审查。实例属性覆盖类型属性，类型属性覆盖族属性；空实例值也保留，不用继承值掩盖。建议由确定性规则生成，未调用 AI。';
export const REVIEW_CATEGORY_LABELS: Record<ReviewCategory, string> = {
  NAME: '构件命名', CLASSIFICATION: '分类存在性', PROPERTY: '必填属性', FILE: '文件命名', UNICLASS:'Uniclass 分类', EIR:'EIR 交付属性',
};

export function defaultReviewOptions(): ReviewOptions {
  return { checkNames: true, checkClassification: false, classificationCategories: ['*'], requiredProperties: [], checkUkFileName: false };
}

/** Zero and false are valid supplied values. No coercion to a truth value. */
export function isReviewValueEmpty(value: unknown): boolean {
  return value === undefined || value === null || (typeof value === 'string' && value.trim() === '')
    || (Array.isArray(value) && value.length === 0);
}

/** New dictionaries prevent mutation and preserve shared/lazy source property records. */
export function mergeComponentProperties(component: BimComponent): PropertyGroups {
  const merged: PropertyGroups = Object.create(null);
  for (const layer of [component.familyProperties, component.typeProperties, component.properties]) {
    for (const [group, values] of Object.entries(layer)) {
      if (!Object.hasOwn(merged, group)) merged[group] = Object.create(null) as Record<string, unknown>;
      for (const [key, value] of Object.entries(values)) merged[group]![key] = value;
    }
  }
  return merged;
}

export function formatReviewValue(value: unknown): string {
  if (value === undefined) return '（缺失）';
  if (value === null) return 'null';
  if (value === '') return '（空字符串）';
  if (typeof value === 'string') return value;
  try { return JSON.stringify(value) ?? String(value); } catch { return '（无法序列化）'; }
}

function categories(values: string[]): string[] {
  const result = [...new Set(values.map(value => value.trim()).filter(Boolean))].sort();
  if (!result.length) throw new Error('规则必须指定类别，或用 * 明确选择全部构件。');
  return result.includes('*') ? ['*'] : result;
}

function normalizeOptions(options: ReviewOptions): ReviewOptions {
  if (options.requiredProperties.length > 100) throw new Error('一次最多配置 100 条必填属性规则。');
  const rules = new Map<string, RequiredPropertyRule>();
  for (const input of options.requiredProperties) {
    const rule = { categories: categories(input.categories), group: input.group.trim(), property: input.property.trim() };
    if (!rule.group || !rule.property || rule.group.length > 512 || rule.property.length > 512)
      throw new Error('必填属性规则需要有效的属性组与属性名称（各不超过 512 字）。');
    rules.set(JSON.stringify(rule), rule);
  }
  return {
    ...(options.delivery ? {delivery:true} : {}),
    checkNames: options.checkNames, checkClassification: options.checkClassification,
    classificationCategories: options.checkClassification ? categories(options.classificationCategories) : [...options.classificationCategories],
    requiredProperties: [...rules.values()], checkUkFileName: options.checkUkFileName,
  };
}

/** Editable format: category[,category] | group | property. Blank lines are ignored. */
export function parseRequiredPropertyRules(value: string): RequiredPropertyRule[] {
  if (value.length > 100_000) throw new Error('必填属性规则文本过长。');
  const result: RequiredPropertyRule[] = [];
  for (const [index, line] of value.split(/\r?\n/u).entries()) {
    if (!line.trim()) continue;
    const parts = line.split('|').map(part => part.trim());
    if (parts.length !== 3 || parts.some(part => !part)) throw new Error('第 ' + (index + 1) + ' 行应为：类别 | 属性组 | 属性名。');
    result.push({ categories: parts[0]!.split(/[,，]/u), group: parts[1]!, property: parts[2]! });
  }
  return normalizeOptions({ ...defaultReviewOptions(), requiredProperties: result }).requiredProperties;
}

function matches(category: string, selected: readonly string[]): boolean {
  return selected.includes('*') || selected.includes(category);
}

function ruleResult(id: string, category: ReviewCategory, label: string, scope: string, enabled: boolean, note = ''): ReviewRuleResult {
  return { id, category, label, scope, enabled, applicable: 0, checked: 0, passed: 0, failed: 0,
    notChecked: 0, status: enabled ? 'not-applicable' : 'disabled', note };
}

function check(report: ReviewReport, rule: ReviewRuleResult, component: BimComponent | null,
  field: string, actual: unknown, valid: boolean, expected: string, suggestion: string, severity?: 'ERROR' | 'WARNING', globalId?: string): void {
  rule.applicable++; rule.checked++;
  if (valid) { rule.passed++; return; }
  rule.failed++;
  report.issues.push({
    id: 'review:' + JSON.stringify([rule.id, component?.id ?? null, field]), ruleId: rule.id, category: rule.category,
    componentIds: component ? [component.id] : [], componentName: component?.name ?? report.modelName,
    componentCategory: component?.category ?? '文件', field, actual: formatReviewValue(actual), expected, suggestion,
    ...(severity ? {severity} : {}), ...(globalId ? {globalId} : {}),
  });
}

function skip(rule: ReviewRuleResult): void {
  rule.applicable++; rule.notChecked++;
  const message = '部分构件属性读取失败，已计入未检查。';
  if (!rule.note.includes(message)) rule.note += (rule.note ? ' ' : '') + message;
}

function recordChecks(report: ReviewReport, rule: ReviewRuleResult, component: BimComponent | null, checks: DeliveryCheck[], sourceId?: unknown): void {
  for (const item of checks) check(report, rule, component, item.field, item.actual, !item.severity, item.expected, item.suggestion, item.severity,
    typeof sourceId === 'string' ? sourceId : undefined);
}

/** Iteration shares one implementation between the synchronous tests and yielding UI. */
function* reviewSteps(model: BimModel, requested: ReviewOptions, checkedAt: string): Generator<void, ReviewReport> {
  const options = normalizeOptions(requested);
  const names = ruleResult('component-name', 'NAME', '构件名称非空且不含控制字符', '全部构件记录', options.checkNames);
  const classification = ruleResult('classification-presence', 'CLASSIFICATION', 'Classification 属性组中存在分类值',
    options.classificationCategories.join('、'), options.checkClassification,
    '只检查 Classification 组中的非空值；不判断分类体系或编码正确性，未映射到该组的数据需使用自定义属性规则。');
  const required = options.requiredProperties.map(rule => ruleResult('required:' + JSON.stringify([rule.categories, rule.group, rule.property]),
    'PROPERTY', rule.group + '.' + rule.property, rule.categories.join('、'), true));
  const fileRule = ruleResult('uk-seven-field-name', 'FILE', 'UK 七段文件名结构', '模型文件名（1 项）', options.checkUkFileName,
    '可选项目约定：仅检查七段、非空、大写字母/数字和末段编号，不验证项目代码字典或完整 ISO 19650 要求。');
  const report: ReviewReport = {
    schema: 'bright-vision-review/1', modelName: model.name, checkedAt, totalComponents: model.components.length,
    options, scopeNote: REVIEW_SCOPE_NOTE, rules: [names, classification, ...required, fileRule], issues: [],
  };
  const deliveryFile = ruleResult('delivery-file', 'FILE', '交付文件命名', '文件名 · UK 七段项目约定', true);
  const uniclass = ruleResult('delivery-uniclass', 'UNICLASS', 'Uniclass 2015 编码', '全部构件记录中的明确 Uniclass 字段', true,
    '检查缺项、编码格式和内置精简字典；字典未收录的编码提示人工核对。');
  const eir = ruleResult('delivery-eir', 'EIR', 'EIR 交付属性', deliveryTemplate.map(rule => rule.ifc_class).join('、'), true,
    '使用内置 UK 交付模板检查属性组与字段；只统计已匹配模板的 IFC 类及对应 BV 类别。');
  let outsideEir = 0;
  if (options.delivery) {
    report.rules = [deliveryFile, uniclass, eir, ...report.rules.filter(rule => rule.enabled)];
    report.scopeNote = '按内置 UK 交付模板核对文件名、Uniclass 2015 编码和 EIR 属性。评分从 100 分起，每项错误扣 10 分、每项警告扣 1 分，最低为 0。'
      +'结果仅代表此模型和模板的已检查范围。项目可切换自定义规则；分类参考字典为精简版。';
    recordChecks(report, deliveryFile, null, deliveryFileChecks(model.name));
  }
  for (const component of model.components) {
    if (names.enabled) {
      try {
        const identity = component.properties.IFC;
        const isIfc = model.source?.format === 'IFC' || !!identity && Object.hasOwn(identity, 'IfcType');
        // The IFC adapter supplies a fallback display label for unnamed products.
        // A display label or a type's Name must never conceal a missing instance Name.
        const sourceName = isIfc ? identity?.Name : component.name;
        check(report, names, component, isIfc ? 'IFC.Name' : 'Name', sourceName,
          typeof sourceName === 'string' && !isReviewValueEmpty(sourceName) && !/[\u0000-\u001f\u007f]/u.test(sourceName),
          '源模型构件名称非空，且不含换行或其他控制字符；显示用名称不能替代源名称',
          '在源模型中填写构件名称并移除控制字符，然后重新导出检查。');
      } catch { skip(names); }
    }
    const checkClass = classification.enabled && matches(component.category, options.classificationCategories);
    const propertyIndices = options.requiredProperties.flatMap((rule, index) => matches(component.category, rule.categories) ? [index] : []);
    if (options.delivery || checkClass || propertyIndices.length) {
      let properties: PropertyGroups | null = null;
      try { properties = mergeComponentProperties(component); } catch { /* Failed lazy data is not a passed check. */ }
      if (options.delivery) {
        if (properties) recordChecks(report, uniclass, component, deliveryClassificationChecks(properties), properties.IFC?.GlobalId);
        else skip(uniclass);
        const template = eirScope(component, properties);
        if (template && properties) recordChecks(report, eir, component, deliveryPropertyChecks(template, properties), properties.IFC?.GlobalId);
        else if (template) for (const _property of template.required_properties) skip(eir);
        else if (!properties) skip(eir);
        else outsideEir++;
      }
      if (checkClass) {
        if (!properties) skip(classification);
        else {
          const group = properties.Classification;
          check(report, classification, component, 'Classification', group,
            !!group && Object.values(group).some(value => !isReviewValueEmpty(value)),
            'Classification 属性组中至少有一个非空分类值', '按项目约定填写分类体系和编码，并确认导入后映射到 Classification 属性组。');
        }
      }
      for (const index of propertyIndices) {
        const rule = options.requiredProperties[index]!;
        const result = required[index]!;
        if (!properties) { skip(result); continue; }
        const value = Object.hasOwn(properties, rule.group) && Object.hasOwn(properties[rule.group]!, rule.property)
          ? properties[rule.group]![rule.property] : undefined;
        check(report, result, component, rule.group + '.' + rule.property, value, !isReviewValueEmpty(value),
          '按已选项目规则提供非空属性值（0 和 false 均为有效值）',
          '核对项目要求，在源模型中补全 ' + rule.group + '.' + rule.property + '；不要用猜测值替代实际设计信息。');
      }
    }
    yield;
  }
  if (fileRule.enabled) {
    const name = model.name.replace(/\.[^.]+$/u, '');
    const fields = name.split('-');
    const valid = fields.length === 7 && fields.slice(0, 6).every(field => /^[A-Z0-9]+$/u.test(field)) && /^\d+$/u.test(fields[6]!);
    check(report, fileRule, null, 'FileName', model.name, valid,
      '项目-发起者-分卷-楼层-类型-角色-编号；前六段大写字母/数字，末段数字',
      '按项目批准的代码表调整文件名，例如 PRJ-ORG-ZZ-01-M3-A-0001.ifc；示例不代表适用于本项目。');
  }
  if (options.delivery && outsideEir) eir.note += ' 有 '+outsideEir+' 条构件记录的类别未匹配该模板。';
  for (const rule of report.rules) rule.status = !rule.enabled ? 'disabled' : !rule.applicable ? 'not-applicable' : rule.notChecked ? 'partial' : 'complete';
  if (options.delivery && eir.checked > 0 && !report.rules.some(rule => rule.notChecked)) {
    report.score = Math.max(0, 100 - report.issues.reduce((deduction, issue) => deduction + (issue.severity === 'WARNING' ? 1 : 10), 0));
  }
  return report;
}

export function reviewModel(model: BimModel, options = defaultReviewOptions(), checkedAt = new Date().toISOString()): ReviewReport {
  const steps = reviewSteps(model, options, checkedAt);
  for (;;) { const next = steps.next(); if (next.done) return next.value; }
}

export async function reviewModelAsync(model: BimModel, options: ReviewOptions,
  cancelled: () => boolean = () => false, onProgress?: (checked: number, total: number) => void): Promise<ReviewReport> {
  const steps = reviewSteps(model, options, new Date().toISOString());
  let count = 0, started = performance.now();
  for (;;) {
    if (cancelled()) throw new Error('模型审核已取消。');
    const next = steps.next();
    if (next.done) { onProgress?.(count, model.components.length); return next.value; }
    count++;
    if (performance.now() - started >= 12) {
      onProgress?.(count, model.components.length);
      await new Promise(resolve => setTimeout(resolve, 0));
      started = performance.now();
    }
  }
}

/** Prefix spreadsheet expressions even after whitespace, and quote every field. */
export function reviewCsvCell(value: string | number): string {
  let text = String(value);
  if (/^[\s\u0000-\u001f\u007f\uFEFF]*[=+\-@]/u.test(text) || /^[\t\r\n]/u.test(text)) text = "'" + text;
  return '"' + text.replaceAll('"', '""') + '"';
}

export function reviewCsv(report: ReviewReport): string {
  const rows: (string | number)[][] = [
    ['模型审核报告', report.modelName], ['检查时间', report.checkedAt], ['范围', report.scopeNote], ['构件记录数', report.totalComponents],
    [], ['规则', '范围', '状态', '适用', '已检查', '通过', '失败', '未检查', '说明'],
    ...report.rules.map(rule => [rule.label, rule.scope, reviewRuleStatus(rule), rule.applicable, rule.checked, rule.passed, rule.failed, rule.notChecked, rule.note]),
    [], ['问题 ID', '规则 ID', '类别', '构件 ID', '构件名称', '构件类别', '字段', '实测值', '期望', '修正建议', '严重程度', 'IFC GlobalId'],
    ...report.issues.map(issue => [issue.id, issue.ruleId, REVIEW_CATEGORY_LABELS[issue.category], issue.componentIds.join('\n'),
      issue.componentName, issue.componentCategory, issue.field, issue.actual, issue.expected, issue.suggestion, issue.severity ?? 'ERROR', issue.globalId ?? '']),
  ];
  return '\uFEFF' + rows.map(row => row.map(reviewCsvCell).join(',')).join('\r\n');
}

export function reviewJson(report: ReviewReport): string { return JSON.stringify(report, null, 2); }

export function reviewPdfData(report: ReviewReport) {
  return {modelName:report.modelName, checkedAt:report.checkedAt, totalElements:report.totalComponents, score:report.score, scope:report.scopeNote,
    rules:report.rules.map(rule => ({label:rule.label,scope:rule.scope,checked:rule.checked,passed:rule.passed,failed:rule.failed,
      skipped:rule.notChecked,note:reviewRuleStatus(rule)+(rule.note ? '。'+rule.note : '')})),
    issues:report.issues.map(issue => ({category:REVIEW_CATEGORY_LABELS[issue.category],severity:issue.severity ?? 'ERROR',
      elementId:[issue.componentIds.join('、'),issue.globalId].filter(Boolean).join(' / '),elementName:issue.componentName,field:issue.field,actual:issue.actual,expected:issue.expected,
      suggestion:issue.suggestion}))};
}

export function reviewRuleStatus(rule: ReviewRuleResult): string {
  return { disabled: '未启用', 'not-applicable': '无适用对象', complete: '已完成', partial: '部分未检查' }[rule.status];
}
