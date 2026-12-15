import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';

export async function waitForLocalSymbols(page) {
  const loaded = await page.evaluate(async () => {
    const faces = await document.fonts.load('20px "Material Symbols Rounded"'); await document.fonts.ready;
    return { faces: faces.length, symbols: document.fonts.check('20px "Material Symbols Rounded"'), external: performance.getEntriesByType('resource')
      .filter(entry => /\.(?:woff2?|ttf)(?:\?|$)/.test(entry.name)).filter(entry => new URL(entry.name).origin !== location.origin).map(entry => entry.name) };
  });
  assert(loaded.faces > 0 && loaded.symbols, 'Real host must serve its local Material Symbols WOFF2 before screenshots');
  assert.deepEqual(loaded.external, [], 'Visual checks must not depend on external font services');
}

// Executed in the page, not Node. Walk open source/card shadow roots explicitly.
export function measureRemarks(root) {
  const roots = [root.shadowRoot];
  for (let index = 0; index < roots.length; index++) for (const node of roots[index].querySelectorAll('*')) if (node.shadowRoot) roots.push(node.shadowRoot);
  const visible = node => node.getClientRects().length > 0;
  const controls = roots.flatMap(root => [...root.querySelectorAll('button,select,input,textarea')]).filter(visible);
  const comments = roots.flatMap(root => [...root.querySelectorAll('.comment-text')]).filter(visible);
  return { width: innerWidth, rootFontSize: parseFloat(getComputedStyle(document.documentElement).fontSize), overflow: document.documentElement.scrollWidth > innerWidth + 1,
    // Textareas/code/transcripts are intentionally scrollable; scrollHeight alone
    // is not evidence that original comments or action labels were truncated.
    clipped: controls.filter(node => node.tagName === 'BUTTON' && (node.scrollWidth > node.clientWidth + 3 || node.scrollHeight > node.clientHeight + 3) ||
      node.tagName === 'SELECT' && node.scrollWidth > node.clientWidth + 3).map(node => node.getAttribute('aria-label') ?? node.textContent),
    buttons: controls.filter(node => node.tagName === 'BUTTON').map(node => parseFloat(getComputedStyle(node).fontSize)),
    inputs: controls.filter(node => ['SELECT', 'TEXTAREA', 'INPUT'].includes(node.tagName) && !['checkbox', 'radio'].includes(node.type)).map(node => parseFloat(getComputedStyle(node).fontSize)),
    comments: comments.map(node => ({ size: parseFloat(getComputedStyle(node).fontSize), clipped: node.scrollHeight > node.clientHeight + 2 || node.scrollWidth > node.clientWidth + 2 })),
    columns: roots.flatMap(root => [...root.querySelectorAll('.remark-columns')]).filter(visible).map(node => {
      const article = node.closest('.remark'), style = getComputedStyle(article);
      const width = article.getBoundingClientRect().width - parseFloat(style.borderLeftWidth) - parseFloat(style.borderRightWidth) - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
      return { width, count: getComputedStyle(node).gridTemplateColumns.split(' ').filter(Boolean).length };
    }) };
}

const errorDetails = error => ({ name: error?.name ?? 'Error', message: error?.message ?? String(error), stack: error?.stack ?? null });
export async function saveUnifiedFailure(page, output, error, state) {
  const captures = [
    { path: 'unified-failure.png', action: async () => {
      await page.evaluate(async () => { await document.fonts.load('20px "Material Symbols Rounded"'); await document.fonts.ready; });
      await page.screenshot({ path: join(output, 'unified-failure.png'), fullPage: false, timeout: 10000 });
    } },
    { path: 'unified-failure-dom.json', action: async () => {
      const dom = await page.evaluate(() => {
        const shadows = [];
        function collect(root, prefix) {
          for (const [index, node] of [...root.querySelectorAll('*')].entries()) if (node.shadowRoot) {
            const host = `${prefix}/${node.localName}[${index}]`; shadows.push({ host, html: node.shadowRoot.innerHTML }); collect(node.shadowRoot, host);
          }
        }
        collect(document, 'document'); return { document: document.documentElement.outerHTML, shadows };
      });
      await writeFile(join(output, 'unified-failure-dom.json'), JSON.stringify(dom, null, 2));
    } },
    { path: 'unified-failure-sources.json', action: async () => {
      const data = await page.evaluate(() => {
        const root = document.querySelector('tg-remarks'), attempt = action => { try { return action(); } catch (error) { return { error: error.message }; } };
        return { url: location.href, rootConnected: root?.isConnected, context: root?.context, filter: root?.filter, discovery: root?.discovery,
          controller: root?.controller ? { context: root.controller.context, discovery: root.controller.discovery, disposed: root.controller.disposed, pending: !!root.controller.pending,
            operations: [...root.controller.operations.keys()] } : null,
          records: root?.records?.map(record => ({ id: record.id, pluginId: record.pluginId, element: record.element, entry: record.entry, order: record.order, state: record.state, error: record.error,
            connected: record.elementNode?.isConnected, context: record.elementNode?.context, projection: attempt(() => record.elementNode?.readRemarks()),
            profile: record.elementNode?.profile, modelError: record.elementNode?.modelError })),
          sources: [...(root?.sources?.values() ?? [])].map(source => ({ id: source.id, error: source.error, snapshot: source.snapshot,
            connection: { current: attempt(() => source.connection.current()), scope: source.connection.scope, disposed: source.connection.disposed, panels: source.connection.panels.size } })),
          cards: [...(root?.shadowRoot?.querySelectorAll('tg-remarks-card') ?? [])].map(card => ({ rowId: card.row?.id, key: card.row?.item.key,
            sourceId: card.row?.sourceId, hidden: card.hidden, connected: card.isConnected, panelError: card.panelError })) };
      });
      await writeFile(join(output, 'unified-failure-sources.json'), JSON.stringify(data, null, 2));
    } },
    { path: 'unified-diagnostics.json', action: () => writeFile(join(output, 'unified-diagnostics.json'), JSON.stringify({ originalError: errorDetails(error), ...state }, null, 2)) },
  ];
  const results = await Promise.allSettled(captures.map(capture => capture.action()));
  await writeFile(join(output, 'unified-failure-artifacts.json'), JSON.stringify(captures.map((capture, index) => ({ path: capture.path, state: results[index].status,
    ...(results[index].status === 'rejected' ? { error: errorDetails(results[index].reason) } : {}) })), null, 2));
}
