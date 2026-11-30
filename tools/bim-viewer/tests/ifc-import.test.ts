import assert from 'node:assert/strict';
import test from 'node:test';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { Box3, Matrix4, Vector3 } from 'three';
import { parseIfc } from '../src/import/ifc.ts';
import type { BimModel } from '../src/model.ts';
import { buildModelQaDocument } from '../src/project-qa-model.ts';
import { defaultReviewOptions, reviewModel, reviewPdfData } from '../src/review.ts';

const fixture = readFileSync(new URL('./fixtures/ifc-small-mm.ifc', import.meta.url), 'utf8');
const wasmPath = fileURLToPath(new URL('.', import.meta.resolve('web-ifc')));

test('delivery audit follows IFC classification relationships and EIR Psets in a real IFC file', async () => {
  const model = await parseIfc(new TextEncoder().encode(fixture),'PRJ-ORG-ZZ-01-M3-A-0001.ifc',{wasmPath,metadataOnly:true});
  const report = reviewModel(model,{...defaultReviewOptions(),checkNames:false,delivery:true});
  assert.equal(report.totalComponents,4);
  assert.equal(report.rules.find(r=>r.category==='EIR')!.checked,18);
  assert.ok(!report.issues.some(i=>i.componentIds[0]==='30' && i.field==='Pset_WallCommon.FireRating'));
  assert.ok(report.issues.some(i=>i.componentIds[0]==='35' && i.field==='Pset_WallCommon.FireRating'));
  assert.ok(report.issues.some(i=>i.componentIds[0]==='34' && i.category==='UNICLASS' && i.severity==='ERROR'));
  assert.ok(!report.issues.some(i=>i.componentIds[0]==='30' && i.category==='UNICLASS' && i.severity==='ERROR'));
  assert.ok(reviewPdfData(report).issues.some(i=>i.elementId.includes(String(model.components.find(c=>c.id==='30')!.properties.IFC!.GlobalId))));
});

test('model Q&A retains real named instance IFC net and gross areas, confirmed units, and an independent volume', async () => {
  const input = fixture.replace('#47=IFCELEMENTQUANTITY', "#145=IFCQUANTITYAREA('NetSideArea',$,$,5.,$);\n#146=IFCQUANTITYAREA('GrossSideArea',$,$,8.,$);\n#47=IFCELEMENTQUANTITY")
    .replace('(#45,#46)', '(#45,#46,#145,#146)');
  const model = await parseIfc(new TextEncoder().encode(input), 'QTO.ifc', { wasmPath });
  const source = (await buildModelQaDocument(model)).passages.find(p => p.fact?.category === 'IfcWall' && p.fact.level === null)!;
  assert.equal(source.fact!.metrics.area.value, null);
  assert.equal(source.fact!.source, 'ifc');
  assert.equal(source.fact!.identifiedObjects, 3);
  assert.deepEqual(source.fact!.ifcQuantities!.map(m => [m.name,m.unit,m.value]), [
    ['Length','m',2], ['NetVolume','m3',1.8], ['NetSideArea','m2',5], ['GrossSideArea','m2',8],
  ]);
  assert.equal(source.fact!.ifcQuantities!.find(item => item.name === 'NetSideArea')!.missing, 2);
  assert.match(source.text, /Qto_WallBaseQuantities.NetSideArea.*5 m²/);
});
const encode = (value: string) => new TextEncoder().encode(value);
const load = (source = fixture) => parseIfc(encode(source), 'synthetic.ifc', { wasmPath });
function bounds(model: BimModel, id = '30'): Box3 {
  const component = model.components.find(c => c.id === id)!;
  const box = new Box3();
  for (const nodeID of component.nodeIds) {
    const node = model.nodes[nodeID]!, geometry = model.geometries[node.geometryId]!;
    const matrix = new Matrix4().fromArray(component.matrix).multiply(new Matrix4().fromArray(node.matrix));
    for (let i = 0; i < geometry.positions.length; i += 3)
      box.expandByPoint(new Vector3(geometry.positions[i]!, geometry.positions[i + 1]!, geometry.positions[i + 2]!).applyMatrix4(matrix));
  }
  return box;
}
function near(actual: number, expected: number, tolerance = 1e-6) {
  assert.ok(Math.abs(actual - expected) <= tolerance, `${actual} differs from ${expected}`);
}

test('IFC4: actual WASM import restores millimetres, Z-up and source translation without double scaling', async () => {
  const progress: number[] = [];
  const model = await parseIfc(encode(fixture), 'synthetic.ifc', { wasmPath, onProgress: p => progress.push(p.progress) });
  const box = bounds(model), size = box.getSize(new Vector3());
  assert.equal(model.units?.length, 'm');
  near(size.x, 2); near(size.y, .3); near(size.z, 3);
  near(box.min.x, 999); near(box.min.y, 1999.85); near(box.min.z, 3);
  near(box.max.z, 6);
  const second = bounds(model, '34'); near(second.min.x - box.min.x, 4);
  assert.equal(model.stats.components, 4);
  assert.equal(model.stats.geometries, 1, 'the repeated source solid must be shared');
  assert.equal(model.stats.nodes, 2);
  assert.equal(model.nodes['30:0']!.matrix.buffer, model.nodes['34:0']!.matrix.buffer, 'placements share bounded transferable pages');
  assert.equal(model.components[0]!.matrix.buffer, model.components[1]!.matrix.buffer);
  assert.equal(model.stats.triangles, 12, 'shared geometry triangle counts follow the BV model contract');
  assert.equal(model.metadata?.['ifc-import.json']?.placedTriangles, 24);
  assert.equal(model.source?.metresPerSourceUnit, .001);
  assert.equal(progress.at(-1), 1);
  assert.ok(progress.every((v, i) => !i || v >= progress[i - 1]!));
});

test('identity, Pset, inherited type, classifications and raw Qto retain distinct source meaning', async () => {
  const model = await load(), wall = model.components.find(c => c.id === '30')!;
  assert.equal(wall.category, 'IfcWall');
  assert.equal(wall.properties.IFC!.GlobalId, '0000000000000000000003');
  assert.equal(wall.properties.IFC!.ExpressId, 30);
  assert.deepEqual({ ...wall.properties.Pset_WallCommon }, { FireRating: '60min', LoadBearing: true, ZeroValue: 0 });
  assert.equal(wall.type, '200 mm test wall');
  assert.equal(wall.typeProperties.Pset_TypeTest!.Reference, 'Type-A');
  assert.equal(wall.properties.Classification!.Uniclass2015, 'Ss_25_10_30');
  assert.equal(wall.typeProperties.Classification!.OmniClass, '23-13 13 13');
  assert.equal(wall.properties.Classification!.OmniClass, undefined);
  assert.equal(wall.properties.Qto_WallBaseQuantities!.Length, 2000);
  assert.equal(wall.properties.Qto_WallBaseQuantities!.NetVolume, 1.8);
  assert.equal(wall.properties['IFC source units']!['Qto_WallBaseQuantities.Length'], 'MILLI METRE');
  assert.equal(wall.properties['IFC source units']!['Qto_WallBaseQuantities.NetVolume'], 'CUBIC_METRE');
  assert.equal(wall.quantitySnapshot, undefined);
  assert.deepEqual(wall.levelNames, ['Level 1']);
  assert.equal(model.levels[0]!.elevation, 3);
  assert.ok(model.levels[0]!.componentIds.includes('35'));
  const withoutGeometry = model.components.find(c => c.id === '35')!;
  assert.equal(withoutGeometry.name, 'Wall without geometry');
  assert.deepEqual(withoutGeometry.nodeIds, []);
});

test('large placements retain original metre coordinates after web-ifc origin coordination', async () => {
  const model = await load(fixture.replace('1000000.', '1000000000.').replace('1004000.', '1000004000.'));
  const box = bounds(model); near(box.min.x, 999999); near(box.max.x, 1000001);
  assert.ok(model.metadata?.['ifc-import.json']?.coordinationMatrix);
});

test('metre source is not scaled as millimetres', async () => {
  const model = await load(fixture.replace('.LENGTHUNIT.,.MILLI.,.METRE.', '.LENGTHUNIT.,$,.METRE.'));
  const box = bounds(model); near(box.getSize(new Vector3()).x, 2000); near(box.min.z, 3000);
  assert.equal(model.source?.metresPerSourceUnit, 1);
});

test('a declared conversion-based foot unit is validated and geometry still resolves to metres', async () => {
  const source = fixture.replace('#6=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);',
    "#6=IFCCONVERSIONBASEDUNIT(#80,.LENGTHUNIT.,'FOOT',#81);\n"
    + '#80=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);\n'
    + '#81=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(0.3048),#82);\n'
    + '#82=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);');
  const model = await load(source), box = bounds(model);
  near(box.getSize(new Vector3()).x, 609.6); near(box.min.z, 914.4);
  assert.equal(model.source?.metresPerSourceUnit, .3048);
});

test('IFC2X3 common wall, property, quantity and classification import with its own attribute layouts', async () => {
  const source = fixture.replace("FILE_SCHEMA(('IFC4'))", "FILE_SCHEMA(('IFC2X3'))")
    .replaceAll(",.NOTDEFINED.);", ');')
    .replace("#45=IFCQUANTITYLENGTH('Length',$,$,2000.,$);", "#45=IFCQUANTITYLENGTH('Length',$,$,2000.);")
    .replace("#46=IFCQUANTITYVOLUME('NetVolume',$,$,1.8,$);", "#46=IFCQUANTITYVOLUME('NetVolume',$,$,1.8);")
    .replace("'Uniclass2015',$,$,$);", "'Uniclass2015');")
    .replace("'OmniClass',$,$,$);", "'OmniClass');")
    .replace("#60,$,$);", '#60);').replace("#63,$,$);", '#63);');
  const model = await load(source), wall = model.components.find(c => c.id === '30')!;
  assert.equal(model.source?.schema, 'IFC2X3');
  near(bounds(model).getSize(new Vector3()).z, 3);
  assert.equal(wall.properties.Pset_WallCommon!.FireRating, '60min');
  assert.equal(wall.properties.Classification!.Uniclass2015, 'Ss_25_10_30');
  assert.equal(wall.typeProperties.Classification!.OmniClass, '23-13 13 13');
});

test('semantic-only IFC retains products and reports that geometry was not generated', async () => {
  const source = fixture.replace('#23,#29,', '#23,$,').replace('#33,#29,', '#33,$,');
  const model = await load(source);
  assert.equal(model.stats.nodes, 0);
  assert.equal(model.components.length, 4);
  assert.equal(model.components.find(c => c.id === '30')!.properties.Pset_WallCommon!.FireRating, '60min');
  assert.ok(model.warnings.some(value => value.includes('没有已生成的几何')));
});

test('unsupported schema, truncated STEP and missing length units fail explicitly', async () => {
  await assert.rejects(load(fixture.replace("'IFC4'", "'IFC4X3_ADD2'")), /仅支持 IFC2X3 和 IFC4/);
  await assert.rejects(load(fixture.replace('END-ISO-10303-21;', '')), /结束标记缺失/);
  await assert.rejects(load(fixture.replace('.LENGTHUNIT.', '.AREAUNIT.')), /长度单位缺失或不唯一/);
});

test('budgets reject the entire import and a later import remains usable', async () => {
  await assert.rejects(parseIfc(encode(fixture), 'small.ifc', { wasmPath, limits: { products: 2 } }), /构件数量超过/);
  await assert.rejects(parseIfc(encode(fixture), 'small.ifc', { wasmPath, limits: { triangles: 1 } }), /三角面超过/);
  await assert.rejects(parseIfc(encode(fixture), 'small.ifc', { wasmPath, limits: { propertyValues: 10 } }), /属性数据超过/);
  const model = await load(); assert.equal(model.stats.nodes, 2);
});

test('conflicting property sets fail rather than silently overwriting audit evidence', async () => {
  const extra = "#90=IFCPROPERTYSINGLEVALUE('FireRating',$,IFCLABEL('120min'),$);\n"
    + "#91=IFCPROPERTYSET('0000000000000000000091',#5,'Pset_WallCommon',$,(#90));\n"
    + "#92=IFCRELDEFINESBYPROPERTIES('0000000000000000000092',#5,$,$,(#30),#91);\n";
  await assert.rejects(load(fixture.replace('ENDSEC;\nEND-ISO', `${extra}ENDSEC;\nEND-ISO`)), /同名属性.*不同值/);
});
