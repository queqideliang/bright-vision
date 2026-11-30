import type { BimModel } from './model.ts';
import { exportModelFormat, type ModelExportOptions } from './export/index.ts';

self.onmessage = async (event: MessageEvent<{ model: BimModel; options: ModelExportOptions }>) => {
  try {
    const result = await exportModelFormat(event.data.model, event.data.options);
    const transfer = [...new Set(result.parts.map(part => part.buffer as ArrayBuffer))];
    self.postMessage({ type: 'complete', ...result }, { transfer });
  } catch (error) {
    self.postMessage({ type: 'error', message: error instanceof Error ? error.message : 'Model conversion failed.' });
  }
};
