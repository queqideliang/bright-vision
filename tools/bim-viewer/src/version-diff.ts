import type { BimComponent, BimModel, IfcModelQuantity, PropertyGroups } from './model.ts';
import { csvCell, indexIfcFields, QUANTITY_DEFINITIONS, summarizeMetricValues } from './quantities.ts';
import type { IfcQuantityField, QuantityStatus } from './quantities.ts';
import type { AssetRevisionSide, FieldChange, QuantityDifference, VersionChange, VersionDiff } from './version-diff-types.ts';
export type * from './version-diff-types.ts';

const guid = (value: unknown): string | null =>
  typeof value === 'string' && /^[0-3][0-9A-Za-z_$]{21}$/u.test(value) ? value : null;
const globalId = (c: BimComponent) => guid(c.properties.IFC?.GlobalId);
const tag = (c:BimComponent|undefined) => {
  const value=c?.properties.IFC?.Tag; return typeof value==='string' && value.trim() ? value : null;
};
const namedAssetFields = new Set(['assetid', 'assetidentifier', 'assettag', '资产编号', '资产编码']);

function assetId(component: BimComponent, allowTagFallback = false): string | null {
  const ids = new Set<string>();
  for (const fields of Object.values(component.properties)) for (const [key, value] of Object.entries(fields)) {
    if (namedAssetFields.has(key.toLowerCase().replace(/[ _-]/gu, '')) && typeof value === 'string' && value.trim())
      ids.add(value.trim());
  }
  return ids.size === 1 ? [...ids][0]! : !ids.size && allowTagFallback ? tag(component) : null;
}

export function buildAssetRevisionSide(model: BimModel, modelVersion: string): AssetRevisionSide {
  if (model.source?.format !== 'IFC' || !/^[a-f0-9]{64}$/iu.test(modelVersion)) throw new Error('Expected IFC and file SHA-256 / 需提供 IFC 文件及 SHA-256。');
  return { projectId: guid(model.source.projectGlobalId) ?? '', modelVersion, modelId: model.name,
    elements: model.components.map(c => ({ elementId: c.id, globalId: globalId(c), assetId: assetId(c,true), tag:tag(c), category:c.category, label: c.name })) };
}

function readProject(model: BimModel): string {
  if (model.source?.format !== 'IFC') throw new Error('Version comparison requires two IFC models / 版本对比要求两个 IFC 模型。');
  const projectId = guid(model.source.projectGlobalId);
  if (!projectId) throw new Error('Cannot verify IfcProject.GlobalId / 缺少有效的 IFC 项目标识，无法确认比较范围。');
  return projectId;
}

// A reference in a generic property can point to a non-IfcRoot record with no
// stable identity. Never treat its file-local STEP number as a semantic value.
function stableValue(v: unknown): unknown {
  if (v === null || typeof v !== 'object') return v;
  if (Array.isArray(v)) return v.map(stableValue);
  const record = v as Record<string,unknown>;
  if (record.reference === true && 'expressID' in record) return { reference: 'unresolved IFC reference' };
  return Object.fromEntries(Object.keys(record).sort().map(k => [k, stableValue(record[k])]));
}
function propertyValues(c: BimComponent) {
  const result = new Map<string,{raw:string;unit:string|null;si:number|null;pressure:boolean;type:string}>();
  const quantityGroups = new Set(c.ifcQuantityGroups);
  function collect(scope: string, groups: PropertyGroups) {
    for (const [group, fields] of Object.entries(groups)) {
      if (group === 'IFC source units' || quantityGroups.has(group)) continue;
      for (const [field,v] of Object.entries(fields)) {
        if (group === 'IFC' && ['ExpressId','GlobalId','Name','IfcType'].includes(field)) continue;
        const key = JSON.stringify([scope,group,field]);
        const unit = groups['IFC source units']?.[group+'.'+field];
        const pressure = c.ifcPressureUnits?.[JSON.stringify([group,field])];
        const amount = pressure?.factorToPa!=null && typeof v==='number' ? pressure.factorToPa*v : null;
        result.set(key, {raw:typeof v==='string'?v:JSON.stringify(stableValue(v)),type:typeof v,unit:typeof unit==='string'?unit:null,
          si:amount!==null && Number.isFinite(amount)?amount:null,pressure:!!pressure});
      }
    }
  }
  collect('Instance',c.properties);
  return result;
}

const near = (a:number,b:number) => a === b || Math.abs(a-b) <= Math.max(Math.abs(a),Math.abs(b))*1e-12;
function sameQuantity(a?: IfcModelQuantity,b?: IfcModelQuantity): boolean {
  if (!a || !b) return a === b;
  if (a.status !== b.status) return false;
  if (a.status === 'available' && a.value !== null && b.value !== null) return near(a.value,b.value);
  return a.rawValue === b.rawValue && a.sourceUnit === b.sourceUnit && a.unitSource === b.unitSource;
}
function quantityText(q?: IfcModelQuantity): string | null {
  if (!q) return null;
  const unit = QUANTITY_DEFINITIONS[q.metric].unit;
  return [q.status, q.value === null ? null : q.value+' '+unit, q.rawValue == null ? null : q.rawValue+' '+(q.sourceUnit ?? '?'),
    q.quantityId === undefined ? null : '#'+q.quantityId].filter(v=>v !== null).join(' · ');
}
function label(q: IfcModelQuantity) {
  return [q.group+'.'+q.name,q.metric,q.measurementMethod].filter(Boolean).join(' · ');
}

function changedFields(a: BimComponent,b: BimComponent): FieldChange[] {
  const changes: FieldChange[] = [];
  const add = (kind: FieldChange['kind'],field: string,before: string | null,after: string | null) => {
    if (before !== after) changes.push({kind,field,before,after});
  };
  // The fallback display name embeds a local STEP number when IfcRoot.Name
  // is absent, so prefer the source attribute for cross-file comparison.
  const sourceName = (c:BimComponent) => c.properties.IFC && Object.hasOwn(c.properties.IFC,'Name')
    ? c.properties.IFC.Name == null ? null : String(c.properties.IFC.Name) : c.name;
  add('attribute','Name',sourceName(a),sourceName(b)); add('attribute','Type',a.type,b.type);
  add('attribute','Family',a.family,b.family);
  add('attribute','Levels',JSON.stringify([...a.levelNames].sort()),JSON.stringify([...b.levelNames].sort()));
  const first = propertyValues(a), second = propertyValues(b);
  for (const key of new Set([...first.keys(),...second.keys()])) {
    const x=first.get(key),y=second.get(key);
    const comparable=x?.si!=null && y?.si!=null;
    if(comparable && near(x.si!,y.si!)) continue;
    if(x?.raw===y?.raw && x?.unit===y?.unit && x?.type===y?.type && x?.pressure===y?.pressure && x?.si===y?.si) continue;
    changes.push({kind:'property',field:(JSON.parse(key) as string[]).join('.'),before:x?.raw??null,after:y?.raw??null,
      beforeUnit:x?.unit??null,afterUnit:y?.unit??null,beforeSI:x?.si,afterSI:y?.si,siUnit:x?.pressure||y?.pressure?'Pa':undefined,
      delta:comparable?y.si!-x.si!:null,reason:comparable?'comparable':!x?'not_declared_before':!y?'not_declared_after':
        x.pressure||y.pressure?'unsupported_pressure_unit_or_type':'source_property_changed'});
  }
  return changes;
}

interface Match { change: VersionChange; before: BimComponent[]; after: BimComponent[] }
function matchElements(before: BimComponent[],after: BimComponent[]): Match[] {
  const groups = new Map<string,{before:BimComponent[];after:BimComponent[]}>();
  for (const [side,list] of [['before',before],['after',after]] as const) {
    const stepIds = new Set<string>();
    for (const c of list) {
      if (stepIds.has(c.id)) throw new Error('Duplicate component ID within one file / 单个文件存在重复构件标识。');
      stepIds.add(c.id);
      const key = globalId(c) ?? side+':'+c.id;
      const group = groups.get(key) ?? {before:[],after:[]};
      group[side].push(c);
      groups.set(key,group);
    }
  }
  return [...groups.values()].map(pair => {
    const a = pair.before[0], b = pair.after[0], c = b ?? a!;
    const id = globalId(c);
    const reason = !id ? 'invalid_global_id' : pair.before.length>1 || pair.after.length>1 ? 'duplicate_global_id' :
      a && b && a.category.toUpperCase() !== b.category.toUpperCase() ? 'incompatible_ifc_class' : undefined;
    const changes:FieldChange[] = a && b && !reason ? changedFields(a,b) : [];
    if(a && b && reason === 'incompatible_ifc_class') changes.push({kind:'attribute',field:'IFC type',before:a.category,after:b.category});
    const kind = reason?'conflict':!a?'added':!b?'removed':changes.length?'modified':'unchanged';
    const change:VersionChange = {kind,globalId:id,beforeId:pair.before.length===1?a!.id:null,afterId:pair.after.length===1?b!.id:null,
      beforeIds:pair.before.map(item=>item.id),afterIds:pair.after.map(item=>item.id),category:c.category,name:c.name,changes,reason,
      beforeGlobalIds:pair.before.map(globalId),afterGlobalIds:pair.after.map(globalId),beforeTag:tag(a),afterTag:tag(b),quantityEvidence:[]};
    return { ...pair,change };
  });
}

function weakIdentityHints(matches:Match[]): VersionDiff['reviewCandidates'] {
  type Hint = VersionDiff['reviewCandidates'][number];
  const groups = new Map<string,Hint>();
  for(const m of matches) {
    if(m.change.kind!=='added' && m.change.kind!=='removed') continue;
    const c=(m.before[0]??m.after[0])!;
    const declaredAssetId=assetId(c);
    const candidates:[Hint['reason'],string|null][]=[['same_asset_id',declaredAssetId]];
    const tag=c.properties.IFC?.Tag;
    if(typeof tag==='string' && tag.trim()) candidates.push(['same_ifc_tag',tag]);
    if(!tag && !declaredAssetId && c.properties.IFC?.Name && c.type && c.levelNames.length)
      candidates.push(['same_name_type_level',JSON.stringify([c.properties.IFC.Name,c.type,[...c.levelNames].sort()])]);
    for(const [reason,value] of candidates) {
      if(!value) continue;
      const key=JSON.stringify([c.category,reason,value]);
      let group=groups.get(key);
      if(!group) {group={reason,value,category:c.category,beforeIds:[],afterIds:[]};groups.set(key,group);}
      (m.before.length?group.beforeIds:group.afterIds).push(c.id);
    }
  }
  return [...groups.values()].filter(g=>g.beforeIds.length && g.afterIds.length);
}

// One business review row may refer to two different raw GlobalIds. Keep the
// raw ID-set counts, but never treat a hint as a verified match or transfer.
function reviewOrphans(matches:Match[],hints:VersionDiff['reviewCandidates']):Match[] {
  const left=new Map<string,Match>(),right=new Map<string,Match>();
  for(const m of matches) {
    if(m.change.kind==='removed') left.set(m.before[0]!.id,m);
    if(m.change.kind==='added') right.set(m.after[0]!.id,m);
  }
  const candidates=new Map<Match,Set<Match>>(),ambiguous=new Set<Match>();
  for(const h of hints) {
    if(h.beforeIds.length!==1 || h.afterIds.length!==1) {
      for(const id of h.beforeIds) ambiguous.add(left.get(id)!);
      for(const id of h.afterIds) ambiguous.add(right.get(id)!);
      continue;
    }
    const a=left.get(h.beforeIds[0]!)!,b=right.get(h.afterIds[0]!)!;
    for(const [from,to] of [[a,b],[b,a]] as const) {
      if(!candidates.has(from)) candidates.set(from,new Set());
      candidates.get(from)!.add(to);
    }
  }
  const consumed=new Set<Match>(), reviews:Match[]=[];
  for(const [a,peers] of candidates) {
    if(!a.before.length || peers.size!==1 || ambiguous.has(a)) continue;
    const b=[...peers][0]!;
    if(candidates.get(b)?.size!==1 || ambiguous.has(b)) continue;
    consumed.add(a);consumed.add(b);
    reviews.push({before:a.before,after:b.after,change:{...b.change,kind:'conflict',reason:'possible_rebuild',globalId:null,
      beforeIds:a.change.beforeIds,beforeId:a.change.beforeId,beforeGlobalIds:a.change.beforeGlobalIds,beforeTag:a.change.beforeTag}});
  }
  return [...matches.filter(m=>!consumed.has(m)),...reviews];
}

type QuantityScope = {old: IfcModelQuantity[]; next: IfcModelQuantity[]; matches: Set<Match>};
function diffQuantities(before: BimComponent[],after: BimComponent[],matches:Match[]): QuantityDifference[] {
  const oldFields = indexIfcFields(before), newFields = indexIfcFields(after);
  const oldMatch = new Map<string,Match>(), newMatch = new Map<string,Match>();
  const oldCounts = new Map<string,number>(), newCounts = new Map<string,number>();
  for (const m of matches) {
    for (const c of m.before) { oldMatch.set(c.id,m); oldCounts.set(c.category,(oldCounts.get(c.category)??0)+1); }
    for (const c of m.after) { newMatch.set(c.id,m); newCounts.set(c.category,(newCounts.get(c.category)??0)+1); }
  }
  const results:QuantityDifference[]=[];
  for (const key of new Set([...oldFields.keys(),...newFields.keys()])) {
    const left=oldFields.get(key),right=newFields.get(key),q=(right??left)!.definition;
    const scopes = new Map<string|null,QuantityScope>();
    function visit(field:IfcQuantityField|undefined,side:'old'|'next',index:Map<string,Match>) {
      for (const [id,item] of field?.values??[]) {
        const m=index.get(id)!;
        const candidates=side==='old'?m.before:m.after;
        const category=candidates.length===1?candidates[0]!.category:candidates.find(c=>c.id===id)!.category;
        for(const bucket of [null,category]) {
          let scope=scopes.get(bucket);
          if(!scope) { scope={old:[],next:[],matches:new Set()}; scopes.set(bucket,scope); }
          scope[side].push(item); scope.matches.add(m);
        }
      }
    }
    visit(left,'old',oldMatch); visit(right,'next',newMatch);
    for (const [category,scope] of scopes) {
      const first=summarizeMetricValues(scope.old,q=>q),second=summarizeMetricValues(scope.next,q=>q);
      first.missing+=(category===null?before.length:oldCounts.get(category)??0)-scope.old.length;
      second.missing+=(category===null?after.length:newCounts.get(category)??0)-scope.next.length;
      const out:QuantityDifference={group:q.group,name:q.name,metric:q.metric,measurementMethod:q.measurementMethod,unit:QUANTITY_DEFINITIONS[q.metric].unit,
        category,before:first,after:second,delta:first.value===null||second.value===null?null:second.value-first.value,
        matchedDelta:0,added:0,removed:0,gainedCoverage:0,lostCoverage:0,unresolvedDelta:0,comparable:0,transitions:{}};
      for(const m of scope.matches) {
        const {change}=m;
        if(change.kind==='conflict') {
          for(const c of m.before) if(category===null||category===c.category) out.unresolvedDelta-=left?.values.get(c.id)?.value??0;
          for(const c of m.after) if(category===null||category===c.category) out.unresolvedDelta+=right?.values.get(c.id)?.value??0;
          continue;
        }
        const a=m.before[0],b=m.after[0],x=a?left?.values.get(a.id):undefined,y=b?right?.values.get(b.id):undefined;
        if(category===null) {
          const delta=a && b && x?.status==='available' && y?.status==='available' && x.value!==null && y.value!==null
            ? near(x.value,y.value)?0:y.value-x.value : null;
          const reason=!a?'element_added':!b?'element_removed':!x?'not_declared_before':!y?'not_declared_after':
            x.status!=='available'?'before_'+x.status:y.status!=='available'?'after_'+y.status:delta===0?'equal_si':'comparable';
          change.quantityEvidence.push({group:q.group,name:q.name,metric:q.metric,measurementMethod:q.measurementMethod,
            before:x??null,after:y??null,delta,reason});
        }
        if(a && b) {
          const transition:`${QuantityStatus}->${QuantityStatus}`=`${x?.status??'missing'}->${y?.status??'missing'}`;
          out.transitions[transition]=(out.transitions[transition]??0)+1;
          if(x?.value!=null && y?.value!=null) {out.comparable++;out.matchedDelta+=near(x.value,y.value)?0:y.value-x.value;}
          else if(x?.value!=null) out.lostCoverage-=x.value;
          else if(y?.value!=null) out.gainedCoverage+=y.value;
          if(category===null && !sameQuantity(x,y)) {
            change.kind='modified';
            change.changes.push({kind:'quantity',field:label(q),before:quantityText(x),after:quantityText(y)});
          }
        } else if(a) out.removed-=x?.value??0;
        else out.added+=y?.value??0;
      }
      results.push(out);
    }
  }
  return results;
}

/** Only IFC project and occurrence GlobalIds can establish cross-version identity. */
export function compareIfcVersions(before:BimModel,after:BimModel):VersionDiff {
  const projectGlobalId=readProject(before);
  if(projectGlobalId!==readProject(after)) throw new Error('Different IfcProject.GlobalId / IFC 项目标识不同，无法比较。');
  const physical=(model:BimModel) => {
    if(model.components.some(c=>c.ifcIsElement===undefined)) throw new Error('Reopen IFC to verify schema element scope / 请重新打开 IFC 核验构件范围。');
    return model.components.filter(c=>c.ifcIsElement);
  };
  const left=physical(before),right=physical(after),raw=matchElements(left,right);
  const oldIds=new Set(left.map(globalId).filter((id):id is string=>id!==null)),newIds=new Set(right.map(globalId).filter((id):id is string=>id!==null));
  const common=[...oldIds].filter(id=>newIds.has(id)).length;
  const hints=weakIdentityHints(raw),matches=reviewOrphans(raw,hints);
  const quantities=diffQuantities(left,right,matches);
  const counts:VersionDiff['counts']={added:0,removed:0,modified:0,unchanged:0,conflict:0};
  for(const {change} of matches) counts[change.kind]++;
  return {beforeName:before.name,afterName:after.name,projectGlobalId,rows:matches.map(m=>m.change),quantities,counts,
    rawIdentity:{common,added:newIds.size-common,removed:oldIds.size-common},
    warnings:counts.conflict?['unresolved_identity']:[],reviewCandidates:hints};
}

/** Spreadsheet-safe UTF-8 CSV with version-local navigation and evidence. */
export function versionDiffCsv(result:VersionDiff, hashes?:{before:string;after:string}):string {
  const lines:(string|number|null)[][]=[
    ['IfcProject.GlobalId',result.projectGlobalId],['Before',result.beforeName],['After',result.afterName]];
  if(hashes) {
    if(![hashes.before,hashes.after].every(hash=>/^[\da-f]{64}$/iu.test(hash))) throw new Error('Invalid revision SHA-256 / 文件版本指纹无效。');
    lines.push(['Before SHA-256',hashes.before],['After SHA-256',hashes.after]);
  }
  lines.push([],['Change','GlobalId','Before STEP IDs','After STEP IDs','Category','Name','Reason',
    'Before model','After model','Old GlobalId','New GlobalId','Old Tag','New Tag','Kind','Field','Before','After']);
  for(const row of result.rows) {
    const prefix=[row.kind,row.globalId,row.beforeIds.join(' '),row.afterIds.join(' '),row.category,row.name,row.reason??'',
      result.beforeName,result.afterName,row.beforeGlobalIds.join(' '),row.afterGlobalIds.join(' '),row.beforeTag,row.afterTag];
    if(row.changes.length) for(const c of row.changes) lines.push([...prefix,c.kind,c.field,c.before,c.after]);
    else lines.push([...prefix,'','','','']);
  }
  if(result.reviewCandidates.length) {
    lines.push([],['Manual review only','Category','Shared value','Before STEP IDs','After STEP IDs']);
    for(const hint of result.reviewCandidates) lines.push([hint.reason,hint.category,hint.value,hint.beforeIds.join(' '),hint.afterIds.join(' ')]);
  }
  lines.push([],['Before model','After model','Business status','Reason','Old GlobalId','New GlobalId','Old STEP ID','New STEP ID','Old Tag','New Tag',
    'Field kind','Set','Field','Physical type','Method','Old raw value','Old source unit','Old SI','Old status','Old quantity STEP ID',
    'New raw value','New source unit','New SI','New status','New quantity STEP ID','SI unit','SI delta']);
  for(const row of result.rows) {
    const base=[result.beforeName,result.afterName,row.kind];
    const identity=[row.beforeGlobalIds.join(' '),row.afterGlobalIds.join(' '),row.beforeIds.join(' '),row.afterIds.join(' '),row.beforeTag,row.afterTag];
    for(const item of row.quantityEvidence) {
      const a=item.before,b=item.after;
      lines.push([...base,item.reason,...identity,'quantity',item.group,item.name,item.metric,item.measurementMethod??'',
        a?.rawValue??null,a?.sourceUnit??null,a?.value??null,a?.status??'not_declared',a?.quantityId??null,
        b?.rawValue??null,b?.sourceUnit??null,b?.value??null,b?.status??'not_declared',b?.quantityId??null,
        QUANTITY_DEFINITIONS[item.metric].unit,item.delta]);
    }
    for(const item of row.changes.filter(c=>c.kind!=='quantity')) {
      lines.push([...base,item.reason??'attribute_changed',...identity,item.kind,'',item.field,'','',item.before,item.beforeUnit??null,
        item.beforeSI??null,'','',item.after,item.afterUnit??null,item.afterSI??null,'','',item.siUnit??null,item.delta??null]);
    }
  }
  lines.push([],['Category','Quantity set','Field','Measure','Method','Unit','Before valid subtotal','After valid subtotal','Delta',
    'Comparable delta','Added','Removed','Gained coverage','Lost coverage','Unresolved delta','Comparable count',
    'Old valid','Old missing','Old invalid','Old unavailable','New valid','New missing','New invalid','New unavailable']);
  for(const q of result.quantities) lines.push([q.category??'ALL',q.group,q.name,q.metric,q.measurementMethod??'',q.unit,
    q.before.value,q.after.value,q.delta,q.matchedDelta,q.added,q.removed,q.gainedCoverage,q.lostCoverage,q.unresolvedDelta,q.comparable,
    q.before.available,q.before.missing,q.before.invalid,q.before.unavailable,q.after.available,q.after.missing,q.after.invalid,q.after.unavailable]);
  return '\ufeff'+lines.map(row=>row.map(csvCell).join(',')).join('\r\n')+'\r\n';
}
