import assert from 'node:assert/strict';
import test from 'node:test';
import { buildModelQaDocument, type ProjectModelDocument } from '../src/project-qa-model.ts';
import { parseQuantitySnapshot, QUANTITY_DEFINITIONS, type QuantityComponent } from '../src/quantities.ts';

function record(id: string, source: string | null, levels: string[], area = 2, link = '', category = '墙'): QuantityComponent {
  const { snapshot } = source ? parseQuantitySnapshot({ schemaVersion: 1, source: 'revit-parameters',
    sourceElement: { uniqueId: source, elementId: source, documentScope: 'private-source', linkInstanceScope: link }, metrics: {
      length: { ...QUANTITY_DEFINITIONS.length, value: 1, status: 'available' },
      area: { ...QUANTITY_DEFINITIONS.area, value: area, status: 'available' },
      volume: { ...QUANTITY_DEFINITIONS.volume, value: null, status: 'unavailable' },
    } }) : {};
  return { id, category, levelNames: levels, quantitySnapshot: snapshot };
}
const fact = (doc: ProjectModelDocument, category: string | null, level: string | null) =>
  doc.passages.find(row => row.fact?.category === category && row.fact?.level === level)?.fact;

test('two storeys and repeated Revit sources retain matched record counts, whole-source totals, dimensional units and coverage', async () => {
  const components = [
    record('private-a', 'A', ['1F', '2F'], 10), record('private-b', 'A', ['1F'], 10),
    record('private-c', 'B', ['2F'], 4), record('private-d', 'B', ['2F'], 4, 'link2'),
    record('private-e', null, ['1F']), record('private-f', 'S', ['1F'], 0, '', '楼板'),
  ];
  const doc = await buildModelQaDocument({ name: 'C:\\private\\工程示例.zip', components: [...components, components[0]!] });
  const all = fact(doc, null, null)!;
  const walls = fact(doc, '墙', null)!;
  assert.equal(doc.kind, 'model');
  assert.deepEqual([all.components, all.objects, all.identifiedObjects, all.metrics.area.value], [6,5,4,18]);
  assert.deepEqual([walls.components, walls.objects, walls.identifiedObjects, walls.metrics.area.value], [5,4,3,18]);
  assert.deepEqual(walls.metrics.area, { unit:'m2', value:18, available:3, missing:1, invalid:0, unavailable:0, overflow:false });
  assert.equal(walls.metrics.length.unit, 'm');
  assert.equal(walls.metrics.volume.unit, 'm3');
  assert.equal(walls.metrics.volume.value, null);
  assert.equal(walls.metrics.volume.unavailable, 3);
  assert.deepEqual([fact(doc,'墙','1F')!.components, fact(doc,'墙','1F')!.metrics.area.value], [3,10]);
  assert.deepEqual([fact(doc,'墙','2F')!.components, fact(doc,'墙','2F')!.metrics.area.value], [3,18]);
  assert.equal(fact(doc,null,'1F')!.metrics.area.available, 2);
  assert.equal(fact(doc,'楼板','1F')!.metrics.area.value, 0);
  assert(!JSON.stringify(doc).includes('private'));
  assert.match(doc.passages[0]!.text, /各楼层结果不可相加/);
});

test('merged wall aliases are selected and then deduplicated, while source conflicts and missing metadata are explicit', async () => {
  const doc = await buildModelQaDocument({ name: 'B', components: [
    record('r1','s',['F'],2), record('r2','s',['F'],3,'','Walls'), record('r3',null,[],9,'',''),
  ] });
  const walls = fact(doc,'墙体（全部墙类）','F')!;
  assert.deepEqual([walls.components, walls.objects, walls.metrics.area.invalid, walls.metrics.area.value], [2,1,1,null]);
  assert.equal(fact(doc, '', '')!.metrics.area.missing, 1);
  await assert.rejects(buildModelQaDocument({name:'cancelled',components:[]}, {signal:AbortSignal.abort()}), {name:'AbortError'});
});
