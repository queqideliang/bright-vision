import assert from 'node:assert/strict';
import test from 'node:test';
import type { BimComponent, BimModel } from '../src/model.ts';
import {
  defaultReviewOptions, isReviewValueEmpty, mergeComponentProperties, parseRequiredPropertyRules,
  reviewCsv, reviewCsvCell, reviewJson, reviewModel, reviewModelAsync, reviewPdfData,
} from '../src/review.ts';

function component(id: string, fields: Partial<BimComponent> = {}): BimComponent {
  return { id, name: '墙 ' + id, category: 'IfcWall', family: '', type: '', matrix: new Float64Array(16),
    nodeIds: [], levelNames: [], properties: {}, typeProperties: {}, familyProperties: {}, ...fields };
}
function model(components: BimComponent[], name = '审查模型.ifc'): BimModel {
  return { name, components, geometries: {}, nodes: {}, materials: {}, textures: {}, levels: [], warnings: [],
    stats: { components: components.length, geometries: 0, triangles: 0, nodes: 0 } };
}
function required(text: string) { return { ...defaultReviewOptions(), requiredProperties: parseRequiredPropertyRules(text) }; }

const delivery = { ...defaultReviewOptions(), checkNames:false, delivery:true };

test('delivery uses first-party review data, the EIR class template and the original naming and Uniclass datasets', () => {
  const fields = {FireRating:'EI60',LoadBearing:false,IsExternal:false,ThermalTransmittance:0,AcousticRating:'35 dB',Reference:'类型-甲'};
  const wall = component('墙-17', {category:'墙', typeProperties:{Pset_WallCommon:fields}, properties:{标识:{'Uniclass 2015 Code':'Pr_20_31'}}});
  const source = model([wall],'PRJ-ORG-ZZ-01-M3-A-0001.zip');
  const good = reviewModel(source,delivery);
  assert.deepEqual(good.rules.map(r=>[r.category,r.checked,r.passed,r.notChecked]),[['FILE',7,7,0],['UNICLASS',1,1,0],['EIR',6,6,0]]);
  assert.equal(good.score,100); assert.equal(good.issues.length,0);
  wall.properties = {Classification:{OmniClass:'Pr_20_31'},Pset_WallCommon:{FireRating:'   '}};
  const issues = reviewModel(source,delivery);
  assert.deepEqual(issues.issues.map(i=>[i.category,i.severity,i.componentIds[0]]),[['UNICLASS','ERROR','墙-17'],['EIR','WARNING','墙-17']]);
  assert.equal(issues.score,89);
  const pdf = reviewPdfData(issues);
  assert.equal(pdf.issues[1]!.field,'Pset_WallCommon.FireRating'); assert.equal(pdf.issues[1]!.elementName,'墙 墙-17');
  wall.properties = {Classification:{Uniclass2015:['Pr_99_99','invalid']}};
  const codes = reviewModel(source,delivery).issues.filter(i=>i.category==='UNICLASS');
  assert.deepEqual(codes.map(i=>i.severity),['WARNING','ERROR']);
  assert.notEqual(codes[0]!.id,codes[1]!.id);
});

test('delivery shows uncovered categories and omits a score when source data cannot be checked', () => {
  const item = component('17',{category:'IfcUnknown'});
  let report = reviewModel(model([item]),delivery);
  assert.equal(report.rules[2]!.status,'not-applicable'); assert.equal(report.score,undefined);
  const broken = component('9',{category:'IfcWallStandardCase'});
  Object.defineProperty(broken,'typeProperties',{get(){throw new Error('unreadable')}});
  report = reviewModel(model([broken]),delivery);
  assert.equal(report.rules[1]!.notChecked,1); assert.equal(report.rules[2]!.notChecked,6);
  assert.equal(report.score,undefined);
});

test('zero and false are populated values; blank strings and absent properties fail', () => {
  assert.equal(isReviewValueEmpty(0), false); assert.equal(isReviewValueEmpty(false), false);
  const options = required('IfcWall | Pset_WallCommon | LoadBearing\nIfcWall | Dimensions | Height\nIfcWall | Pset_WallCommon | FireRating');
  const report = reviewModel(model([component('42', { properties: { Pset_WallCommon: { LoadBearing: false, FireRating: '  ' }, Dimensions: { Height: 0 } } })]), options);
  assert.equal(report.issues.length, 1);
  assert.equal(report.issues[0]!.field, 'Pset_WallCommon.FireRating');
  assert.deepEqual(report.issues[0]!.componentIds, ['42']);
  assert.equal(report.rules.find(rule => rule.label === 'Dimensions.Height')!.passed, 1);
});

test('properties inherit family then type then instance without changing sources or hiding empty overrides', () => {
  const item = component('17', { familyProperties: { Pset_WallCommon: { FireRating: 'FAMILY', Reference: 'F1' } },
    typeProperties: { Pset_WallCommon: { FireRating: 'TYPE', LoadBearing: false } },
    properties: { Pset_WallCommon: { FireRating: '' } } });
  const merged = mergeComponentProperties(item);
  assert.equal(merged.Pset_WallCommon!.Reference, 'F1');
  assert.equal(merged.Pset_WallCommon!.LoadBearing, false);
  assert.equal(merged.Pset_WallCommon!.FireRating, '');
  merged.Pset_WallCommon!.Reference = 'changed';
  assert.equal(item.familyProperties.Pset_WallCommon!.Reference, 'F1');
  const report = reviewModel(model([item]), required('IfcWall | Pset_WallCommon | FireRating\nIfcWall | Pset_WallCommon | LoadBearing'));
  assert.equal(report.issues.length, 1); assert.equal(report.issues[0]!.actual, '（空字符串）');
});

test('a missing field emits stable evidence and correct component ID', () => {
  const source = model([component('128')]); const options = required('IfcWall | Pset_WallCommon | FireRating');
  const first = reviewModel(source, options, '2026-01-01');
  const second = reviewModel(source, options, '2026-01-02');
  assert.equal(first.issues[0]!.id, second.issues[0]!.id);
  assert.equal(first.issues[0]!.actual, '（缺失）');
  assert.equal(first.issues[0]!.field, 'Pset_WallCommon.FireRating');
  assert.ok(first.issues[0]!.expected); assert.ok(first.issues[0]!.suggestion);
  assert.deepEqual(first.issues[0]!.componentIds, ['128']);
  assert.equal(first.rules.find(rule => rule.category === 'PROPERTY')!.failed, 1);
});

test('explicit category scope excludes unrelated classes and no-match rules are not passes', () => {
  const report = reviewModel(model([component('1'), component('2', { category: 'IfcDoor' })]), required('IfcWall | Test | Needed\nIfcSpace | Test | Needed'));
  const propertyRules = report.rules.filter(rule => rule.category === 'PROPERTY');
  assert.equal(report.issues.length, 1); assert.deepEqual(report.issues[0]!.componentIds, ['1']);
  assert.equal(propertyRules[0]!.applicable, 1); assert.equal(propertyRules[0]!.checked, 1);
  assert.equal(propertyRules[1]!.status, 'not-applicable'); assert.equal(propertyRules[1]!.passed, 0);
});

test('classification is disabled by default and checks presence only when selected', () => {
  const source = model([component('1'), component('2', { typeProperties: { Classification: { ProjectSystem: 'PROJECT-CUSTOM-CODE' } } })]);
  assert.equal(reviewModel(source).issues.length, 0);
  const report = reviewModel(source, { ...defaultReviewOptions(), checkClassification: true });
  assert.equal(report.issues.length, 1); assert.deepEqual(report.issues[0]!.componentIds, ['1']);
  const summary = report.rules.find(rule => rule.category === 'CLASSIFICATION')!;
  assert.equal(summary.checked, 2); assert.equal(summary.passed, 1);
  assert.match(summary.note, /不判断分类体系或编码正确性/u);
});

test('component names are checked for actual emptiness and controls, without duplicate-name assumptions', () => {
  const report = reviewModel(model([component('1', { name: '' }), component('2', { name: '墙\n一' }),
    component('3', { name: '墙' }), component('4', { name: '墙' })]));
  assert.deepEqual(report.issues.map(issue => issue.componentIds[0]), ['1', '2']);
  assert.equal(report.rules[0]!.passed, 2);
});

test('IFC source Name must exist even when the adapter supplies a display name', () => {
  const source = model([
    component('1', { name: 'IfcWall #1', properties: { IFC: { IfcType: 'IfcWall' } } }),
    component('2', { name: 'IfcWall #2', properties: { IFC: { IfcType: 'IfcWall', Name: '' } } }),
    component('3', { name: 'IfcWall #3', properties: { IFC: { IfcType: 'IfcWall', Name: null } } }),
    component('4', { name: 'IfcWall #4', properties: { IFC: {} }, typeProperties: { IFC: { Name: 'Type name only' } } }),
    component('5', { name: 'Display name', properties: { IFC: { Name: '源墙名称' } } }),
  ]);
  source.source = { format: 'IFC' };
  const report = reviewModel(source);
  assert.deepEqual(report.issues.map(issue => issue.componentIds[0]), ['1', '2', '3', '4']);
  assert.ok(report.issues.every(issue => issue.field === 'IFC.Name'));
  assert.equal(report.issues[0]!.actual, '（缺失）');
  assert.equal(report.issues[1]!.actual, '（空字符串）');
  assert.equal(report.issues[2]!.actual, 'null');
  assert.equal(report.rules[0]!.passed, 1);
});

test('an IFC identity marker enables source Name validation without a model format marker', () => {
  const source = model([component('17', { name: 'IfcWall #17', properties: { IFC: { IfcType: 'IfcWall' } } })]);
  const report = reviewModel(source);
  assert.equal(report.issues.length, 1); assert.equal(report.issues[0]!.field, 'IFC.Name');
  assert.equal(report.issues[0]!.actual, '（缺失）');
  assert.equal(JSON.parse(reviewJson(report)).issues[0].id, report.issues[0]!.id);
});

test('UK filename rule is opt-in, accepts M3, rejects eight fields and never locates components', () => {
  assert.equal(reviewModel(model([component('1')], '任意名字.ifc')).issues.length, 0);
  const options = { ...defaultReviewOptions(), checkUkFileName: true };
  assert.equal(reviewModel(model([], 'PRJ-ORG-ZZ-01-M3-A-0001.ifc'), options).issues.length, 0);
  const report = reviewModel(model([component('1')], 'PRJ-ORG-ZZ-01-M3-A-0001-EXTRA.ifc'), options);
  assert.equal(report.issues.length, 1); assert.equal(report.issues[0]!.category, 'FILE');
  assert.deepEqual(report.issues[0]!.componentIds, []);
  assert.equal(report.rules.find(rule => rule.category === 'FILE')!.applicable, 1);
});

test('property access failures count as uninspected and do not block independent name checks', () => {
  const item = component('1'); Object.defineProperty(item, 'typeProperties', { get() { throw new Error('missing property record'); } });
  const report = reviewModel(model([item]), { ...required('* | Needed | Value'), checkClassification: true });
  assert.equal(report.rules[0]!.passed, 1);
  for (const rule of report.rules.filter(rule => ['CLASSIFICATION', 'PROPERTY'].includes(rule.category))) {
    assert.equal(rule.status, 'partial'); assert.equal(rule.notChecked, 1); assert.equal(rule.checked, 0); assert.equal(rule.passed, 0);
  }
  assert.equal(report.issues.length, 0);
});

test('property rules require explicit scope, deduplicate repeated rules and reject malformed lines', () => {
  assert.throws(() => parseRequiredPropertyRules('IfcWall | Property'), /第 1 行/u);
  assert.throws(() => parseRequiredPropertyRules(' | Group | Name'), /第 1 行/u);
  assert.equal(parseRequiredPropertyRules('IfcDoor,IfcWall | Group | Name\nIfcWall,IfcDoor | Group | Name').length, 1);
  assert.equal(parseRequiredPropertyRules(' \n ').length, 0);
  assert.throws(() => reviewModel(model([]), { ...defaultReviewOptions(), checkClassification: true, classificationCategories: [] }), /必须指定类别/u);
});

test('object prototype names remain inert property keys', () => {
  const properties = JSON.parse('{"__proto__":{"constructor":false},"toString":{"value":0}}');
  const item = component('1', { properties });
  const report = reviewModel(model([item]), required('* | __proto__ | constructor\n* | toString | value'));
  assert.equal(report.issues.length, 0); assert.equal(Object.getPrototypeOf(mergeComponentProperties(item)), null);
});

test('CSV neutralizes formulas after whitespace and preserves quotes, lines and Chinese data', () => {
  for (const value of ['=1+1', ' +1', '\t@SUM(A1)', '\r-1', '\uFEFF=1', '\u0000=1']) assert.ok(reviewCsvCell(value).startsWith('"\''));
  assert.equal(reviewCsvCell('墙 "一"\n二'), '"墙 ""一""\n二"');
  const report = reviewModel(model([component('1', { name: '=HYPERLINK("bad")' })], '=MODEL'), required('* | Pset | Missing'));
  const csv = reviewCsv(report);
  assert.ok(csv.startsWith('\uFEFF')); assert.ok(csv.includes('"\'=MODEL"'));
  assert.ok(csv.includes('"\'=HYPERLINK(""bad"")"'));
  assert.match(csv, /未启用/u); assert.match(csv, /修正建议/u);
});

test('CSV and JSON export all issues independently of page sizes and retain coverage', () => {
  const source = model(Array.from({ length: 135 }, (_, i) => component(String(i), { name: '' })));
  const report = reviewModel(source);
  const serialized = JSON.parse(reviewJson(report));
  assert.equal(serialized.issues.length, 135); assert.equal(serialized.rules[0].checked, 135);
  assert.equal(report.issues.every(issue => reviewCsv(report).includes(reviewCsvCell(issue.id))), true);
  assert.equal(Object.hasOwn(serialized, 'complianceScore'), false);
});

test('async audit matches synchronous results and can cancel without returning a partial report', async () => {
  const source = model([component('1')]); const options = required('* | Pset | Missing');
  const result = await reviewModelAsync(source, options);
  const sync = reviewModel(source, options, result.checkedAt);
  assert.deepEqual(result, sync);
  await assert.rejects(reviewModelAsync(source, options, () => true), /已取消/u);
});
