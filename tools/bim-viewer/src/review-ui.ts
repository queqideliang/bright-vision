// Copyright 2026 BRIGHT VISION. Licensed under Apache-2.0; see ../LICENSE.
import type { BimModel } from './model.ts';
import {
  defaultReviewOptions, parseRequiredPropertyRules, reviewModelAsync, reviewCsv, reviewJson,
  REVIEW_CATEGORY_LABELS, reviewRuleStatus, reviewPdfData,
} from './review.ts';
import type { ReviewCategory, ReviewOptions, ReviewReport } from './review.ts';
import './review.css';
import { workbenchParentPath } from './workbench-entry.ts';

export interface ReviewPanelContext {
  getModel: () => BimModel | null;
  onLocate: (ids: string[]) => void;
  notify: (message: string) => void;
}

const PAGE_SIZE = 40;
function element<K extends keyof HTMLElementTagNameMap>(tag: K, value = '', className = '', owner: Document = document): HTMLElementTagNameMap[K] {
  const node = owner.createElement(tag); node.textContent = value;
  if (className) node.className = className;
  return node;
}
function button(value: string): HTMLButtonElement {
  const node = element('button', value); node.type = 'button'; return node;
}
function label(value: string, control: HTMLElement): HTMLLabelElement {
  const node = element('label', '', 'review-field'); node.append(element('span', value), control); return node;
}

/** The panel owns only review state. It never mutates model data or sends it to a service. */
export class ReviewPanel {
  private readonly root: HTMLElement;
  private readonly context: ReviewPanelContext;
  private readonly modelLabel = element('p', '', 'review-model');
  private readonly checkNames = element('input');
  private readonly checkClassification = element('input');
  private readonly classificationScope = element('input');
  private readonly checkFile = element('input');
  private readonly profile = element('select');
  private readonly propertyRules = element('textarea');
  private readonly run = button('运行审核');
  private readonly status = element('p', '', 'review-status');
  private readonly summary = element('div', '', 'review-summary');
  private readonly category = element('select');
  private readonly search = element('input');
  private readonly issues = element('div', '', 'review-issues');
  private readonly previous = button('上一页');
  private readonly next = button('下一页');
  private readonly pageLabel = element('span');
  private readonly csv = button('导出 CSV');
  private readonly json = button('导出 JSON');
  private readonly print = button('打印 / PDF');
  private readonly preview = button('预览审核报告');
  private readonly pdf = button('下载 PDF 报告');
  private exporting: ReviewReport | null = null;
  private report: ReviewReport | null = null;
  private currentModel: BimModel | null = null;
  private generation = 0;
  private running = false;
  private page = 0;

  constructor(container: HTMLElement, context: ReviewPanelContext) {
    this.root = container; this.context = context;
    container.classList.add('review-panel');
    const defaults = defaultReviewOptions();
    this.checkNames.type = this.checkClassification.type = this.checkFile.type = 'checkbox';
    this.checkNames.checked = defaults.checkNames;
    this.classificationScope.value = '*';
    this.classificationScope.disabled = true;
    this.classificationScope.maxLength = 2048;
    this.classificationScope.placeholder = '例如 IfcWall,IfcDoor；* 表示全部';
    this.propertyRules.rows = 5; this.propertyRules.maxLength = 100_000;
    this.propertyRules.placeholder = 'IfcWall | Pset_WallCommon | FireRating\n墙 | 约束 | 底部约束';
    this.propertyRules.spellcheck = false;
    this.status.setAttribute('role', 'status');
    this.status.setAttribute('aria-live', 'polite');
    this.profile.add(new Option('交付审核（命名、Uniclass、EIR）','delivery'));
    this.profile.add(new Option('自定义信息审核','custom'));
    const deliveryNote = element('p','交付审核使用项目内置的 UK 文件命名、Uniclass 分类和 EIR 属性模板。','review-note');
    const settings = element('details', '', 'review-settings'); settings.open = true; settings.hidden = true;
    const classificationLabel = label('检查分类存在性（Classification 属性组，默认关闭）', this.checkClassification);
    settings.append(element('summary', '检查范围与规则'),
      label('检查构件名称非空且不含控制字符', this.checkNames), classificationLabel,
      label('分类检查适用类别（精确名称，逗号分隔）', this.classificationScope),
      element('p', '分类检查只验证是否提供值，不验证分类体系或完整 Uniclass 编码。', 'review-note'),
      label('必填属性规则：类别 | 属性组 | 属性名', this.propertyRules),
      element('p', '每行一条；类别可用逗号分隔，* 表示全部构件。按模型实际类别和属性组填写，留空即不检查。实例覆盖类型，类型覆盖族；0 和 false 不判为空。', 'review-note'),
      label('启用 UK 七段文件名结构检查（可选项目约定）', this.checkFile),
      element('p', '默认关闭。启用后仅检查七段结构和字符格式；不验证项目代码表或完整 ISO 19650 要求。', 'review-note'));
    const actions = element('div', '', 'review-actions'); actions.append(this.run, this.preview, this.pdf);
    const secondary = element('div', '', 'review-actions review-secondary'); secondary.append(this.csv, this.json, this.print);
    if (workbenchParentPath()) {
      const history = element('a','历史审核报告'); history.href = '/reports'; history.target = '_blank'; history.rel = 'noopener noreferrer';
      secondary.append(history);
    }
    this.category.append(element('option', '全部问题'));
    this.category.options[0]!.value = '';
    for (const [key, value] of Object.entries(REVIEW_CATEGORY_LABELS)) {
      const option = element('option', value); option.value = key; this.category.append(option);
    }
    this.category.setAttribute('aria-label', '问题类别');
    this.search.type = 'search'; this.search.placeholder = '搜索构件 ID、名称或字段';
    this.search.setAttribute('aria-label', '搜索审核问题');
    const filters = element('div', '', 'review-filters'); filters.append(this.category, this.search);
    const pages = element('div', '', 'review-pages'); pages.append(this.previous, this.pageLabel, this.next);
    container.replaceChildren(element('h3', '模型审核与报告'), this.modelLabel, label('审核方案', this.profile), deliveryNote, settings,
      actions, this.status, this.summary, secondary, filters, this.issues, pages);
    this.profile.onchange = () => {
      settings.hidden = this.profile.value !== 'custom';
      deliveryNote.hidden = !settings.hidden;
      this.invalidate('审核方案已切换，请运行审核。');
    };
    for (const control of [this.checkNames, this.checkClassification, this.checkFile, this.classificationScope, this.propertyRules])
      control.addEventListener('input', () => {
        this.classificationScope.disabled = !this.checkClassification.checked;
        this.invalidate('规则已更改，请运行审核。');
      });
    this.run.onclick = () => { void this.runReview(); };
    this.category.onchange = this.search.oninput = () => { this.page = 0; this.renderIssues(); };
    this.previous.onclick = () => { this.page--; this.renderIssues(); };
    this.next.onclick = () => { this.page++; this.renderIssues(); };
    this.csv.onclick = () => this.download('csv'); this.json.onclick = () => this.download('json');
    this.print.onclick = () => this.printReport();
    this.preview.onclick = () => this.printReport();
    this.pdf.onclick = () => { void this.downloadPdf(); };
    this.reset();
    this.refresh();
  }

  /** Called when the tool opens or the current model changes; never reruns a check implicitly. */
  refresh(): void {
    const model = this.context.getModel();
    if (model !== this.currentModel) {
      this.currentModel = model;
      this.invalidate(model ? '请选择适用规则，然后运行审核。' : '请先打开模型。');
    }
    this.modelLabel.textContent = model ? model.name + ' · ' + model.components.length.toLocaleString('zh-CN') + ' 条构件记录' : '尚未打开模型';
    this.updateActions();
  }

  /** Cancels an active run and releases its report. Project rule text stays editable for reuse. */
  reset(): void {
    this.currentModel = null; this.modelLabel.textContent = '尚未打开模型';
    this.invalidate('请先打开模型。');
  }

  private invalidate(message: string): void {
    this.generation++; this.running = false; this.report = null; this.page = 0;
    this.status.textContent = message; this.summary.replaceChildren(); this.renderIssues(); this.updateActions();
  }

  private readOptions(): ReviewOptions {
    if (this.profile.value === 'delivery') return {...defaultReviewOptions(), checkNames:false, delivery:true};
    return { checkNames: this.checkNames.checked, checkClassification: this.checkClassification.checked,
      classificationCategories: this.classificationScope.value.split(/[,，]/u),
      requiredProperties: parseRequiredPropertyRules(this.propertyRules.value), checkUkFileName: this.checkFile.checked };
  }

  private updateActions(): void {
    this.run.disabled = !this.currentModel || this.running;
    this.run.textContent = this.running ? '正在审核…' : '运行审核';
    for (const control of [this.csv, this.json, this.print, this.preview]) control.disabled = !this.report || this.running;
    this.pdf.disabled = !this.report || this.running || this.exporting === this.report;
    this.pdf.textContent = this.exporting && this.exporting === this.report ? '正在生成 PDF…' : '下载 PDF 报告';
    this.root.setAttribute('aria-busy', String(this.running));
  }

  private async runReview(): Promise<void> {
    this.refresh();
    const model = this.currentModel;
    if (!model) return;
    let options: ReviewOptions;
    try { options = this.readOptions(); } catch (error) {
      this.status.textContent = error instanceof Error ? error.message : '规则格式无效。'; return;
    }
    const generation = ++this.generation;
    this.running = true; this.report = null; this.summary.replaceChildren(); this.renderIssues(); this.updateActions();
    this.status.textContent = '正在逐构件审核…';
    try {
      const report = await reviewModelAsync(model, options,
        () => generation !== this.generation || this.context.getModel() !== model,
        (checked, total) => { if (generation === this.generation) this.status.textContent = '正在审核 ' + checked + ' / ' + total + ' 条构件记录…'; });
      if (generation !== this.generation || this.context.getModel() !== model) return;
      this.report = report; this.page = 0;
      const enabled = report.rules.filter(rule => rule.enabled);
      const checked = enabled.reduce((sum, rule) => sum + rule.checked, 0);
      const skipped = enabled.reduce((sum, rule) => sum + rule.notChecked, 0);
      this.status.textContent = enabled.length ? '已完成 ' + checked + ' 次规则检查，发现 ' + report.issues.length + ' 项问题，' + skipped + ' 项未检查。'
        : '未启用任何规则，本次未执行检查。';
      if (report.score !== undefined) this.status.textContent += ' 交付审核评分 '+report.score+' / 100。';
      this.renderSummary(); this.renderIssues();
    } catch (error) {
      if (generation === this.generation) this.status.textContent = error instanceof Error ? error.message : '审核未能完成。';
    } finally {
      if (generation === this.generation) { this.running = false; this.updateActions(); }
    }
  }

  private renderSummary(): void {
    this.summary.replaceChildren();
    for (const rule of this.report?.rules ?? []) {
      const block = element('div', '', 'review-rule-result');
      block.append(element('strong', rule.label), element('span', reviewRuleStatus(rule), 'review-rule-status'),
        element('p', '范围：' + rule.scope, 'review-note'),
        element('p', '适用 ' + rule.applicable + ' · 已检查 ' + rule.checked + ' · 通过 ' + rule.passed + ' · 失败 ' + rule.failed + ' · 未检查 ' + rule.notChecked));
      if (rule.note) block.append(element('p', rule.note, 'review-note'));
      this.summary.append(block);
    }
  }

  private renderIssues(): void {
    const search = this.search.value.trim().toLocaleLowerCase();
    const category = this.category.value as ReviewCategory | '';
    const rows = this.report?.issues.filter(issue => (!category || issue.category === category)
      && (!search || [issue.componentName, ...issue.componentIds, issue.componentCategory, issue.field, issue.actual].join(' ').toLocaleLowerCase().includes(search))) ?? [];
    const pages = Math.max(1, Math.ceil(rows.length / PAGE_SIZE));
    this.page = Math.max(0, Math.min(this.page, pages - 1)); this.issues.replaceChildren();
    for (const issue of rows.slice(this.page * PAGE_SIZE, (this.page + 1) * PAGE_SIZE)) {
      const card = element('article', '', 'review-issue');
      card.append(element('span', REVIEW_CATEGORY_LABELS[issue.category]+(issue.severity ? ' · '+(issue.severity === 'WARNING' ? '警告' : '错误') : ''), 'review-issue-category'), element('h4', issue.field));
      const focus = button(issue.componentName || issue.componentIds.join('、') || '文件');
      focus.className = 'review-locate'; focus.disabled = !issue.componentIds.length;
      focus.title = issue.componentIds.length ? '定位构件 ' + issue.componentIds.join('、') : '文件级规则，无构件可定位';
      focus.onclick = () => { if (this.getCurrentReport()) this.context.onLocate([...issue.componentIds]); };
      card.append(focus, element('p', issue.componentIds.length ? '构件 ID：' + issue.componentIds.join('、') + ' · ' + issue.componentCategory : '文件级问题，无构件定位', 'review-note'));
      const details = element('dl');
      for (const [key, value] of [['实测值', issue.actual], ['期望', issue.expected], ['修正建议', issue.suggestion]])
        details.append(element('dt', key), element('dd', value));
      card.append(details); this.issues.append(card);
    }
    if (!rows.length) this.issues.append(element('p', this.report ? '当前筛选没有问题；检查范围与未检查项见上方。' : '运行审核后，在这里查看并定位问题。', 'review-note'));
    this.previous.disabled = this.page === 0; this.next.disabled = this.page >= pages - 1;
    this.pageLabel.textContent = (this.page + 1) + ' / ' + pages + ' 页 · ' + rows.length + ' 项';
  }

  private getCurrentReport(): ReviewReport | null {
    if (this.context.getModel() !== this.currentModel) { this.refresh(); this.context.notify('模型已更换，请重新运行审核。'); return null; }
    return this.report;
  }

  private async downloadPdf(): Promise<void> {
    const report = this.getCurrentReport();
    if (!report || this.exporting === report) return;
    if (window.localBim || !['https:', 'http:'].includes(location.protocol) || location.pathname !== '/bim-viewer/index.html') {
      this.context.notify('独立查看器请使用“打印 / PDF”，在浏览器中选择另存为 PDF。'); return;
    }
    this.exporting = report; this.updateActions();
    try {
      const url = new URL('/review-report/export.mjs', location.origin);
      const {downloadReviewPdf} = await import(/* @vite-ignore */ url.href);
      if (report !== this.getCurrentReport()) return;
      await downloadReviewPdf(reviewPdfData(report));
      this.context.notify('已生成 PDF 审核报告。');
    } catch {
      this.context.notify('PDF 文件未能生成。可点“预览审核报告”后打印并另存为 PDF。');
    } finally {
      if (this.exporting === report) this.exporting = null;
      this.updateActions();
    }
  }

  private download(format: 'csv' | 'json'): void {
    const report = this.getCurrentReport(); if (!report) return;
    try {
      const content = format === 'csv' ? reviewCsv(report) : reviewJson(report);
      const url = URL.createObjectURL(new Blob([content], { type: format === 'csv' ? 'text/csv;charset=utf-8' : 'application/json;charset=utf-8' }));
      const link = element('a'); link.href = url;
      link.download = report.modelName.replace(/[<>:"/\\|?*\u0000-\u001f]/gu, '_').slice(0, 100) + '-模型审核.' + format;
      this.root.append(link); link.click(); link.remove(); setTimeout(() => URL.revokeObjectURL(url), 30_000);
      this.context.notify('已导出完整审核报告，含所有问题与规则范围。');
    } catch (error) { this.context.notify(error instanceof Error ? error.message : '报告导出失败。'); }
  }

  private printReport(): void {
    const report = this.getCurrentReport(); if (!report) return;
    if (report.issues.length > 10_000) { this.context.notify('报告超过 10,000 项，浏览器打印内容过多。请导出完整 CSV 或 JSON 报告。'); return; }
    let popup: Window | null;
    try { popup = window.open('about:blank', '_blank'); }
    catch { this.context.notify('当前环境不允许打开打印窗口，请改用 CSV 或 JSON 导出。'); return; }
    if (!popup) { this.context.notify('打印窗口未打开，请允许本站弹出窗口后重试。'); return; }
    // No untrusted HTML, external assets, scripts, links, or retained opener.
    popup.opener = null;
    const doc = popup.document; doc.documentElement.lang = 'zh-CN';
    const title = element('title', '模型审核 · ' + report.modelName, '', doc);
    const charset = element('meta', '', '', doc); charset.setAttribute('charset', 'utf-8');
    const policy = element('meta', '', '', doc); policy.httpEquiv = 'Content-Security-Policy';
    policy.content = "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'";
    const style = element('style', PRINT_CSS, '', doc); doc.head.replaceChildren(charset, policy, title, style);
    const node = <K extends keyof HTMLElementTagNameMap>(tag: K, value = '') => element(tag, value, '', doc);
    const print = node('button', '打印 / 另存为 PDF'); print.type = 'button'; print.onclick = () => popup.print();
    const instructions = node('p', '点击打印，在浏览器中选择“另存为 PDF”。报告包含全部问题，不受面板筛选影响。'); instructions.className = 'print-controls';
    print.className = 'print-controls';
    const body: HTMLElement[] = [print, instructions, node('h1', '模型审核报告'), node('p', report.modelName),
      node('p', '检查时间：' + report.checkedAt + ' · 构件记录数：' + report.totalComponents), node('p', report.scopeNote)];
    if (report.score !== undefined) body.push(node('p','交付审核评分：'+report.score+' / 100'));
    const table = node('table'); const header = node('tr');
    for (const text of ['规则 / 范围', '状态', '适用', '已检查', '通过', '失败', '未检查']) header.append(node('th', text));
    const head = node('thead'); head.append(header); const tableBody = node('tbody');
    for (const rule of report.rules) {
      const row = node('tr');
      for (const value of [rule.label + ' / ' + rule.scope + (rule.note ? '\n' + rule.note : ''), reviewRuleStatus(rule), rule.applicable, rule.checked, rule.passed, rule.failed, rule.notChecked]) row.append(node('td', String(value)));
      tableBody.append(row);
    }
    table.append(head, tableBody); body.push(node('h2', '检查范围与结果'), table, node('h2', '问题清单（' + report.issues.length + ' 项）'));
    for (const [index, issue] of report.issues.entries()) {
      const article = node('article'); article.append(node('h3', (index + 1) + '. ' + REVIEW_CATEGORY_LABELS[issue.category] + ' · ' + issue.field + (issue.severity === 'WARNING' ? '（警告）' : '')),
        node('p', issue.componentName + ' · ' + (issue.componentIds.length ? '构件 ID：' + issue.componentIds.join('、') : '文件级问题')),
        node('p', '实测值：' + issue.actual), node('p', '期望：' + issue.expected), node('p', '修正建议：' + issue.suggestion)); body.push(article);
    }
    if (!report.issues.length) body.push(node('p', '当前已启用规则未发现问题；未启用或未适用的检查不代表通过。'));
    doc.body.replaceChildren(...body); popup.focus();
  }
}

const PRINT_CSS = 'body{font:12px/1.55 system-ui,"Microsoft YaHei","Noto Sans CJK SC",sans-serif;color:#172d43;margin:24px;overflow-wrap:anywhere}h1{font-size:24px}h2{font-size:18px;margin-top:24px}h3{font-size:14px}table{border-collapse:collapse;width:100%;table-layout:fixed}th,td{border:1px solid #ccd6df;padding:6px;text-align:left;vertical-align:top;white-space:pre-wrap}th:first-child,td:first-child{width:40%}article{border-bottom:1px solid #ccd6df;padding:8px 0;break-inside:avoid}p{white-space:pre-wrap}button{padding:10px 18px;cursor:pointer}@page{size:A4;margin:16mm}@media print{body{margin:0}.print-controls{display:none}thead{display:table-header-group}tr{break-inside:avoid}}';
