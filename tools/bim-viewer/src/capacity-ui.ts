import './capacity-ui.css';
import { GiB, MiB, resolveModelCapacity, formatCapacityBytes } from './import/capacity.ts';
import type { CapacitySettings, CapacityHardware, ResolvedModelCapacity } from './import/capacity.ts';
import { tr } from './i18n.ts';

const storageKey = 'bright-vision.model-capacity.v1';
export interface ModelCapacitySelection {
  settings: CapacitySettings;
  hardware: CapacityHardware;
  resolved: ResolvedModelCapacity;
}

export class ModelCapacityUI {
  private settings: CapacitySettings = { profile: 'auto' };
  private hardware: CapacityHardware = {};
  private readonly dialog = document.createElement('dialog');
  private readonly form: HTMLFormElement;
  private readonly profile: HTMLSelectElement;
  private readonly zip: HTMLInputElement;
  private readonly raw: HTMLInputElement;
  private readonly memory: HTMLInputElement;
  private readonly summary: HTMLElement;
  private readonly error: HTMLElement;

  constructor(private readonly button: HTMLButtonElement, private readonly hardwareInfo: () => Promise<CapacityHardware>) {
    try {
      const stored: unknown = JSON.parse(localStorage.getItem(storageKey) ?? '{}');
      if (stored && typeof stored === 'object' && !Array.isArray(stored)) {
        resolveModelCapacity(stored as CapacitySettings);
        this.settings = stored as CapacitySettings;
      }
    } catch { /* Invalid or unavailable preferences fall back to automatic. */ }
    this.dialog.id = 'capacity-dialog';
    this.dialog.className = 'capacity-dialog';
    this.dialog.setAttribute('aria-labelledby', 'capacity-title');
    this.dialog.innerHTML = `<form novalidate>
      <div class="capacity-heading"><h2 id="capacity-title" data-capacity-label="模型容量"></h2><button type="button" class="icon-button" data-capacity-close aria-label="Close">×</button></div>
      <p data-capacity-label="按本机资源设置模型容量，应用于之后打开的模型。"></p>
      <label><span data-capacity-label="容量模式"></span><select id="capacity-profile"><option value="auto" data-capacity-label="自动（按本机资源）"></option><option value="custom" data-capacity-label="自定义"></option></select></label>
      <div class="capacity-fields">
        <label><span data-capacity-label="单 ZIP 上限（GiB）"></span><input id="capacity-zip" type="number" min="1" max="1024" step="1" /></label>
        <label><span data-capacity-label="展开数据上限（GiB）"></span><input id="capacity-raw" type="number" min="1" max="8192" step="1" /></label>
        <label><span data-capacity-label="加载内存预算（GiB）"></span><input id="capacity-memory" type="number" min="0.25" max="1024" step="0.25" /></label>
      </div>
      <div id="capacity-summary" class="capacity-summary" aria-live="polite"></div>
      <p class="capacity-note" data-capacity-label="ZIP 大小与加载内存不同；读取时还会检查几何、属性和运行时预算。"></p>
      <p id="capacity-error" class="capacity-error" role="alert" hidden></p>
      <div class="capacity-actions"><button type="button" class="quiet" data-capacity-close data-capacity-label="取消"></button><button id="capacity-apply" type="submit" class="primary" data-capacity-label="应用"></button></div>
    </form>`;
    document.body.append(this.dialog);
    this.form = this.dialog.querySelector('form')!;
    this.profile = this.dialog.querySelector('#capacity-profile')!;
    this.zip = this.dialog.querySelector('#capacity-zip')!;
    this.raw = this.dialog.querySelector('#capacity-raw')!;
    this.memory = this.dialog.querySelector('#capacity-memory')!;
    this.summary = this.dialog.querySelector('#capacity-summary')!;
    this.error = this.dialog.querySelector('#capacity-error')!;
    this.button.onclick = () => { void this.show(); };
    for (const close of this.dialog.querySelectorAll<HTMLButtonElement>('[data-capacity-close]')) close.onclick = () => this.dialog.close();
    this.profile.onchange = () => this.preview();
    for (const field of [this.zip, this.raw, this.memory]) field.oninput = () => this.preview();
    this.form.onsubmit = event => {
      event.preventDefault();
      try {
        const next = this.draft();
        resolveModelCapacity(next, this.hardware);
        this.settings = next;
        try { localStorage.setItem(storageKey, JSON.stringify(next)); } catch { /* The current session still uses the selected capacity. */ }
        this.dialog.close();
        this.refreshLanguage();
      } catch (error) { this.showError(error); }
    };
    window.addEventListener('bright-language-changed', () => this.refreshLanguage());
    this.refreshLanguage();
  }

  private draft(): CapacitySettings {
    if (this.profile.value === 'auto') return { profile: 'auto' };
    for (const input of [this.zip, this.raw, this.memory]) {
      if (!input.value || !input.checkValidity()) throw new Error(tr('请填写有效的容量数值。'));
    }
    return { profile: 'custom', compressedGiB: Number(this.zip.value), uncompressedGiB: Number(this.raw.value), memoryMiB: Number(this.memory.value) * 1024 };
  }
  private showError(error: unknown): void {
    this.error.textContent = error instanceof Error ? error.message : tr('容量设置无效。');
    this.error.hidden = false;
  }
  private preview(): void {
    for (const input of [this.zip, this.raw, this.memory]) input.disabled = this.profile.value !== 'custom';
    try {
      const result = resolveModelCapacity(this.draft(), this.hardware);
      const lines: string[] = [];
      if (this.hardware.totalMemoryBytes !== undefined) lines.push(tr('本机内存：{0}', { 0: formatCapacityBytes(this.hardware.totalMemoryBytes) }));
      if (this.hardware.availableMemoryBytes !== undefined) lines.push(tr('当前可用：{0}', { 0: formatCapacityBytes(this.hardware.availableMemoryBytes) }));
      lines.push(tr('生效 ZIP 上限：{0}', { 0: formatCapacityBytes(result.limits.compressedBytes) }));
      lines.push(tr('生效展开数据上限：{0}', { 0: formatCapacityBytes(result.limits.uncompressedBytes) }));
      lines.push(tr('生效内存预算：{0}', { 0: formatCapacityBytes(result.memoryBudgetBytes) }));
      if (this.hardware.heapLimitBytes !== undefined) lines.push(tr('对象运行时上限：{0}', { 0: formatCapacityBytes(this.hardware.heapLimitBytes) }));
      if (result.notes.some(note => note.includes('下调'))) lines.push(tr('内存预算已按本机当前资源下调。'));
      if (this.hardware.totalMemoryBytes === undefined) lines.push(tr('未获得精确系统内存，当前使用估算预算。'));
      this.summary.textContent = lines.join('\n'); this.error.hidden = true;
    } catch (error) { this.showError(error); }
  }
  async selection(): Promise<ModelCapacitySelection> {
    try { this.hardware = await this.hardwareInfo(); } catch { this.hardware = {}; }
    return { settings: { ...this.settings }, hardware: { ...this.hardware }, resolved: resolveModelCapacity(this.settings, this.hardware) };
  }
  async show(): Promise<void> {
    if (this.dialog.open) return;
    this.dialog.showModal();
    this.profile.disabled = true;
    try {
      const { resolved } = await this.selection();
      this.profile.value = this.settings.profile ?? 'auto';
      this.zip.value = String(this.settings.compressedGiB ?? resolved.limits.compressedBytes / GiB);
      this.raw.value = String(this.settings.uncompressedGiB ?? resolved.limits.uncompressedBytes / GiB);
      this.memory.value = String(this.settings.memoryMiB === undefined ? Math.max(0.25, Math.floor(resolved.memoryBudgetBytes / GiB * 4) / 4) : this.settings.memoryMiB * MiB / GiB);
      this.preview();
    } catch (error) { this.showError(error); }
    finally { this.profile.disabled = false; }
  }
  refreshLanguage(): void {
    this.button.textContent = tr('容量设置');
    for (const label of this.dialog.querySelectorAll<HTMLElement>('[data-capacity-label]')) label.textContent = tr(label.dataset.capacityLabel!);
    if (this.dialog.open) this.preview();
  }
  setBusy(busy: boolean): void { this.button.disabled = busy; }
}
