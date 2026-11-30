import { exportVimParts, type VimExportOptions } from './export-vim.ts';
import { VimOutputLimitError } from './vim-buffers.ts';
import type { BimModel } from './model.ts';

self.onmessage = (event: MessageEvent<{ model: BimModel; options?: VimExportOptions }>) => {
  try {
    const result = exportVimParts(event.data.model, event.data.options);
    const transfer = [...new Set(result.parts.map(part => part.buffer as ArrayBuffer))];
    self.postMessage({ type: 'complete', ...result }, { transfer });
  } catch (error) {
    self.postMessage({ type: 'error', message: error instanceof Error ? error.message : 'VIM export failed',
      ...(error instanceof VimOutputLimitError ? { code: 'output-limit', neededBytes: error.neededBytes, maxBytes: error.maxBytes } : {}) });
  }
};
