import type { BimModel } from './model.ts';
import { getLanguage, tr } from './i18n.ts';
import { VIM_EXPORT_DEFAULT_MAX_BYTES, VIM_EXPORT_LIMITS, vimByteLabel, VimOutputLimitError } from './vim-buffers.ts';
import { estimateVimExportMemory } from './vim-export-capacity.ts';
import { modelForPropertyTransport } from './property-store.ts';
import type { VimExportPartsResult } from './export-vim.ts';
import './vim-export.css';

const text = (zh: string, en: string) => getLanguage() === 'en' ? en : zh;
const chineseWarnings: Readonly<Record<string, string>> = {
  'Some level elevations are unavailable; their numeric VIM elevation is a zero placeholder with an explicit status parameter.': '部分楼层标高缺失，VIM 的标高数字使用零占位；请结合 BV.ElevationStatus 状态核对，不要将占位当成真实标高。',
  'Some records of the same source object disagree on classification; the first display classification is used and all source properties are preserved separately.': '同一来源构件的部分记录分类不一致。显示分类采用首条记录，全部来源属性另行保留，请对照原模型核对。',
  'Some components have no native Revit identity; BV scene identity is retained instead.': '部分构件没有原生 Revit 标识，已保留 BV 场景标识。',
  'VIM preview exports base material color and opacity. Texture images are embedded as assets, but texture bindings and procedural appearance are not converted.': '首版导出基础材质颜色和透明度。贴图图片作为资产保留，但没有转换材质贴图绑定和程序化外观。',
  'Some world transforms lose more than 1 mm or equivalent matrix precision when stored in VIM float32.': '部分构件变换写入 VIM 的浮点数据时损失超过 1 mm 或相当的矩阵精度，请核对位置和尺寸。',
  'BV supplemental metadata is embedded as JSON assets; native VIM system, space and drawing relationships are not reconstructed.': 'BV 附加信息作为 JSON 元数据保留，尚未重建 VIM 原生的系统、空间和图纸关系。',
  'The drawing index is preserved, but source DWG drawing attachments are not embedded in this VIM export.': '已保留图纸清单，但本次 VIM 导出不包含源 DWG 图纸附件。',
  'This VIM contains the complete loaded BV snapshot, not the complete original Revit document.': '本文件包含全部已加载的 BV 快照，不能代表完整的原始 Revit 工程。',
  'Family and type organizational records are synthetic per source object because native type identities are not guaranteed by the BV ZIP contract.': '族和类型采用按来源构件创建的组织记录，不能视为已恢复 Revit 原生类型身份。',
  'A nonstandard texture asset path was omitted.': '一个不符合约定的贴图资产路径已跳过。',
};
const warningText = (warning: string): string => getLanguage() === 'zh' ? chineseWarnings[warning] ?? warning : tr(warning);
type Result = VimExportPartsResult;
const capacityKey = 'bright-vision.vim-output-capacity.v1';

/** Owns one export job. No model buffers are transferred out of the live viewer. */
export class VimExportUI {
  private dialog = document.createElement('dialog');
  private worker: Worker | null = null;
  private url: string | null = null;
  private source: BimModel | null = null;
  private result: Omit<Result, 'parts'> | null = null;
  private outputLimit = VIM_EXPORT_DEFAULT_MAX_BYTES;
  private preparing = false;
  private generation = 0;
  private error = '';
  private cancelled = false;
  private get = <T extends HTMLElement>(id: string) => this.dialog.querySelector<T>(`#vim-${id}`)!;

  constructor(private button: HTMLButtonElement, private getModel: () => BimModel | null) {
    try { const stored = Number(localStorage.getItem(capacityKey)); if (VIM_EXPORT_LIMITS.some(value => value === stored)) this.outputLimit = stored; } catch { /* Use the default for this session. */ }
    this.dialog.id = 'vim-export-dialog';
    this.dialog.setAttribute('aria-labelledby', 'vim-title');
    this.dialog.innerHTML = `<div class="dialog-heading"><h2 id="vim-title"></h2><button id="vim-close" class="icon-button">×</button></div>
      <div class="vim-export-content"><p id="vim-scope"></p><p id="vim-boundary" class="tool-note"></p><p id="vim-memory" class="tool-note"></p>
      <label class="tool-field"><span id="vim-unit-label"></span><select id="vim-unit"><option value="unknown">—</option><option value="m">m</option><option value="mm">mm</option><option value="ft">ft</option></select></label>
      <label class="tool-field"><span id="vim-capacity-label"></span><select id="vim-capacity">${VIM_EXPORT_LIMITS.map(value => `<option value="${value}">${vimByteLabel(value)}</option>`).join('')}</select></label>
      <p id="vim-status" role="status" aria-live="polite"></p><progress id="vim-progress" hidden></progress>
      <ul id="vim-warnings" hidden></ul><div class="vim-export-actions"><button id="vim-generate" class="primary"></button><button id="vim-cancel" class="quiet" hidden></button><a id="vim-save" class="primary" hidden></a></div></div>`;
    document.body.append(this.dialog);
    button.onclick = () => this.open();
    this.get('close').onclick = () => this.reset();
    this.get('cancel').onclick = () => { this.stop(); this.cancelled = true; this.refresh(); };
    this.dialog.addEventListener('cancel', event => { event.preventDefault(); this.reset(); });
    this.get('generate').onclick = () => this.generate();
    this.get('unit').onchange = () => this.refresh();
    this.get('capacity').onchange = () => {
      const selected = Number(this.get<HTMLSelectElement>('capacity').value);
      if (VIM_EXPORT_LIMITS.some(value => value === selected)) {
        this.outputLimit = selected; try { localStorage.setItem(capacityKey, String(selected)); } catch { /* Current session still works. */ }
      }
      this.refresh();
    };
    this.refresh();
  }

  refresh(): void {
    this.button.textContent = text('导出 VIM', 'Export VIM');
    this.get('title').textContent = text('导出 VIM', 'Export VIM');
    this.get('close').setAttribute('aria-label', text('关闭导出窗口', 'Close export dialog'));
    this.get('scope').textContent = this.source
      ? text(`导出「${this.source.name}」中的全部 ${this.source.components.length.toLocaleString()} 条构件记录。筛选、隐藏和剖切不改变导出范围。`,
          `Export all ${this.source.components.length.toLocaleString()} component records in “${this.source.name}”. Filters, visibility and section cuts do not change the export scope.`) : '';
    this.get('boundary').textContent = text('转换在本机完成，原模型包不变。仅保留包内已有数据；不能补回未导出的构件。首版转换几何、颜色和基础属性，贴图及专用关系可能不能在 VIM Flex 中显示。',
      'Conversion runs locally and leaves the source package unchanged. Only exported data is available. This first version converts geometry, colors and basic properties; textures and specialized relationships may not appear in VIM Flex.');
    this.get('memory').textContent = text(`单个输出上限为 ${vimByteLabel(this.outputLimit)}，可在下方调整。文件分块生成；转换仍需额外内存，开始前会检查当前可用内存。`,
      `The output limit is ${vimByteLabel(this.outputLimit)}; change it below. Files are assembled in chunks. Conversion still needs additional memory, checked before it starts.`);
    this.get('capacity-label').textContent = text('单个 VIM 输出上限', 'VIM output size limit');
    const capacity = this.get<HTMLSelectElement>('capacity'); capacity.value = String(this.outputLimit);
    capacity.disabled = !!this.worker || this.preparing || !!this.result;
    this.get('unit-label').textContent = text('源模型长度单位（请核对）', 'Source model length unit (verify before export)');
    const unit = this.get<HTMLSelectElement>('unit');
    unit.options[0]!.text = text('未知，请选择', 'Unknown — select a unit');
    unit.disabled = !!this.worker || this.preparing || !!this.result;
    const generate = this.get<HTMLButtonElement>('generate');
    generate.textContent = text('生成 VIM 文件', 'Generate VIM file');
    generate.disabled = !this.source || !!this.worker || this.preparing || unit.value === 'unknown';
    generate.hidden = !!this.result;
    this.get('cancel').textContent = text('取消转换', 'Cancel conversion');
    this.get('cancel').hidden = !this.worker && !this.preparing;
    this.get('save').textContent = text('保存 VIM 文件', 'Save VIM file');
    this.get('save').hidden = !this.result;
    this.get('progress').hidden = !this.worker && !this.preparing;
    this.get('status').textContent = this.preparing ? text('正在检查导出所需内存…', 'Checking conversion memory…')
      : this.worker ? text('正在生成，请稍候。可以取消转换。', 'Generating the file. You can cancel this operation.')
      : this.error ? text(`导出未完成：${this.error}`, `Export failed: ${this.error}`)
      : this.result ? text(`文件已生成：${this.result.stats.elements} 个构件对象，${this.result.stats.instances} 个几何实例。点击“保存 VIM 文件”选择下载位置。`,
        `File generated: ${this.result.stats.elements} elements and ${this.result.stats.instances} geometry instances. Click “Save VIM file” to download it.`)
      : this.cancelled ? text('转换已取消，模型保持打开。', 'Conversion cancelled. Your model remains open.')
      : text('核对单位后生成文件，再保存到本机。', 'Verify the unit, generate the file, then save it locally.');
    const warnings = this.get('warnings'); warnings.replaceChildren();
    const items = this.result?.warnings ?? [];
    warnings.hidden = !items.length;
    for (const warning of items) { const li = document.createElement('li'); li.textContent = warningText(warning); warnings.append(li); }
  }

  private open(): void {
    const model = this.getModel();
    if (!model) return;
    this.reset(); this.source = model;
    this.get<HTMLSelectElement>('unit').value = model.units?.length ?? 'unknown';
    this.refresh(); this.dialog.showModal();
  }

  private async generate(): Promise<void> {
    if (!this.source || this.worker || this.preparing || this.source !== this.getModel()) return;
    const unit = this.get<HTMLSelectElement>('unit').value;
    if (unit !== 'm' && unit !== 'mm' && unit !== 'ft') return;
    this.error = ''; this.cancelled = false;
    const generation = ++this.generation;
    this.preparing = true; this.refresh();
    try {
      await new Promise(resolve => setTimeout(resolve, 0));
      if (generation !== this.generation || !this.source || this.source !== this.getModel()) return;
      const estimate = estimateVimExportMemory(this.source, this.outputLimit);
      if (estimate.minimumOutputBytes > this.outputLimit) throw new VimOutputLimitError(estimate.minimumOutputBytes, this.outputLimit);
      const hardware = await window.desktopApp?.getSystemCapacity?.().catch(() => undefined);
      if (generation !== this.generation || !this.source || this.source !== this.getModel()) return;
      if (hardware?.availableMemoryBytes !== undefined && estimate.additionalMemoryBytes > hardware.availableMemoryBytes * 0.8) {
        throw new Error(text(`转换预计还需要约 ${vimByteLabel(estimate.additionalMemoryBytes)}，当前可用 ${vimByteLabel(hardware.availableMemoryBytes)}。请释放内存后重试，当前模型保持打开。`,
          `Conversion may need another ${vimByteLabel(estimate.additionalMemoryBytes)}; ${vimByteLabel(hardware.availableMemoryBytes)} is currently available. Free memory and retry; the current model stays open.`));
      }
      this.preparing = false;
      const job = new Worker(new URL('./vim-export.worker.ts', import.meta.url), { type: 'module' });
      this.worker = job;
      job.onmessage = (event: MessageEvent<Result & { type: string; message?: string; code?: string; neededBytes?: number; maxBytes?: number }>) => {
        if (this.worker !== job) return;
        this.stop();
        if (event.data.type === 'error') this.error = event.data.code === 'output-limit'
          ? this.limitError(event.data.neededBytes!, event.data.maxBytes!) : event.data.message ?? 'VIM export failed';
        else {
          const { parts, byteLength, stats, warnings } = event.data;
          try {
            if (byteLength > this.outputLimit || parts.reduce((sum, part) => sum + part.byteLength, 0) !== byteLength) throw new Error('Invalid VIM output length.');
            this.url = URL.createObjectURL(new Blob(parts as Uint8Array<ArrayBuffer>[], { type: 'application/octet-stream' }));
            this.result = { byteLength, stats, warnings };
          } catch (error) { this.error = error instanceof Error ? error.message : 'VIM download preparation failed'; this.refresh(); return; }
          const save = this.get<HTMLAnchorElement>('save'); save.href = this.url;
          const name = this.source!.name.replace(/\.zip$/i, '').replace(/[<>:"/\\|?*\u0000-\u001f]/g, '_').replace(/[ .]+$/g, '').slice(0, 120) || 'BRIGHT-VISION-model';
          save.download = `${name}.vim`;
        }
        this.refresh();
      };
      job.onerror = () => { if (this.worker !== job) return; this.stop(); this.error = text('转换进程中断，请检查可用内存后重试。', 'The conversion worker stopped. Check available memory and retry.'); this.refresh(); };
      // Structured cloning keeps the viewer's buffers intact. The worker can be
      // terminated immediately when cancelled or when another model is opened.
      job.postMessage({ model: { ...modelForPropertyTransport(this.source), units: { length: unit, source: 'confirmed-for-vim-export' } }, options: { maxBytes: this.outputLimit } });
      this.refresh();
    } catch (error) {
      if (generation !== this.generation) return;
      this.stop(); this.error = error instanceof VimOutputLimitError ? this.limitError(error.neededBytes, error.maxBytes) : error instanceof Error ? error.message : 'VIM export failed'; this.refresh();
    }
  }

  private limitError(needed: number, maximum: number): string {
    return text(`输出至少需要 ${vimByteLabel(needed)}，超过本次 ${vimByteLabel(maximum)} 的上限。请提高单个 VIM 输出上限后重试。`,
      `The output needs at least ${vimByteLabel(needed)}, exceeding the selected ${vimByteLabel(maximum)} limit. Increase the VIM output limit and retry.`);
  }
  private stop(): void { this.generation++; this.preparing = false; this.worker?.terminate(); this.worker = null; }
  reset(): void {
    this.stop();
    if (this.url) URL.revokeObjectURL(this.url);
    this.url = null; this.result = null; this.source = null; this.error = ''; this.cancelled = false;
    this.get<HTMLAnchorElement>('save').removeAttribute('href');
    if (this.dialog.open) this.dialog.close();
  }
}
