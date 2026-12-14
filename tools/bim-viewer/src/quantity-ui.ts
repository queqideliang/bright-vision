import type { BimComponent } from './model.ts';
import { createQuantityIndex, indexIfcFields, ifcFieldTotal, ifcFieldCsv, quantityCsv, quantityFileRevision, QUANTITY_KEYS, spreadsheetText } from './quantities.ts';
import type { IfcQuantityField, QuantityIndex, QuantityRow, QuantityMode } from './quantities.ts';
import { getLanguage, locale, tr } from './i18n.ts';
import './quantity-ui.css';

export interface QuantityContext {
  file: File | null;
  projectGlobalId?: string;
  modelName: string;
  ifcSource?: boolean;
  quantitySnapshotsExported?: boolean;
  all: readonly BimComponent[];
  filtered: readonly BimComponent[];
  selected: readonly BimComponent[];
  filterDescription: string;
  filtering: boolean;
}

const PAGE_SIZE = 50;
const labels = { length: '长度', area: '面积', volume: '体积' } as const;
const units = { length: 'm', area: 'm²', volume: 'm³' } as const;

function text(tag: string, value: string, className?: string): HTMLElement {
  const node = document.createElement(tag);
  node.textContent = value;
  if (className) node.className = className;
  return node;
}

/** The table uses source parameters only. Render at most one page of DOM rows. */
export class QuantityPanel {
  private readonly root: HTMLElement;
  private readonly getContext: () => QuantityContext;
  private readonly focus: (ids: readonly string[]) => void;
  private readonly notify: (message: string) => void;
  private readonly scope: HTMLSelectElement;
  private readonly mode: HTMLSelectElement;
  private readonly fieldSelect: HTMLSelectElement;
  private ifcFields = new Map<string, IfcQuantityField>();
  private readonly exportButton: HTMLButtonElement;
  private exporting = false;
  private readonly copyButton: HTMLButtonElement;
  private readonly previous: HTMLButtonElement;
  private readonly next: HTMLButtonElement;
  private rows: QuantityRow[] = [];
  private summary: QuantityRow | null = null;
  private page = 0;
  private cachedComponents: readonly BimComponent[] | null = null;
  private cachedMode = '';
  private cachedLanguage = '';
  private cachedModel: readonly BimComponent[] | null = null;
  private index: QuantityIndex | null = null;

  constructor(root: HTMLElement, getContext: () => QuantityContext,
    focus: (ids: readonly string[]) => void, notify: (message: string) => void) {
    this.root = root;
    this.getContext = getContext;
    this.focus = focus;
    this.notify = notify;
    root.innerHTML = `
      <div class="quantity-filters">
        <label class="tool-field"><span id="quantity-scope-label"></span><select id="quantity-scope"><option value="filtered"></option><option value="selection"></option></select></label>
        <label class="tool-field"><span id="quantity-mode-label"></span><select id="quantity-mode"><option value="component"></option><option value="category"></option><option value="level"></option></select></label>
        <button id="quantity-export" class="primary" type="button"></button>
      </div>
      <label id="quantity-ifc-label" class="tool-field" hidden><span id="quantity-ifc-caption"></span><select id="quantity-ifc-field"></select></label>
      <p id="quantity-range" class="tool-note"></p>
      <div id="quantity-totals" class="quantity-totals" aria-live="polite"></div>
      <p id="quantity-coverage" class="tool-note"></p>
      <p id="quantity-missing" class="quantity-message" hidden></p>
      <div class="quantity-table-scroll" tabindex="0"><table class="quantity-table"><thead id="quantity-head"></thead><tbody id="quantity-body"></tbody></table></div>
      <div class="quantity-pages"><button id="quantity-previous" class="quiet" type="button"></button><span id="quantity-page" role="status"></span><button id="quantity-next" class="quiet" type="button"></button><button id="quantity-copy" class="quiet" type="button" disabled></button></div>
      <p id="quantity-source" class="tool-note"></p>`;
    this.scope = this.find('quantity-scope');
    this.mode = this.find('quantity-mode');
    this.fieldSelect = this.find('quantity-ifc-field');
    this.fieldSelect.onchange = () => { this.page = 0; this.refresh(); };
    this.exportButton = this.find('quantity-export');
    this.copyButton = this.find('quantity-copy');
    this.copyButton.onclick = () => this.copyPage();
    this.previous = this.find('quantity-previous');
    this.next = this.find('quantity-next');
    this.scope.onchange = this.mode.onchange = () => { this.page = 0; this.refresh(); };
    this.previous.onclick = () => { this.page--; this.renderRows(); };
    this.next.onclick = () => { this.page++; this.renderRows(); };
    this.exportButton.onclick = () => this.download();
  }

  private find<T extends HTMLElement = HTMLElement>(id: string): T {
    return this.root.querySelector<T>(`#${id}`)!;
  }

  private selectedComponents(context: QuantityContext): readonly BimComponent[] {
    return this.scope.value === 'selection' ? context.selected : context.filtered;
  }

  private scopeLabel(context: QuantityContext): string {
    const range = this.scope.value === 'selection' ? tr('当前选择') : context.filterDescription;
    return `${range} · ${tr('涉及来源的整体量，未按楼层拆分')}`;
  }

  refresh(): void {
    const context = this.getContext();
    const components = this.selectedComponents(context);
    const language = getLanguage();
    const mode = this.mode.value as QuantityMode;
    if (context.all !== this.cachedModel) {
      this.index = createQuantityIndex(context.all);
      this.ifcFields = context.ifcSource ? indexIfcFields(context.all) : new Map();
      this.fieldSelect.replaceChildren(new Option('', ''));
      for (const [id, { definition: q }] of this.ifcFields) {
        const method = q.measurementMethod ? ' · ' + q.measurementMethod : '';
        this.fieldSelect.add(new Option(q.group + '.' + q.name + ' (' + units[q.metric] + ')' + method, id));
      }
      this.cachedModel = context.all;
      this.cachedComponents = null;
    }
    if (components !== this.cachedComponents || mode !== this.cachedMode || language !== this.cachedLanguage) {
      this.rows = this.index!.buildRows(components, mode, language);
      this.summary = this.index!.summarize(components, language);
      this.cachedComponents = components;
      this.cachedMode = mode;
      this.cachedLanguage = language;
      this.page = 0;
    }
    this.find('quantity-scope-label').textContent = tr('量表范围');
    this.find('quantity-mode-label').textContent = tr('分组方式');
    this.find('quantity-ifc-label').hidden = !context.ifcSource;
    this.find('quantity-ifc-caption').textContent = tr('IFC 数量字段');
    this.fieldSelect.options[0]!.textContent = tr('构件计数');
    this.scope.options[0]!.textContent = tr('当前筛选');
    this.scope.options[1]!.textContent = tr('当前选择');
    this.mode.options[0]!.textContent = tr('按构件');
    this.mode.options[1]!.textContent = tr('按类别');
    this.mode.options[2]!.textContent = tr('按楼层');
    this.exportButton.textContent = tr('导出 CSV');
    this.copyButton.textContent = tr('复制本页');
    this.previous.textContent = tr('上一页');
    this.next.textContent = tr('下一页');
    this.root.setAttribute('aria-busy', String(context.filtering));
    this.copyButton.disabled = !this.rows.length || context.filtering;
    this.exportButton.disabled = this.copyButton.disabled || this.exporting;
    this.find('quantity-range').textContent = context.filtering ? tr('正在更新筛选结果，请稍候…')
      : tr('范围：{0}。显示操作不裁剪计量几何；“当前选择”随选中对象变化。', { '0': this.scopeLabel(context) });
    const summary = this.summary!;
    this.find('quantity-coverage').textContent = tr('{0} 个计量对象 · {1} 条模型记录 · 合并 {2} 条重复来源记录', {
      '0': summary.count.toLocaleString(locale()), '1': summary.recordCount.toLocaleString(locale()),
      '2': summary.duplicateSources.toLocaleString(locale()),
    });
    const totals = this.find('quantity-totals');
    if (context.ifcSource) {
      const elements = components.filter(c => c.ifcIsElement).length;
      const spatial = components.filter(c => !c.ifcIsElement && /^Ifc(?:Site|Building|BuildingStorey|Space|SpatialZone|ExternalSpatialElement|Facility|FacilityPart)$/iu.test(c.category)).length;
      const other = components.length - elements - spatial;
      this.find('quantity-coverage').textContent += language === 'en'
        ? ' · Elements ' + elements + ' / Spatial ' + spatial + ' / Other ' + other
        : ' · 实体 ' + elements + ' / 空间 ' + spatial + ' / 其他 ' + other;
    }
    totals.replaceChildren();
    const field = this.ifcFields.get(this.fieldSelect.value);
    for (const key of field ? [field.definition.metric] : context.ifcSource ? [] : QUANTITY_KEYS) {
      const metric = field ? ifcFieldTotal(field, summary.componentIds) : summary.metrics[key];
      const block = text('div', '', 'quantity-total');
      block.dataset.metric = key;
      block.append(text('span', `${field?.definition.name ?? tr(labels[key])} (${units[key]})`),
        text('strong', this.value(metric.value), 'quantity-total-value'),
        text('small', tr('有效 {0} / {1}', { '0': metric.available, '1': summary.count })));
      block.title = this.metricStatus(metric, !!field);
      totals.append(block);
    }
    const notice = this.find('quantity-missing');
    const noSnapshots = components.length > 0 && components.every(component => !component.quantitySnapshot && !component.quantityIssue);
    const omitted = context.quantitySnapshotsExported === false && noSnapshots;
    this.find('quantity-source').textContent = context.ifcSource
      ? (field ? 'IFC · ' + field.definition.group + '.' + field.definition.name : tr('来源：IFC 构件记录。当前量表统计对象数，点击名称可定位构件。'))
      : omitted
      ? tr('来源：模型构件记录。点击名称定位构件。')
      : tr('来源：Revit 实例参数，采用其原始计量口径；本表不计算地区规则扣减。点击名称定位构件。');
    const anyMissing = QUANTITY_KEYS.some(key => summary.metrics[key].available < summary.count || summary.metrics[key].overflow);
    notice.hidden = !components.length || !anyMissing;
    if (context.ifcSource) {
      notice.hidden = !components.length;
      notice.textContent = field ? tr('仅合计所选实例数量字段中单位可换算的有效值；未知或缺失值不计入合计，未使用几何推算。')
        : this.ifcFields.size ? tr('当前统计构件数。选择 IFC 数量字段可查看原始值、单位及合计。') : tr('此模型未读取到可选的实例长度、面积或体积字段；其余数量请查看属性。');
    } else if (omitted) {
      notice.textContent = tr('此次导出未包含工程量，当前仅统计构件数。需要工程量时，请在 Revit 导出设置中勾选“导出完整工程属性与工程量（高级）”，再重新导出。');
    } else if (noSnapshots && context.quantitySnapshotsExported === undefined) {
      notice.textContent = tr('此模型包没有计量快照，当前仅统计对象数。请用 BV 1.4.0 或更新插件重新导出；缺失量不会按零计算。');
    } else {
      notice.textContent = tr('部分指标缺失、无效或不可读取，合计只包含有效值。将鼠标停在数值上可查看覆盖情况。');
    }
    this.renderRows();
  }

  private value(value: number | null): string {
    if (value !== null && value !== 0 && Math.abs(value) < 0.000001) return value.toExponential();
    return value === null ? '—' : value.toLocaleString(locale(), { maximumFractionDigits: 6 });
  }

  private metricStatus(metric: QuantityRow['metrics']['length'], ifcField: boolean): string {
    if (metric.overflow) return tr('数值合计超出可表示范围，请缩小筛选范围。');
    const message = ifcField ? '有效 {0} · 缺失 {1} · 无效 {2} · 单位不可换算 {3}' : '有效 {0} · 缺失 {1} · 无效 {2} · 读取失败 {3}';
    return tr(message, {
      '0': metric.available, '1': metric.missing, '2': metric.invalid, '3': metric.unavailable,
    });
  }

  private renderRows(): void {
    const pages = Math.max(1, Math.ceil(this.rows.length / PAGE_SIZE));
    this.page = Math.max(0, Math.min(this.page, pages - 1));
    const header = document.createElement('tr');
    for (const label of ['构件 / 分组', '类别', '楼层', '计量对象']) {
      const th = text('th', tr(label)); th.setAttribute('scope', 'col'); header.append(th);
    }
    const field = this.ifcFields.get(this.fieldSelect.value);
    const keys = field ? [field.definition.metric] : this.getContext().ifcSource ? [] : QUANTITY_KEYS;
    for (const key of keys) {
      const th = text('th', `${field?.definition.name ?? tr(labels[key])} (${units[key]})`); th.setAttribute('scope', 'col'); header.append(th);
    }
    if (field) header.append(text('th', tr('有效 / 构件数')));
    const showRaw = field && this.mode.value === 'component';
    if (showRaw) header.append(text('th', tr('原始值')), text('th', tr('原始单位')));
    this.find('quantity-head').replaceChildren(header);
    const body = this.find('quantity-body');
    body.replaceChildren();
    for (const row of this.rows.slice(this.page * PAGE_SIZE, (this.page + 1) * PAGE_SIZE)) {
      const line = document.createElement('tr');
      line.dataset.key = row.key;
      const nameCell = document.createElement('td');
      const button = text('button', row.label, 'quantity-focus') as HTMLButtonElement;
      button.type = 'button';
      button.title = tr('定位 {0} 个计量对象', { '0': row.count });
      button.onclick = () => this.focus(row.componentIds);
      nameCell.append(button);
      if (row.duplicateSources) nameCell.append(text('small', tr('已合并 {0} 条重复记录', { '0': row.duplicateSources }), 'quantity-duplicate'));
      line.append(nameCell, text('td', row.category), text('td', row.level), text('td', row.count.toLocaleString(locale())));
      for (const key of keys) {
        const total = field ? ifcFieldTotal(field, row.componentIds) : row.metrics[key];
        const cell = text('td', this.value(total.value), 'quantity-number');
        cell.dataset.metric = key;
        cell.title = this.metricStatus(total, !!field);
        line.append(cell);
        if (field) line.append(text('td', total.available + ' / ' + row.count));
      }
      if (showRaw) {
        const raw = field.values.get(row.componentIds[0]!);
        line.append(text('td', String(raw?.rawValue ?? '—')), text('td', raw?.sourceUnit ?? '—'));
      }
      body.append(line);
    }
    if (!this.rows.length) {
      const row = document.createElement('tr');
      const empty = text('td', tr(this.scope.value === 'selection' ? '请先选择要统计的构件。' : '当前筛选没有构件。')) as HTMLTableCellElement;
      empty.colSpan = header.cells.length; empty.className = 'quantity-empty'; row.append(empty); body.append(row);
    }
    this.previous.disabled = this.page === 0;
    this.next.disabled = this.page >= pages - 1;
    this.find('quantity-page').textContent = tr('第 {0} / {1} 页 · 共 {2} 行', {
      '0': this.page + 1, '1': pages, '2': this.rows.length.toLocaleString(locale()),
    });
  }

  private async copyPage(): Promise<void> {
    if (!this.rows.length || this.getContext().filtering) return;
    // Use the visible page and its translated headers, units and missing-value markers.
    const table = this.root.querySelector<HTMLTableElement>('.quantity-table')!;
    const lines = Array.from(table.rows, row => Array.from(row.cells, cell => {
      const label = cell.querySelector('button')?.textContent ?? cell.textContent ?? '';
      const value = spreadsheetText(label);
      const singleLine = value.replace(/[\r\n\t]+/g, ' ');
      return singleLine.includes('"') ? `"${singleLine.replaceAll('"', '""')}"` : singleLine;
    }).join('\t'));
    try {
      await navigator.clipboard.writeText(lines.join('\r\n'));
      this.notify(tr('已复制本页 {0} 行，可粘贴到电子表格。', { '0': lines.length - 1 }));
    } catch {
      this.notify(tr('浏览器未允许复制。可选择表格后手动复制，或导出 CSV。'));
    }
  }

  private async download(): Promise<void> {
    const context = this.getContext();
    if (this.exporting || context.filtering) return;
    this.refresh();
    if (!this.rows.length) return;
    this.exporting = true;
    this.exportButton.disabled = true;
    try {
      const language = getLanguage();
      const mode = this.mode.value as QuantityMode;
      const scope = this.scopeLabel(context);
      const fieldId = this.fieldSelect.value;
      const ids = this.selectedComponents(context).map(component => component.id);
      let revision: string | undefined;
      if (context.file) {
        this.notify(language === 'en' ? 'Verifying model digest…' : '正在核对模型摘要…');
        revision = await quantityFileRevision(context.file);
        const latest = this.getContext();
        const selected = this.selectedComponents(latest);
        if (context.file !== latest.file || context.all !== latest.all || latest.filtering || language !== getLanguage()
            || scope !== this.scopeLabel(latest) || mode !== this.mode.value || fieldId !== this.fieldSelect.value
            || selected.length !== ids.length || selected.some((component, i) => component.id !== ids[i])) {
          this.notify(getLanguage() === 'en' ? 'Model or scope changed. Export again.' : '模型或统计范围已变化，请重新导出。');
          return;
        }
      }
      const globalIds = new Map<string, string>();
      if (context.ifcSource) {
        for (const component of context.all) {
          const value = component.properties.IFC?.GlobalId;
          if (typeof value === 'string' && value) globalIds.set(component.id, value);
        }
      }
      const exportContext = { language, modelName: context.modelName, globalIds, revision,
        fileName: context.file?.name, projectGlobalId: context.projectGlobalId,
        scope, mode, quantitySnapshotsExported: context.quantitySnapshotsExported, ifcSource: context.ifcSource };
      const field = this.ifcFields.get(fieldId);
      const csv = field ? ifcFieldCsv(this.rows, this.summary!, field, exportContext) : quantityCsv(this.rows, exportContext);
      const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
      const link = document.createElement('a');
      const name = context.modelName.replace(/[<>:"/\\|?*\u0000-\u001f]/g, '_').slice(0, 100) || 'model';
      link.download = `${name}-quantities.csv`; link.href = url; document.body.append(link); link.click(); link.remove();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
      this.notify(tr('已导出当前范围的量表 CSV。'));
    } catch {
      this.notify(tr('量表导出未完成，请缩小筛选范围后重试。'));
    } finally {
      this.exporting = false;
      this.exportButton.disabled = !this.rows.length || this.getContext().filtering;
    }
  }

  clear(): void {
    this.ifcFields.clear();
    this.copyButton.disabled = true;
    this.rows = []; this.summary = null; this.cachedComponents = null; this.cachedModel = null; this.index = null; this.page = 0;
    for (const id of ['quantity-body', 'quantity-totals']) this.find(id).replaceChildren();
  }
}
