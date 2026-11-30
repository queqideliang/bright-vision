import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { createRequire } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright';
import { zipSync, strToU8 } from 'fflate';

const require = createRequire(import.meta.url);
const { resolveAssetPath, responseHeaders } = require('../electron/static-assets.cjs');
const root = fileURLToPath(new URL('../../../sites/bright-vision-online/dist/',import.meta.url));
const out = fileURLToPath(new URL('../../../scratch/unified-workbench-20261114/',import.meta.url));
await mkdir(out,{recursive:true});
const server=createServer(async(req,res)=>{
  let pathname=new URL(req.url,'http://localhost').pathname;
  if(pathname.endsWith('/')) pathname+='index.html';
  const file=resolveAssetPath(root,pathname);
  if(!file){res.writeHead(404).end();return;}
  try{const data=await readFile(file);res.writeHead(200,responseHeaders(file)).end(data);}catch{res.writeHead(404).end();}
});
await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
const base=`http://127.0.0.1:${server.address().port}`;
const errors=[],outside=[];let browser;
function track(page){page.on('pageerror',error=>errors.push(error.message));page.on('console',message=>{if(message.type()==='error'&&!message.text().includes('favicon.ico'))errors.push(message.text());});}
async function opened(page,count){await page.waitForFunction(n=>document.getElementById('component-count')?.textContent===n,String(count),{timeout:60000});await page.locator('#load-overlay').waitFor({state:'hidden'});}
async function review(page,rule){
 if(await page.locator('#review-controls').isHidden()) await page.locator('#review-tool').click();
 await page.getByRole('combobox',{name:'审核方案'}).selectOption('custom');
 await page.locator('#review-controls textarea').fill(rule);
 await page.getByRole('button',{name:'运行审核',exact:true}).click();
 await page.waitForFunction(()=>document.querySelector('.review-status')?.textContent?.startsWith('已完成'));
}
function zipFixture(){
 const matrix=[1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1];
 const files={
 'components/components-0-0.json':[{Id:'zip-wall',name:'BV ZIP 验收墙',BuildInCategory:'墙',familyName:'基本墙',familySymbol:'验收类型',matrix,Nodes:[0],Property:'p'}],
 'nodes/nodes-0-0.json':{0:{geometry:0,material:'m',matrix}},
 'geometries/geometries-0-0.json':{0:{type:'MESH',positions:[-1,0,0,1,0,0,0,0,2],indices:[0,1,2],uv:[],normals:[]}},
 'materials/materials-0-0.json':{m:{color:[80,140,210],opacity:1}},
 'properties/properties-0-0.json':{p:{'验收':{'值':0,'布尔':false}}},
 'LevelInfo.json':{'一层':{attribute:{elevation:0},elements:{'墙':[{id:'zip-wall',name:'BV ZIP 验收墙'}]}}}
 };
 return zipSync(Object.fromEntries(Object.entries(files).map(([k,v])=>[k,strToU8(JSON.stringify(v))])));
}
try{
 browser=await chromium.launch({executablePath:process.env.BIM_TEST_BROWSER||'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',headless:true,args:['--enable-unsafe-swiftshader']});
 const context=await browser.newContext({viewport:{width:1540,height:1000},acceptDownloads:true});
 await context.route('**/*',route=>{const u=route.request().url();if(!u.startsWith(base)&&!u.startsWith('blob:')){outside.push(u);return route.abort();}assert.equal(route.request().method(),'GET');return route.continue();});
 const page=await context.newPage();track(page);
 await page.goto(base+'/');assert.match(await page.title(),/模型查看与审核/);
 await page.screenshot({path:path.join(out,'home-desktop.png'),fullPage:true});
 await page.getByRole('link',{name:'体验查看与审核',exact:false}).click();await opened(page,4);
 await review(page,'* | 标识数据 | 待补参数');
 assert.equal(await page.locator('.review-issue').count(),4);
 await page.locator('.review-locate').first().click();assert.match(await page.locator('#properties').innerText(),/示例墙/);
 await page.screenshot({path:path.join(out,'demo-review.png')});
 const downloadPromise=page.waitForEvent('download');await page.getByRole('button',{name:'导出 JSON',exact:true}).click();
 const download=await downloadPromise;await download.saveAs(path.join(out,'demo-review.json'));
 const report=JSON.parse(await readFile(path.join(out,'demo-review.json'),'utf8'));assert.equal(report.issues.length,4);
 const popupPromise=page.waitForEvent('popup');await page.getByRole('button',{name:'打印 / PDF',exact:true}).click();const popup=await popupPromise;
 await popup.waitForFunction(()=>document.body.innerText.includes('模型审核报告'));assert.equal(await popup.evaluate(()=>opener===null),true);
 assert.match(await popup.locator('body').innerText(),/问题清单（4 项）/);await popup.screenshot({path:path.join(out,'report.png'),fullPage:true});await popup.close();
 // Actual browser WASM, not a preconverted model.
 await page.locator('#file-input').setInputFiles(fileURLToPath(new URL('./fixtures/ifc-small-mm.ifc',import.meta.url)));
 await page.waitForFunction(()=>document.getElementById('model-label')?.textContent==='ifc-small-mm.ifc');await opened(page,4);
 await review(page,'IfcWall | Pset_WallCommon | MissingParameter');assert.equal(await page.locator('.review-issue').count(),3);
 await page.getByRole('button',{name:'Wall A',exact:true}).click();assert.match(await page.locator('#properties').innerText(),/GlobalId/);
 await page.screenshot({path:path.join(out,'ifc-review.png')});
 const csvPromise=page.waitForEvent('download');await page.getByRole('button',{name:'导出 CSV',exact:true}).click();await(await csvPromise).saveAs(path.join(out,'ifc-review.csv'));
 const fixture=await readFile(new URL('./fixtures/ifc-small-mm.ifc',import.meta.url),'utf8');
 const semantic=fixture.replace('#23,#29,','#23,$,').replace('#33,#29,','#33,$,');
 await page.locator('#file-input').setInputFiles({name:'semantic.ifc',mimeType:'application/x-step',buffer:Buffer.from(semantic)});
 await page.waitForFunction(()=>document.getElementById('model-label')?.textContent==='semantic.ifc');await opened(page,4);await review(page,'IfcWall | Pset_WallCommon | FireRating');assert.equal(await page.locator('.review-issue').count(),1);
 await page.locator('.review-locate').click();assert.match(await page.locator('#properties').innerText(),/Wall without geometry/);
 await page.locator('#file-input').setInputFiles({name:'fixture.zip',mimeType:'application/zip',buffer:Buffer.from(zipFixture())});
 await opened(page,1);await review(page,'墙 | 验收 | 值\n墙 | 验收 | 布尔');assert.equal(await page.locator('.review-issue').count(),0);
 await page.locator('#review-controls textarea').fill('墙 | 验收 | missing');assert.equal(await page.getByRole('button',{name:'导出 JSON',exact:true}).isDisabled(),true);
 await page.locator('#file-input').setInputFiles({name:'invalid.ifc',mimeType:'application/x-step',buffer:Buffer.from('bad file')});
 await page.locator('#load-error').waitFor({state:'visible'});assert.match(await page.locator('#load-error-message').innerText(),/IFC|STEP/);
 await page.locator('#close-model').isDisabled();
 await page.goto(base+'/');await page.setViewportSize({width:390,height:844});
 assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1));await page.screenshot({path:path.join(out,'home-mobile.png'),fullPage:true});
 assert.deepEqual(outside,[],'No Speckle / third-party / model uploads');assert.deepEqual(errors,[],'No browser runtime or console errors');
 await writeFile(path.join(out,'browser-verification.json'),JSON.stringify({status:'PASS',checks:['homepage desktop/mobile','synthetic demo review and issue location','full JSON/CSV export','Chinese printable report','actual IFC browser WASM','semantic-only IFC review','BV ZIP regression','0 and false property values','stale report cleared','invalid IFC visible error','no external requests'],outsideRequests:outside,errors},null,2));
 console.log('PASS unified browser checks');
}catch(error){await writeFile(path.join(out,'browser-failure.json'),JSON.stringify({error:String(error),errors,outside},null,2));console.error(error);process.exitCode=1;}finally{await browser?.close();await new Promise(resolve=>server.close(resolve));}
