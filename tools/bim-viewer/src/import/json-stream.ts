import type { ImportTimings } from './load-timing.ts';

/** Decode one top-level array item/object member at a time, including split UTF-8 and escape sequences. */
export async function* jsonRecords(chunks: AsyncIterable<Uint8Array>, array: boolean, where: string,
  limits: { maxRecordCharacters?: number; maxDepth?: number; beforeParse?: (characters: number) => void; timings?: ImportTimings } = {}): AsyncGenerator<[string, unknown]> {
  const maxRecordCharacters = limits.maxRecordCharacters ?? 64 * 1024 * 1024;
  const maxDepth = limits.maxDepth ?? 32;
  if (!Number.isSafeInteger(maxRecordCharacters) || maxRecordCharacters < 1 || maxRecordCharacters > 64 * 1024 * 1024
    || !Number.isSafeInteger(maxDepth) || maxDepth < 1 || maxDepth > 32) throw new Error('JSON 记录限制无效。');
  const decoder = new TextDecoder('utf-8', { fatal: true });
  // Inside a nested value, numeric mesh coordinates and their commas cannot
  // end the top-level record. JSON.parse still validates every number and separator.
  const numericRun = /[0-9eE+,.\s-]+/y;
  let started = false; let ended = false; let quoted = false; let escaped = false;
  let depth = 0; let record = ''; let index = 0; let afterComma = false;
  let activeStarted: number | undefined;
  const pauseTiming = () => {
    if (activeStarted !== undefined) limits.timings!.operation('jsonRecordProcessing', limits.timings!.now() - activeStarted);
    activeStarted = undefined;
  };
  const close = array ? ']' : '}';
  function append(piece: string): void {
    if (record.length + piece.length > maxRecordCharacters) throw new Error(`${where} JSON 单条记录超过 ${maxRecordCharacters} 字符限制，请细分该构件几何。`);
    record += piece;
  }
  function parse(): [string, unknown] {
    const text = record.trim(); record = '';
    if (!text) throw new Error(`${where} 不是有效的 UTF-8 JSON。`);
    limits.beforeParse?.(text.length);
    limits.timings?.count('jsonRecords');
    if (array) return [String(index++), JSON.parse(text)];
    const row = JSON.parse(`{${text}}`) as Record<string, unknown>;
    const keys = Object.keys(row);
    if (keys.length !== 1) throw new Error(`${where} 包含无效记录。`);
    return [keys[0]!, row[keys[0]!]];
  }
  try {
    for await (const bytes of chunks) {
      activeStarted = limits.timings?.now();
      limits.timings?.count('jsonBytes', bytes.length);
      const text = decoder.decode(bytes, { stream: true });
      let pieceStart = 0;
      for (let i = 0; i < text.length; i++) {
        const c = text[i]!;
        if (!started) {
          pieceStart = i + 1;
          if (/\s|\uFEFF/u.test(c)) continue;
          if (c !== (array ? '[' : '{')) throw new Error();
          started = true; continue;
        }
        if (ended) { pieceStart = i + 1; if (!/\s/u.test(c)) throw new Error(); continue; }
        if (quoted) {
          if (escaped) escaped = false;
          else if (c === '\\') escaped = true;
          else if (c === '"') quoted = false;
          continue;
        }
        if (depth > 0 && (c >= '0' && c <= '9' || c === '-')) {
          numericRun.lastIndex = i;
          numericRun.test(text);
          i = numericRun.lastIndex - 1;
          continue;
        }
        if (c === '"') quoted = true;
        else if ((c === ',' || c === close) && depth === 0) {
          append(text.slice(pieceStart, i)); pieceStart = i + 1;
          if (record.trim()) {
            const parsed = parse();
            // generator 暂停期间，上层会校验/转换几何或属性。该时间不属于 JSON 解码。
            pauseTiming(); yield parsed; activeStarted = limits.timings?.now(); afterComma = c === ',';
          }
          else if (c === ',' || afterComma) throw new Error();
          if (c === close) ended = true;
        } else if (c === '[' || c === '{') { if (++depth > maxDepth) throw new Error(`${where} JSON 嵌套超过 ${maxDepth} 层限制。`); }
        else if (c === ']' || c === '}') { depth--; if (depth < 0) throw new Error(); }
      }
      if (started && !ended) append(text.slice(pieceStart));
      // 下一个 chunk 可能等待磁盘读取、解压和 CRC，不计入本项。
      pauseTiming();
    }
    activeStarted = limits.timings?.now();
    decoder.decode();
    if (!started || !ended || quoted || depth !== 0) throw new Error();
  } catch (error) {
    if (error instanceof Error && (/ZIP|字符限制|层限制/u.test(error.message) || error.name === 'ResourceCapacityError')) throw error;
    throw new Error(`${where} 不是有效的 UTF-8 JSON。`);
  } finally { pauseTiming(); }
}
