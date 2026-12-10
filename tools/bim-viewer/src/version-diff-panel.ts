import { getLanguage } from './i18n.ts';
import type { ComparedFiles } from './version-diff-message.ts';
import type { ChangeKind, QuantityDifference, VersionChange } from './version-diff-types.ts';
import './version-diff.css';

const t = (zh: string, en: string) => getLanguage() === 'en' ? en : zh;
const kinds: Record<ChangeKind, [string, string]> = {
  added: ['新增', 'Added'], removed: ['删除', 'Removed'], modified: ['修改', 'Modified'],
  conflict: ['待确认', 'Needs review'], unchanged: ['无信息变化', 'No information change'],
};
const pageSize = 40;
const reasons: Record<string,[string,string]> = {
  possible_rebuild:['可能重新创建，需人工核对身份','Possibly recreated. Confirm identity manually.'],
  invalid_global_id:['GlobalId 缺失或无效','Missing or invalid GlobalId'],duplicate_global_id:['版本内 GlobalId 重复','Duplicate GlobalId within a version'],
  incompatible_ifc_class:['两版 IFC 类别不兼容','Incompatible IFC classes'],unresolved_identity:['部分构件的身份仍待核对。','Some element identities need review.'],
  not_declared_before:['旧版未声明','Not declared in old version'],not_declared_after:['新版未声明','Not declared in new version'],
  equal_si:['换算后相等','Equivalent after conversion'],changed:['有变化','Changed'],comparable:['可比较','Comparable'],
  element_added:['新增构件','Added element'],element_removed:['删除构件','Removed element'],source_property_changed:['原始属性变化','Source property changed'],
  before_unavailable:['旧版单位不可换算','Old unit unresolved'],after_unavailable:['新版单位不可换算','New unit unresolved'],
  before_missing:['旧版值缺失','Missing old value'],after_missing:['新版值缺失','Missing new value'],
  before_invalid:['旧版值或来源无效','Invalid old value or source'],after_invalid:['新版值或来源无效','Invalid new value or source'],
};
const describe = (reason: string) => reasons[reason] ? t(...reasons[reason]!) : reason;
function el<K extends keyof HTMLElementTagNameMap>(tag: K, label?: string) {
  const node = document.createElement(tag);
  if (label !== undefined) node.textContent = label;
  return node;
}
function download(data: string, type: string, name: string) {
  const url = URL.createObjectURL(new Blob([data], {type}));
  const link = el('a'); link.href = url; link.download = name;
  document.body.append(link); link.click(); link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

export function createDiffPanel(locate: (file: File, componentId: string) => void) {
  const panel = el('dialog'); panel.id = 'version-diff-panel'; panel.className = 'bv-diff';
  panel.setAttribute('aria-labelledby', 'diff-title');
  panel.innerHTML = `<header><h2 id="diff-title"></h2><button id="diff-close" class="quiet" type="button"></button></header>
    <div class="diff-scroll"><p id="diff-scope"></p><div class="diff-inputs">
    <label><span id="diff-before-label"></span><input type="file" accept=".ifc" id="diff-before"></label>
    <label><span id="diff-after-label"></span><input type="file" accept=".ifc" id="diff-after"></label></div>
    <label class="diff-confirm"><input id="diff-same-source" type="checkbox"><span id="diff-source-label"></span></label>
    <div class="diff-actions"><button class="primary" id="diff-compare"></button><button class="quiet" id="diff-cancel" hidden></button>
    <button class="quiet" id="diff-reset" hidden></button></div><p id="diff-status" role="status" aria-live="polite"></p>
    <section id="diff-report" hidden><p id="diff-revisions"></p><p id="diff-raw-identity"></p><p id="diff-warnings"></p>
    <h3 id="diff-qty-heading"></h3><label id="diff-qty-picker"><span id="diff-qty-label"></span><select id="diff-quantity"></select></label>
    <div id="diff-totals"></div><h3 id="diff-changes-heading"></h3><div id="diff-legend"></div>
    <div class="diff-actions"><label><span id="diff-filter-label"></span><select id="diff-filter"></select></label>
    <label><span id="diff-search-label"></span><input id="diff-search" type="search"></label></div>
    <div id="diff-results"></div><div class="diff-actions"><button id="diff-prev" class="quiet"></button><span id="diff-page"></span><button id="diff-next" class="quiet"></button></div>
    <div class="diff-actions"><button id="diff-export" class="primary"></button><button id="diff-assets" class="quiet"></button>
    </div><p id="diff-asset-note"></p></section></div>`;
  document.body.append(panel);
  const get = <T extends HTMLElement = HTMLElement>(id: string) => panel.querySelector<T>('#diff-' + id)!;
  const inputs = { before: get<HTMLInputElement>('before'), after: get<HTMLInputElement>('after') };
  const filter = get<HTMLSelectElement>('filter'), search = get<HTMLInputElement>('search');
  const picker = get<HTMLSelectElement>('quantity');
  const sameSource = get<HTMLInputElement>('same-source');
  let output: ComparedFiles | undefined;
  let worker: Worker | null = null;
  let page = 0;
  let phase: 'before' | 'after' | 'compare' | 'done' | 'error' | 'idle' = 'idle';
  let error = '';
  const stop = () => { worker?.terminate(); worker = null; };
  const amount = (n: number | null, unit: string, signed = false) => n === null ? '—' :
    (n > 0 && signed ? '+' : '') + Number(n.toPrecision(12)).toLocaleString(getLanguage(), {maximumSignificantDigits: 12}) + ' ' + unit;
  function totals() {
    const q: QuantityDifference | undefined = output?.diff.quantities[Number(picker.value)];
    const box = get('totals'); box.replaceChildren();
    if (!q) { box.textContent = t('未找到可比较的实例原始工程量字段。', 'No comparable occurrence quantity fields found.'); return; }
    const unit = q.unit.replace('m2', 'm²').replace('m3', 'm³');
    const summary = (side: 'before' | 'after') => {
      const m = q[side];
      return amount(m.value, unit) + ' · ' + t('有效 ', 'valid ') + m.available + '/' + (m.available + m.invalid + m.unavailable + m.missing);
    };
    const table = el('dl');
    const add = (name: string, value: string) => table.append(el('dt', name), el('dd', value));
    add(t('旧版有效合计','Old valid subtotal'), summary('before')); add(t('新版有效合计','New valid subtotal'), summary('after'));
    add(t('全量有效合计差','Valid subtotal difference'), amount(q.delta, unit, true));
    add(t('共同有效构件净变化','Change on comparable elements'), amount(q.comparable ? q.matchedDelta : null, unit, true) + ' · ' + q.comparable + t(' 个',' elements'));
    add(t('新增构件贡献','Added elements'), amount(q.added, unit, true));
    add(t('删除构件贡献','Removed elements'), amount(q.removed, unit, true));
    add(t('原有构件新取得有效值','Became measurable'), amount(q.gainedCoverage, unit, true));
    add(t('原有构件失去有效值','Lost measurable values'), amount(q.lostCoverage, unit, true));
    if (q.unresolvedDelta !== 0) add(t('身份待确认贡献','Unresolved identity contribution'), amount(q.unresolvedDelta, unit, true));
    const availability = (s: string) => ({available:t('有效','valid'),missing:t('缺失','missing'),invalid:t('无效','invalid'),unavailable:t('单位不可换算','unresolved unit')}[s] ?? s);
    for (const [transition,count] of Object.entries(q.transitions)) {
      const [a,b] = transition.split('->'); if (a && b && a !== b) add(availability(a) + ' → ' + availability(b), String(count));
    }
    box.append(table);
  }
  function showRow(row: VersionChange) {
    const item = el('article'); item.dataset.kind = row.kind;
    const heading = el('div'); heading.className = 'diff-row-head';
    const badge = el('span', t(...kinds[row.kind])); badge.className = 'diff-badge'; badge.dataset.kind = row.kind;
    heading.append(badge, el('strong', row.name), el('small', row.category)); item.append(heading);
    const ids = [...new Set([...row.beforeGlobalIds,...row.afterGlobalIds].filter(Boolean))];
    if (ids.length) item.append(el('code', ids.join(' → ')));
    const tags = [...new Set([row.beforeTag,row.afterTag].filter(Boolean))];
    if (tags.length) heading.append(el('small','Tag · ' + tags.join(' → ')));
    if (row.reason) item.append(el('p', describe(row.reason)));
    if (row.changes.length) {
      const details = el('details'); details.append(el('summary', row.changes.length + t(' 项字段变化', ' changed fields')));
      const table = el('table'), head = table.createTHead().insertRow();
      for (const title of [t('字段','Field'),t('旧版','Old'),t('新版','New'),t('标准化差额','Normalized change')]) head.append(el('th',title));
      const body = table.createTBody();
      for (const change of row.changes) {
        const tr = body.insertRow(); tr.insertCell().textContent = change.field;
        const unit = (s?: string | null) => s === 'PASCAL' ? 'Pa' : s ?? '';
        tr.insertCell().textContent = [change.before ?? '—',unit(change.beforeUnit)].filter(Boolean).join(' ');
        tr.insertCell().textContent = [change.after ?? '—',unit(change.afterUnit)].filter(Boolean).join(' ');
        tr.insertCell().textContent = change.delta != null ? amount(change.delta, change.siUnit ?? unit(change.afterUnit), true) : '—';
      }
      details.append(table); item.append(details);
    }
    if (row.quantityEvidence.length) {
      const details = el('details'); details.append(el('summary', t('原始工程量与换算依据','Original quantities and conversion')));
      const table = el('table'), head = table.createTHead().insertRow();
      for (const label of [t('数量字段','Quantity field'),t('旧版','Old'),t('新版','New'),t('差额及依据','Change and basis')]) head.append(el('th',label));
      const body = table.createTBody();
      for (const evidence of row.quantityEvidence) {
        const tr = body.insertRow(); tr.insertCell().textContent = [evidence.group+'.'+evidence.name,evidence.measurementMethod].filter(Boolean).join(' · ');
        const unit = {length:'m',area:'m²',volume:'m³'}[evidence.metric];
        for (const q of [evidence.before,evidence.after]) {
          tr.insertCell().textContent = q ? [String(q.rawValue ?? '—'),q.sourceUnit].filter(Boolean).join(' ') + ' → ' + amount(q.value,unit) : '—';
        }
        tr.insertCell().textContent = amount(evidence.delta,unit,true) + ' · ' + describe(evidence.reason);
      }
      details.append(table); item.append(details);
    }
    const links = el('div'); links.className = 'diff-actions';
    for (const side of ['before','after'] as const) {
      for (const id of side === 'before' ? row.beforeIds : row.afterIds) {
        const button = el('button', (side === 'before' ? t('定位旧版', 'Locate in old') : t('定位新版', 'Locate in new')) + ' #' + id);
        button.type = 'button'; button.className = 'quiet'; button.dataset.side = side; button.dataset.elementId = id;
        button.onclick = () => { const file = inputs[side].files?.[0]; if (file) { panel.close(); locate(file, id); } };
        links.append(button);
      }
    }
    item.append(links); return item;
  }
  function rows() {
    if (!output) return;
    const term = search.value.trim().toLowerCase();
    const matches = output.diff.rows.filter(r => (filter.value === 'all' || (filter.value === 'changes' ? r.kind !== 'unchanged' : r.kind === filter.value)) &&
      (!term || [r.name,r.category,r.beforeTag,r.afterTag,...r.beforeGlobalIds,...r.afterGlobalIds,...r.beforeIds,...r.afterIds,...r.changes.flatMap(c => [c.field,c.before,c.after])].some(s => s?.toLowerCase().includes(term))));
    const pages = Math.max(1, Math.ceil(matches.length / pageSize)); page = Math.max(0, Math.min(page, pages - 1));
    const box = get('results'); box.replaceChildren(...matches.slice(page * pageSize, (page + 1) * pageSize).map(showRow));
    if (!matches.length) box.append(el('p', t('当前筛选没有结果。','No results for this filter.')));
    get('page').textContent = (page + 1) + ' / ' + pages + ' · ' + matches.length + t(' 条',' rows');
    get<HTMLButtonElement>('prev').disabled = page === 0; get<HTMLButtonElement>('next').disabled = page + 1 === pages;
  }
  function render() {
    const labels: Record<string,[string,string]> = {
      title:['IFC 版本对比','IFC version comparison'],close:['关闭','Close'],scope:['在本机对比同一项目的构件身份、属性与 IFC 原始工程量。几何形状未检查。','Compare element identity, properties and original IFC quantities locally. Geometry is outside this comparison.'],
      'before-label':['旧版 IFC','Old IFC'], 'after-label':['新版 IFC','New IFC'], 'source-label':['两份文件来自同一项目的同一来源模型','These are revisions of the same source model in the same project'], compare:['开始对比','Compare versions'], cancel:['取消对比','Cancel comparison'],reset:['清除文件','Clear files'],
      'qty-heading':['工程量变化','Quantity changes'], 'qty-label':['数量字段及范围','Quantity field and scope'],
      'changes-heading':['构件差异','Element differences'],'filter-label':['变化类型','Change type'],'search-label':['搜索构件或字段','Search elements or fields'],
      prev:['上一页','Previous'],next:['下一页','Next'],export:['导出完整差异 CSV','Export full difference CSV'],assets:['导出资产换版清单','Export asset revision manifest'],
      'asset-note':['清单保留两版构件及资产标识，可下载后在本机核对。','Download the two revisions’ element and asset identifiers for local review.'],
    };
    for (const [id,label] of Object.entries(labels)) get(id).textContent = t(...label);
    const statuses = { idle:'',before:t('正在读取旧版…','Reading old file…'),after:t('正在读取新版…','Reading new file…'),
      compare:t('正在对比…','Comparing…'),done:t('对比完成。','Comparison complete.'),error:t('对比未完成。','Comparison did not finish. ') + error };
    get('status').textContent = statuses[phase];
    get<HTMLButtonElement>('compare').disabled = !!worker || !sameSource.checked || !inputs.before.files?.length || !inputs.after.files?.length;
    get('cancel').hidden = !worker; get('reset').hidden = !inputs.before.files?.length && !inputs.after.files?.length;
    get('report').hidden = !output;
    if (!output) { get('results').replaceChildren(); picker.replaceChildren(); get('totals').replaceChildren(); return; }
    const {diff,assets} = output;
    get('revisions').textContent = diff.beforeName + ' (' + assets.before.modelVersion.slice(0,12) + ') → ' + diff.afterName + ' (' + assets.after.modelVersion.slice(0,12) + ')';
    const raw = diff.rawIdentity;
    get('raw-identity').textContent = 'GlobalId · ' + t('两版共有 ', 'In both ') + raw.common + t(' · 仅旧版 ', ' · Old only ') + raw.removed +
      t(' · 仅新版 ', ' · New only ') + raw.added + ' · IfcProject ' + diff.projectGlobalId;
    get('warnings').textContent = diff.warnings.map(describe).join(' · ');
    const oldFilter = filter.value || 'changes';
    filter.replaceChildren(new Option(t('所有变化','All changes'),'changes'),new Option(t('全部构件','All elements'),'all'));
    get('legend').replaceChildren();
    for (const key of Object.keys(kinds) as ChangeKind[]) {
      const caption = t(...kinds[key]) + ' ' + diff.counts[key];
      filter.add(new Option(caption, key)); const label = el('span', caption); label.className = 'diff-badge'; label.dataset.kind = key; get('legend').append(label);
    }
    filter.value = oldFilter;
    const index = picker.value;
    picker.replaceChildren(...diff.quantities.map((q,i) => new Option([q.group+'.'+q.name,q.measurementMethod,q.category ?? t('全模型','Whole model')].filter(Boolean).join(' · '),String(i))));
    if (index && Number(index)<diff.quantities.length) picker.value = index;
    get('qty-picker').hidden = !diff.quantities.length; totals(); rows();
  }
  function invalidate() { stop(); output = undefined; phase = 'idle'; page = 0; filter.replaceChildren(); search.value = ''; render(); }
  for (const input of Object.values(inputs)) input.onchange = () => { sameSource.checked = false; invalidate(); };
  sameSource.onchange = invalidate;
  get('cancel').onclick = invalidate;
  get('reset').onclick = () => { inputs.before.value = ''; inputs.after.value = ''; sameSource.checked = false; invalidate(); };
  get('compare').onclick = () => {
    const before = inputs.before.files?.[0], after = inputs.after.files?.[0];
    if (!before || !after || !sameSource.checked) return;
    invalidate();
    function fail(message: string) { stop(); phase = 'error'; error = message; render(); }
    try {
      worker = new Worker(new URL('./ifc.worker.ts', import.meta.url), {type:'module'});
      worker.onmessage = e => {
        if (e.data.type === 'phase') phase = e.data.phase;
        if (e.data.type === 'comparison') { output = e.data.output; phase = 'done'; stop(); }
        if (e.data.type === 'error') return fail(e.data.message);
        render();
      };
      worker.onerror = () => fail(t('本机 IFC 读取进程中断。','Local IFC reader stopped.'));
      worker.postMessage({type:'compare',before,after,wasmPath:new URL('./wasm/',location.href).href}); phase = 'before'; render();
    } catch (e) { fail(String(e)); }
  };
  get('export').onclick = async () => {
    const data = output;
    if (!data) return;
    const {versionDiffCsv} = await import('./version-diff.ts');
    const csv = versionDiffCsv(data.diff, {before:data.assets.before.modelVersion, after:data.assets.after.modelVersion});
    download(csv, 'text/csv;charset=utf-8','ifc-version-differences.csv');
  };
  get('assets').onclick = () => { if (output) download(JSON.stringify(output.assets), 'application/json','ifc-asset-revisions.json'); };
  picker.onchange = totals; filter.onchange = search.oninput = () => { page = 0; rows(); };
  get('prev').onclick = () => { page--; rows(); }; get('next').onclick = () => { page++; rows(); };
  get('close').onclick = () => panel.close(); panel.onclose = () => { if (worker) invalidate(); };
  window.addEventListener('bright-language-changed', () => { if (panel.open) render(); });
  return { open() { render(); if (!panel.open) panel.showModal(); } };
}
