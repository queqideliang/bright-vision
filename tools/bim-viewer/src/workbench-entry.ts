type Tool = 'quantity' | 'review' | 'export';

/** The enclosing first-party workspace owns navigation for this viewer. */
export function workbenchParentPath(): string | null {
  try {
    if (window.parent === window || window.localBim || !['https:', 'http:'].includes(window.location.protocol)
      || window.location.pathname !== '/bim-viewer/index.html' || window.parent.location.origin !== window.location.origin) return null;
    const path = window.parent.location.pathname;
    return /^\/workbench\/?$/u.test(path) || /^\/models\/[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}\/?$/iu.test(path) ? path : null;
  } catch { return null; }
}

/** Only the website's viewer supports opening a workbench destination by URL. */
export function workbenchEntry(location: Pick<Location, 'protocol' | 'pathname' | 'search'>, desktop: boolean): { tool?: Tool; demo?: boolean } {
  if (desktop || !['https:', 'http:'].includes(location.protocol) || location.pathname !== '/bim-viewer/index.html') return {};
  const query = new URLSearchParams(location.search);
  if ([...query.keys()].some(key => !['tool', 'demo'].includes(key)) || query.getAll('tool').length > 1 || query.getAll('demo').length > 1) return {};
  const tool = query.get('tool');
  if (tool !== null && tool !== 'quantity' && tool !== 'review' && tool !== 'export') return {};
  if (query.has('demo') && query.get('demo') !== '1') return {};
  return { tool: tool ?? undefined, demo: query.has('demo') };
}
