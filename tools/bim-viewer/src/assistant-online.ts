import type { AssistantContext, AssistantEvidence, AssistantLanguage, AssistantScope } from './model-assistant.ts';
import { buildAskContext, runAskPlan } from './workbench-ai-data.ts';
import './assistant-online.css';

export function workbenchLoginPath(): string | null {
  if (!['http:', 'https:'].includes(location.protocol) || window.parent === window
    || !/^\/bim-viewer\/(?:index\.html)?$/.test(location.pathname)) return null;
  try {
    const parent = window.parent.location;
    if (parent.origin !== location.origin) return null;
    const path = parent.pathname.replace(/\/$/, '');
    if (path !== '/workbench' && !/^\/models\/[a-f0-9-]{36}$/i.test(path)) return null;
    return '/login?next=' + encodeURIComponent(path);
  } catch {
    return null;
  }
}

interface OnlineOptions {
  getContext(): AssistantContext;
  getLanguage(): AssistantLanguage;
  onLocate(ids: readonly string[]): void;
  onStart(): void;
  getScope(): AssistantScope;
  getQuestion(): string;
}

class AskHttpError extends Error {
  constructor(readonly status: number) { super('AI request failed'); }
}

async function postAsk(payload: unknown, signal: AbortSignal): Promise<Record<string, unknown>> {
  const body = JSON.stringify(payload);
  if (new TextEncoder().encode(body).byteLength > 48 * 1024) throw new AskHttpError(413);
  const response = await fetch('/api/workbench/ask', {
    method: 'POST', credentials: 'same-origin', cache: 'no-store', redirect: 'error',
    headers: { 'Content-Type': 'application/json' }, body, signal: AbortSignal.any([signal, AbortSignal.timeout(75_000)]),
  });
  if (!response.ok) throw new AskHttpError(response.status);
  const data: unknown = await response.json();
  if (!data || typeof data !== 'object' || Array.isArray(data)) throw new AskHttpError(502);
  return data as Record<string, unknown>;
}

export class OnlineModelQuestion {
  readonly send = document.createElement('button');
  readonly disclosure = document.createElement('p');
  readonly result = document.createElement('section');
  private readonly status = document.createElement('p');
  private readonly evidence = document.createElement('div');
  private readonly answer = document.createElement('p');
  private readonly login = document.createElement('a');
  private context: AssistantContext | null = null;
  private scope: AssistantScope = 'all';
  private language: AssistantLanguage = 'zh';
  private controller?: AbortController;

  constructor(private readonly options: OnlineOptions, loginPath: string) {
    this.send.id = 'assistant-ai-submit';
    this.send.type = 'button';
    this.send.className = 'primary';
    this.disclosure.className = 'assistant-ai-disclosure tool-note';
    this.disclosure.id = 'assistant-ai-disclosure';
    this.send.setAttribute('aria-describedby', this.disclosure.id);
    this.result.id = 'assistant-ai-result';
    this.result.className = 'assistant-result';
    this.result.setAttribute('aria-live', 'polite');
    this.status.className = 'assistant-ai-status';
    this.answer.className = 'assistant-ai-answer';
    this.evidence.className = 'assistant-ai-evidence';
    this.login.href = loginPath;
    this.login.target = '_blank';
    this.login.rel = 'noopener noreferrer';
    this.result.append(this.status, this.answer, this.login, this.evidence);
    this.send.onclick = () => { void this.ask(); };
    this.reset();
  }

  private message(zh: string, en: string): string { return this.options.getLanguage() === 'en' ? en : zh; }

  private matches(): boolean {
    const before = this.context;
    const now = this.options.getContext();
    if (!before || before.model !== now.model || this.options.getScope() !== this.scope || this.options.getLanguage() !== this.language) return false;
    if (this.scope === 'selection') return before.selected.length === now.selected.length && before.selected.every((component, i) => component.id === now.selected[i]?.id);
    if (this.scope === 'filtered') return !now.filtering && before.filtered === now.filtered && before.filterKey === now.filterKey;
    return true;
  }

  reset(): void {
    this.controller?.abort();
    this.controller = undefined;
    this.context = null;
    this.status.textContent = '';
    this.answer.textContent = '';
    this.evidence.replaceChildren();
    this.login.hidden = true;
    this.result.hidden = true;
  }

  refresh(): void {
    if (this.context && !this.matches()) this.reset();
    const context = this.options.getContext();
    const scope = this.options.getScope();
    this.send.textContent = this.message('发送给 AI', 'Ask AI');
    this.disclosure.textContent = this.message(
      '点击“发送给 AI”会发送问题、楼层和类别名称。回答时还会发送查询汇总，可能含少量构件名称和属性值。模型文件在本机读取。',
      'Ask AI sends the question, level and category names, then the query summary. It can include a few component names and property values. The model file is read on this device.');
    this.login.textContent = this.message('在新标签页登录', 'Sign in in a new tab');
    this.send.disabled = !!this.controller || !context.model || (scope === 'filtered' && context.filtering)
      || !this.options.getQuestion().trim();
  }

  private showEvidence(summary: string, rows: AssistantEvidence[]): void {
    const title = document.createElement('h3');
    title.textContent = this.message('本机查询结果', 'Local query result');
    const details = document.createElement('p');
    details.textContent = summary;
    this.evidence.replaceChildren(title, details);
    for (const row of rows) {
      const item = document.createElement('div');
      const detail = document.createElement('p');
      detail.textContent = [row.label, row.detail].filter(Boolean).join(' · ');
      item.append(detail);
      if (row.componentIds.length) {
        const locate = document.createElement('button');
        locate.type = 'button';
        locate.className = 'assistant-locate text-button';
        const count = row.componentIds.length < row.totalRecords ? row.componentIds.length + ' / ' + row.totalRecords : String(row.componentIds.length);
        locate.textContent = this.message('定位构件（' + count + '）', 'Locate components (' + count + ')');
        locate.onclick = () => { if (this.matches()) this.options.onLocate(row.componentIds); };
        item.append(locate);
      }
      this.evidence.append(item);
    }
  }

  private async ask(): Promise<void> {
    const question = this.options.getQuestion().trim();
    const context = this.options.getContext();
    if (this.controller || !context.model || !question) return;
    this.options.onStart();
    this.reset();
    const controller = new AbortController();
    this.controller = controller;
    this.context = context;
    this.scope = this.options.getScope();
    this.language = this.options.getLanguage();
    this.result.hidden = false;
    this.status.textContent = this.message('正在理解问题…', 'Reading your question…');
    this.refresh();
    try {
      const request = { question, context: buildAskContext(context, this.scope) };
      if (request.context.recordCount === 0) {
        this.status.textContent = this.message('当前范围内没有构件，请调整筛选或选择。', 'No components in this scope. Adjust the filter or selection.');
        return;
      }
      const { plan } = await postAsk(request, controller.signal);
      if (controller.signal.aborted || !this.matches()) return;
      const { evidence, rows } = await runAskPlan(context, this.scope, plan, controller.signal);
      if (controller.signal.aborted || !this.matches()) return;
      this.showEvidence(evidence.summary, rows);
      if (evidence.status !== 'ok') {
        this.status.textContent = this.message('请根据本机查询结果调整问题。', 'Use the local result to refine your question.');
        return;
      }
      this.status.textContent = this.message('正在根据本机结果生成回答…', 'Preparing an answer from the local result…');
      const { answer } = await postAsk({ ...request, plan, result: evidence }, controller.signal);
      if (controller.signal.aborted || !this.matches()) return;
      if (typeof answer !== 'string' || !answer.trim()) throw new AskHttpError(502);
      this.status.textContent = this.message('AI 回答', 'AI answer');
      this.answer.textContent = answer;
    } catch (error) {
      if (controller.signal.aborted || !this.matches()) return;
      const code = error instanceof AskHttpError ? error.status : 0;
      if (code === 401) {
        this.status.textContent = this.message('在线 AI 问答需要登录。登录后回到此页，再点“发送给 AI”。', 'Sign in, then return to this tab and ask again.');
        this.login.hidden = false;
      } else if (code === 429) {
        this.status.textContent = this.message('提问过于频繁，请稍后再试。', 'Too many questions. Please try again later.');
      } else if (code === 413) {
        this.status.textContent = this.message('查询摘要过大，请缩小楼层、类别或选择范围后重试。', 'Narrow the scope and try again; the query summary is too large.');
      } else if (code === 422) {
        this.status.textContent = this.message('请指定要查询的构件、原始量或参数，可用楼层和类别限定范围。', 'Specify a component count, raw quantity, or property. You can narrow the scope by level and category.');
      } else {
        this.status.textContent = this.message('AI 服务暂时无法回答，请稍后重试。你仍可使用本机查询。', 'AI is currently unavailable. Try again later or use a local query.');
      }
    } finally {
      if (this.controller === controller) {
        this.controller = undefined;
        this.refresh();
      }
    }
  }
}
