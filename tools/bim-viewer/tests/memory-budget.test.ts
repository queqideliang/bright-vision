import assert from 'node:assert/strict';
import test from 'node:test';
import { zipSync, strToU8 } from 'fflate';
import { parseModelZip, MODEL_LIMITS } from '../src/import/parse.ts';
import { ImportMemoryBudget, MiB } from '../src/import/capacity.ts';
import { estimateRenderBudget } from '../src/import/render-budget.ts';
import { imageDimensions } from '../src/import/image-size.ts';
import { MIN_SHARED_INSTANCES, renderCellSize, renderRegionKey } from '../src/viewer/batching.ts';

const I = [1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1];
function png(width: number, height: number) {
  const bytes = new Uint8Array(33); bytes.set([137,80,78,71,13,10,26,10]);
  const view = new DataView(bytes.buffer); view.setUint32(8,13); bytes.set(strToU8('IHDR'),12);
  view.setUint32(16,width); view.setUint32(20,height); bytes[24]=8; bytes[25]=6; return bytes;
}
function repeated(count = 2000, mirrored = false, textures?: Record<string, Uint8Array>, materials?: Record<string, unknown>, materialForNode?: (index: number) => string) {
  const triangles = 2000;
  const geometry = { type: 'MESH', positions: Array.from({ length: triangles * 9 }, (_, i) => i % 9 === 3 || i % 9 === 7 ? 1 : 0), indices: Array.from({ length: triangles * 3 }, (_, i) => i) };
  const matrix = [...I]; if (mirrored) matrix[0] = -1;
  const nodes = Object.fromEntries(Array.from({ length: count }, (_, i) => ['n'+i, { geometry: 'g', material: materialForNode?.(i) ?? 'm', matrix }]));
  return zipSync({ ...Object.fromEntries(Object.entries({
    'components/components.json': [{ Id:'c', Nodes: Object.keys(nodes), matrix: I }],
    'nodes/nodes.json': nodes, 'geometries/geometries.json': { g: geometry },
    'materials/materials.json': materials ?? { m: { color: '#aaa', ...(textures ? { map: 'test.png' } : {}) } },
  }).map(([name, value]) => [name,strToU8(JSON.stringify(value))])), ...textures });
}
const smallBudget = { ...MODEL_LIMITS, memoryBytes: 256 * MiB, heapBytes: 128 * MiB };

test('2000 shared placements fit a modest budget instead of being charged as 2000 full meshes', async () => {
  const model = await parseModelZip(repeated(), 'instances.zip', undefined, smallBudget);
  const plan = estimateRenderBudget(model, new ImportMemoryBudget(smallBudget));
  assert.equal(plan.instancedPlacements,2000); assert.equal(plan.worldPlacements,0); assert.equal(plan.sharedGeometries,1);
  assert(plan.bytes < 8 * MiB);
});
test('mirrored placements and different-material singleton groups remain charged as world meshes', async () => {
  await assert.rejects(parseModelZip(repeated(2000,true), 'mirrors.zip', undefined, smallBudget), /场景/u);
  const materials = Object.fromEntries(Array.from({ length: 2000 }, (_,i) => ['m'+i,{ color: '#'+i.toString(16).padStart(6,'0') }]));
  await assert.rejects(parseModelZip(repeated(2000,false,undefined,materials,i=>'m'+i), 'unique.zip', undefined, smallBudget), /场景/u);
});
test('instance threshold, material equivalence and region rules agree with shared renderer policy', async () => {
  assert.equal(MIN_SHARED_INSTANCES,4);
  for (const count of [3,4]) {
    const model = await parseModelZip(repeated(count), 'threshold.zip');
    const plan = estimateRenderBudget(model,new ImportMemoryBudget(MODEL_LIMITS));
    assert.equal(plan.instancedPlacements, count === 4 ? 4 : 0);
    assert.equal(plan.worldPlacements, count === 3 ? 3 : 0);
  }
  const same = await parseModelZip(repeated(4,false,undefined,{ a:{color:'#abc'},b:{color:'#abc'} }, i=>i%2?'a':'b'),'same.zip');
  assert.equal(estimateRenderBudget(same,new ImportMemoryBudget(MODEL_LIMITS)).instancedPlacements,4);
  const p = {x:200,y:0,z:0}, zero = {x:0,y:0,z:0};
  assert.equal(renderRegionKey(p,zero,zero,10,63),'all');
  assert.equal(renderRegionKey(p,zero,zero,10,64),'20:0:0');
  assert.equal(renderCellSize(80,512*512),10);
});
test('shear transforms and sparse regional repetitions never borrow unrelated instance sharing', async () => {
  const shear = await parseModelZip(repeated(4), 'shear.zip');
  for (const node of Object.values(shear.nodes)) node.matrix[4]=0.25;
  const sheared=estimateRenderBudget(shear,new ImportMemoryBudget(MODEL_LIMITS));
  assert.equal(sheared.instancedPlacements,0); assert.equal(sheared.worldPlacements,4);
  const spatial=await parseModelZip(repeated(1024),'regions.zip');
  spatial.geometries.filler={...spatial.geometries.g!,id:'filler'};
  for(let i=0;i<1024;i++) {
    const node=spatial.nodes['n'+i]!;
    if(i<4) {node.matrix[12]=(i%2)*100;node.matrix[13]=Math.floor(i/2)*100;}
    else node.geometryId='filler';
  }
  const grouped=estimateRenderBudget(spatial,new ImportMemoryBudget(MODEL_LIMITS));
  assert.equal(grouped.worldPlacements,4); assert.equal(grouped.instancedPlacements,1020);
});
test('a tiny PNG declaring huge decoded dimensions fails before image decode while valid header dimensions are exact', async () => {
  assert.deepEqual(imageDimensions(png(3,5)),{width:3,height:5,pixels:15,format:'png'});
  await assert.rejects(parseModelZip(repeated(4,false,{'texture/test.png':png(100000,100000)}),'pixels.zip',undefined,smallBudget), /图片|纹理/u);
  await assert.rejects(parseModelZip(repeated(4,false,{'texture/test.png':new Uint8Array([137,80,78,71])}),'invalid-image.zip'), /图片尺寸/u);
});
test('JPEG baseline/progressive and WebP lossy/lossless/extended dimensions are recognized without decoding', () => {
  for (const marker of [0xc0,0xc2]) {
    const jpeg=Uint8Array.from([0xff,0xd8,0xff,marker,0,11,8,0,3,0,5,1,1,0x11,0,0xff,0xd9]);
    assert.deepEqual(imageDimensions(jpeg),{width:5,height:3,pixels:15,format:'jpeg'});
  }
  for (const type of ['VP8 ','VP8L','VP8X']) {
    const size = type==='VP8L'?6:10, bytes=new Uint8Array(20+size), view=new DataView(bytes.buffer);
    bytes.set(strToU8('RIFF'),0); view.setUint32(4,bytes.length-8,true); bytes.set(strToU8('WEBP'),8); bytes.set(strToU8(type),12); view.setUint32(16,size,true);
    if(type==='VP8L') {bytes[20]=0x2f;view.setUint32(21,4+(2<<14),true);}
    else if(type==='VP8X') {bytes[24]=4;bytes[27]=2;}
    else {bytes.set([0,0,0,0x9d,1,0x2a,5,0,3,0],20);}
    assert.deepEqual(imageDimensions(bytes),{width:5,height:3,pixels:15,format:'webp'});
    assert.throws(()=>imageDimensions(bytes.subarray(0,bytes.length-2)),/图片尺寸/u);
  }
});
test('decoded texture budget includes distinct actual map cache keys while equivalent material IDs reuse them', async () => {
  const materials = { a: { color:'#aaa',map:'test.png',mapScaleX:1 }, b: { color:'#bbb',map:'test.png',mapScaleX:2 }, c: { color:'#ccc',map:'test.png',mapScaleX:1 } };
  const model = await parseModelZip(repeated(6,false,{'texture/test.png':png(2,2)},materials,i=>['a','b','c'][i%3]!),'maps.zip');
  const plan=estimateRenderBudget(model,new ImportMemoryBudget(MODEL_LIMITS));
  assert.equal(plan.textureCopies.get('test.png'),2);
});
