import type { BimModel } from './model.ts';
import type { ModelExportFormat, ModelExportResult } from './export/index.ts';
import { getLanguage, tr } from './i18n.ts';
import { modelForPropertyTransport } from './property-store.ts';
import { formatCapacityBytes, MODEL_LIMITS } from './import/capacity.ts';
import { estimateFormatExportMemory } from './export/memory.ts';
import './format-export.css';

const text = (zh: string, en: string) => getLanguage() === 'en' ? en : zh;
const warningTranslations: Readonly<Record<string, string>> = {
  'SCV includes 3D geometry and BIM properties; 2D raster sheets and analytical/simulation data are not included.': 'SCV 包含三维几何和构件属性；当前不包含二维图纸、分析边界及仿真数据。',
  'Compatibility follows the inspected cloud format; server ingestion has not been verified.': '已按核实的云端格式生成，服务器实际入库尚未验证。',
};
type Reply = ({ type: 'complete' } & ModelExportResult) | { type: 'error'; message: string };

/** A cancellable local conversion; retains the live viewer's buffers. */
export class FormatExportUI {
  private dialog = document.createElement('dialog');
  private worker: Worker | null = null;
  private source: BimModel | null = null;
  private url: string | null = null;
  private result: Omit<ModelExportResult, 'parts'> | null = null;
  private error = '';
  private cancelled = false;
  private preparing = false;
  private generation = 0;
  private get = <T extends HTMLElement>(id: string) => this.dialog.querySelector<T>(`#format-${id}`)!;

  constructor(private button: HTMLButtonElement, private getModel: () => BimModel | null) {
    this.dialog.id = 'format-export-dialog';
    this.dialog.setAttribute('aria-labelledby', 'format-title');
    this.dialog.innerHTML = `<div class="dialog-heading"><h2 id="format-title"></h2><button id="format-close" class="icon-button">×</button></div>
      <div class="format-export-content"><p id="format-scope"></p>
      <button type="button" id="format-revit" class="quiet" aria-haspopup="dialog"></button>
      <label class="tool-field"><span id="format-target-label"></span><select id="format-target"><option value="glb">GLB</option><option value="scv">SCV</option></select></label>
      <p id="format-description" class="tool-note"></p>
      <label class="tool-field"><span id="format-unit-label"></span><select id="format-unit"><option value="unknown">—</option><option value="m">m</option><option value="mm">mm</option><option value="ft">ft</option></select></label>
      <label class="tool-field"><span id="format-limit-label"></span><select id="format-limit"><option value="512">512 MiB</option><option value="1024">1 GiB</option><option value="2048">2 GiB</option></select></label>
      <p id="format-status" role="status" aria-live="polite"></p><progress id="format-progress" hidden></progress>
      <ul id="format-warnings" hidden></ul>
      <div class="format-export-actions"><button id="format-generate" class="primary"></button><button id="format-cancel" class="quiet" hidden></button><a id="format-save" class="primary" hidden></a></div></div>`;
    document.body.append(this.dialog);
    button.onclick = () => this.open();
    this.get('close').onclick = () => this.reset();
    this.get('revit').onclick = () => {
      this.reset();
      document.getElementById('revit-button')?.click();
    };
    this.dialog.addEventListener('cancel', event => { event.preventDefault(); this.reset(); });
    this.get('generate').onclick = () => this.generate();
    this.get('cancel').onclick = () => { this.stop(); this.cancelled = true; this.refresh(); };
    for (const id of ['target', 'unit', 'limit']) this.get(id).onchange = () => this.refresh();
    this.refresh();
  }

  refresh(): void {
    const format = this.get<HTMLSelectElement>('target').value.toUpperCase();
    this.button.textContent = text('导出 GLB / SCV', 'Export GLB / SCV');
    this.get('title').textContent = text('模型格式转换', 'Convert model format');
    this.get('revit').textContent = text('Revit 导出 BV ZIP', 'Export a BV ZIP from Revit');
    this.get<HTMLButtonElement>('revit').disabled = !!this.worker || this.preparing;
    this.get('close').setAttribute('aria-label', text('关闭导出窗口', 'Close export dialog'));
    this.get('scope').textContent = this.source
      ? text(`转换「${this.source.name}」的全部 ${this.source.components.length.toLocaleString()} 条构件记录。当前筛选、隐藏和剖切不改变输出范围。`,
        `Convert all ${this.source.components.length.toLocaleString()} component records in “${this.source.name}”. Filters, visibility and section cuts do not change the output scope.`) : '';
    this.get('target-label').textContent = text('输出格式', 'Output format');
    this.get<HTMLSelectElement>('target').options[0]!.text = text('GLB · 通用三维模型', 'GLB · General-purpose 3D model');
    this.get<HTMLSelectElement>('target').options[1]!.text = text('SCV · 云端兼容包（试验）', 'SCV · Cloud compatibility package (experimental)');
    this.get('description').textContent = format === 'SCV'
      ? text('在本机生成三维几何、构件属性和楼层数据包，供 Spatial Construx 云端导入验证。当前不包含二维图纸，尚未完成云端入库实测。',
        'Create a local package containing 3D geometry, component properties and levels for Spatial Construx cloud import validation. 2D drawings are not included; server import has not yet been verified.')
      : text('生成通用 GLB，包含三维几何、材质和包内可用贴图。构件信息写入自定义属性，其他软件是否显示取决于其读取能力。图纸和 BV 专用业务数据请保留原 BV 包。',
        'Create a general-purpose GLB with geometry, materials and available textures. Component metadata is stored as custom properties; support depends on the reader. Keep the original BV package for drawings and BV-specific data.');
    this.get('unit-label').textContent = text('源模型长度单位', 'Source model length unit');
    this.get<HTMLSelectElement>('unit').options[0]!.text = text('未知，请核对后选择', 'Unknown — verify and select');
    this.get('limit-label').textContent = text('输出容量上限', 'Output size limit');
    for (const id of ['target', 'unit', 'limit']) this.get<HTMLSelectElement>(id).disabled = !!this.worker || this.preparing || !!this.result;
    const generate = this.get<HTMLButtonElement>('generate');
    generate.textContent = text(`生成 ${format}`, `Generate ${format}`);
    generate.disabled = !this.source || !!this.worker || this.preparing || this.get<HTMLSelectElement>('unit').value === 'unknown';
    generate.hidden = !!this.result;
    this.get('cancel').textContent = text('取消转换', 'Cancel conversion');
    this.get('cancel').hidden = !this.worker && !this.preparing;
    this.get('progress').hidden = !this.worker && !this.preparing;
    this.get('save').textContent = text(`保存 ${format} 文件`, `Save ${format} file`);
    this.get('save').hidden = !this.result;
    this.get('status').textContent = this.preparing ? text('正在检查转换内存…', 'Checking conversion memory…')
      : this.worker ? text('正在转换，可以取消…', 'Converting; you can cancel…')
      : this.error ? text(`转换未完成：${this.error}`, `Conversion failed: ${this.error}`)
      : this.result ? text(`文件已生成，大小 ${formatCapacityBytes(this.result.byteLength)}。点击保存到本机。`,
        `File generated (${formatCapacityBytes(this.result.byteLength)}). Save it locally below.`)
      : this.cancelled ? text('转换已取消，模型仍可继续使用。', 'Conversion cancelled. Your model remains available.')
      : text('核对单位后生成文件。转换在本机完成，不会上传模型。', 'Verify the source unit, then generate the file. Conversion runs locally; no model is uploaded.');
    const list = this.get('warnings'); list.replaceChildren();
    list.hidden = !this.result?.warnings.length;
    for (const warning of this.result?.warnings ?? []) {
      const li = document.createElement('li'); li.textContent = getLanguage() === 'zh' ? warningTranslations[warning] ?? warning : tr(warning); list.append(li);
    }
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
    const format = this.get<HTMLSelectElement>('target').value as ModelExportFormat;
    const maxBytes = Math.min(Number(this.get<HTMLSelectElement>('limit').value) * 1024 ** 2, format === 'scv' ? 0x7fffffff : 0xffffffff);
    this.error = ''; this.cancelled = false;
    const generation = ++this.generation;
    this.preparing = true; this.refresh();
    try {
      await new Promise(resolve => setTimeout(resolve, 0));
      if (generation !== this.generation || !this.source || this.source !== this.getModel()) return;
      const estimate = estimateFormatExportMemory(this.source, format, maxBytes);
      const hardware = await window.desktopApp?.getSystemCapacity?.().catch(() => undefined);
      if (generation !== this.generation || !this.source || this.source !== this.getModel()) return;
      const memoryBytes = hardware?.availableMemoryBytes === undefined ? MODEL_LIMITS.memoryBytes! : Math.floor(hardware.availableMemoryBytes * .8);
      if (estimate.additionalMemoryBytes > memoryBytes) throw new Error(text(
        `转换预计额外需要 ${formatCapacityBytes(estimate.additionalMemoryBytes)}，超过当前 ${formatCapacityBytes(memoryBytes)} 的内存预算。请释放内存或缩小模型范围后重试。`,
        `Conversion may need another ${formatCapacityBytes(estimate.additionalMemoryBytes)}, exceeding the current ${formatCapacityBytes(memoryBytes)} memory budget. Free memory or reduce the model scope and retry.`));
      this.preparing = false;
      const job = new Worker(new URL('./format-export.worker.ts', import.meta.url), { type: 'module' });
      this.worker = job;
      job.onmessage = (event: MessageEvent<Reply>) => {
        if (this.worker !== job) return;
        this.stop();
        if (event.data.type === 'error') this.error = event.data.message;
        else {
          try {
            const { parts, byteLength, filename, warnings, mimeType } = event.data;
            if (!parts.length || parts.reduce((sum, part) => sum + part.byteLength, 0) !== byteLength)
              throw new Error('Invalid conversion output length.');
            this.url = URL.createObjectURL(new Blob(parts as Uint8Array<ArrayBuffer>[], { type: mimeType }));
            this.result = { byteLength, filename, warnings, mimeType };
            const save = this.get<HTMLAnchorElement>('save'); save.href = this.url; save.download = filename;
          } catch (error) { this.error = error instanceof Error ? error.message : 'Download preparation failed.'; }
        }
        this.refresh();
      };
      job.onerror = () => {
        if (this.worker !== job) return;
        this.stop(); this.error = text('转换进程中断，请检查可用内存后重试。', 'The conversion worker stopped. Check available memory and retry.'); this.refresh();
      };
      job.postMessage({ model: modelForPropertyTransport(this.source), options: {
        format, unit, maxBytes, memoryBytes,
      } });
    } catch (error) {
      if (generation !== this.generation) return;
      this.stop(); this.error = error instanceof Error ? error.message : 'Conversion failed.';
    }
    this.refresh();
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
