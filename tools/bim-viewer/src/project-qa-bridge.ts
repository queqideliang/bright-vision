import type { BimModel } from './model.ts';
import { buildModelQaDocument } from './project-qa-model.ts';
import { workbenchParentPath } from './workbench-entry.ts';

/** No geometry, element IDs, file paths, or user properties are posted to the parent. */
export function mountProjectQaBridge(current: () => BimModel | null) {
  const origin = window.location.origin;
  const target = window.parent;
  let cached: { model: BimModel; controller: AbortController; result: ReturnType<typeof buildModelQaDocument> } | undefined;
  function reset() {
    cached?.controller.abort();
    cached = undefined;
  }
  async function receive(event: MessageEvent) {
    if (event.source !== target || event.origin !== origin || event.data?.type !== 'bv:project-qa:request') return;
    const requestId = event.data.requestId;
    const page = workbenchParentPath();
    if (!page || typeof requestId !== 'string' || !requestId.length || requestId.length > 128) return;
    const model = current();
    const respond = (document: Awaited<ReturnType<typeof buildModelQaDocument>> | null, error?: string) => {
      if (workbenchParentPath() === page) target.postMessage({ type: 'bv:project-qa:response', requestId, document, ...(error ? { error } : {}) }, origin);
    };
    if (!model) { respond(null); return; }
    if (cached?.model !== model) {
      reset();
      const controller = new AbortController();
      cached = { model, controller, result: buildModelQaDocument(model, { signal: controller.signal }) };
    }
    const active = cached;
    try {
      const document = await active.result;
      if (cached === active && current() === model) respond(document);
      else respond(null, '当前模型已切换，请重新选择模型资料。');
    } catch (error) {
      if (cached === active) cached = undefined;
      respond(null, error instanceof Error && !active.controller.signal.aborted ? error.message : '当前模型已切换，请重新选择模型资料。');
    }
  }
  window.addEventListener('message', receive);
  return {
    changed() {
      reset();
      if (workbenchParentPath()) target.postMessage({ type: 'bv:project-qa:changed' }, origin);
    },
    destroy() { reset(); window.removeEventListener('message', receive); },
  };
}
