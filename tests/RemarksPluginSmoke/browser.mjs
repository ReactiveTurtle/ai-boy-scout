import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { execFileSync } from 'node:child_process';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.argv[2] ?? `artifacts/remarks-plugin-${process.env.BOY_SCOUT_VERIFY_SESSION}`);
await mkdir(output, { recursive: true });
execFileSync(process.execPath, ['scripts/build-plugin-ui.mjs', join(output, 'packages'), '--package', 'src/Plugins/Remarks'], { stdio: 'inherit' });
const pluginCode = await readFile(join(output, 'packages/remarks/ui/main.js'));
const symbolFontPath = '/fonts/material-symbols-rounded-10ecc147.woff2';
const symbolFont = await readFile('src/TodoGraph.WebApp/public' + symbolFontPath);
const { build } = await import(pathToFileURL(resolve('src/TodoGraph.WebApp/node_modules/esbuild/lib/main.js')));
const fixtures = await Promise.all(['local', 'remote', 'legacy'].map(async name => {
  const manifest = JSON.parse(await readFile(`tests/RemarksPluginSmoke/fixtures/${name}/plugin.json`, 'utf8'));
  const declaration = manifest.contributions[0];
  const bundle = await build({ entryPoints: ['tests/RemarksPluginSmoke/fixtures/source.mjs'], write: false, bundle: true, format: 'esm', platform: 'browser',
    define: { SOURCE_FIXTURE: JSON.stringify({ id: manifest.id, element: declaration.element, legacy: name === 'legacy' }) } });
  return { ...manifest, declaration, code: bundle.outputFiles[0].text, available: name !== 'legacy', error: false, hasMore: false, order: declaration.order };
}));
const projectId = '11111111-1111-1111-1111-111111111111', directory = 'C:/fixture/remarks';
const longText = 'Длинный русский комментарий не должен обрезаться или превращаться в HTML. '.repeat(100) + '\n<img src=x onerror="globalThis.attacked=true">\nПоследняя строка замечания.';
const longAuthor = 'Ревьюер с очень длинным русским именем — ' + 'Фамилия'.repeat(12) + ' <img src=x onerror=globalThis.authorAttack=true>';
const literalCode = 'const unsafe = "<img onerror=attack()>";\n\nconst value = 42;\n// Полный сохранённый исходный код';
const longPath = 'src/ExtranetWeb/ClientApp/src/Directives/EditServiceScheduleGuestsPricesCard/IEditServiceScheduleGuestsPricesCardScope.ts';
const writes = [], imports = [], reads = [], errors = [], geometry = [], httpRequests = [], browserConsole = [], failedRequests = [];
let releaseRemote; const remoteGate = new Promise(resolve => releaseRemote = resolve); let gateRemote = true;
let releaseLate; const lateGate = new Promise(resolve => releaseLate = resolve); let gateLate = false;
let epoch = 1, remoteEarlier = false, remoteAuthor = 'Анна Смирнова';
function snapshot(fixture) {
  const local = fixture.id === 'fixture-local';
  return { loaded: true, loading: false, error: null, updatedAt: '2026-11-26T12:00:00Z', hasMore: fixture.hasMore,
    ...(local ? { presentation: { kind: 'local', label: 'Локальное', icon: 'sticky_note_2', tone: 'blue' } } : {}),
    items: [{ key: fixture.id + ':root', createdAt: local ? '2026-11-26T10:00:00Z' : remoteEarlier ? '2026-11-26T09:00:00Z' : '2026-11-26T11:00:00Z', text: local ? longText : 'Исходный удалённый **Markdown**\n\n<script>globalThis.attacked=true</script>', format: local ? 'plain' : 'markdown',
      author: local ? null : remoteAuthor, path: 'очень-длинный-каталог/оригинальный-файл.ts', lineLabel: 'L17–20', closedLocally: false,
      status: { label: 'Открыто', tone: 'neutral' }, externalStatus: local ? null : 'Внешний сервис: закрыто', hasAnalysis: true,
      code: { state: 'ready', path: longPath, text: literalCode, firstLine: 17 } }] };
}
const summary = fixture => ({ id: fixture.id, name: fixture.name, version: fixture.version, ownerProjectId: null, available: fixture.available,
  reason: fixture.available ? null : 'Источник выключен для проекта', contractVersion: null, contributionSlots: ['worktree.remarks'] });
const description = fixture => ({ ...summary(fixture), api: null, contributions: [{ ...fixture.declaration, order: fixture.order, entry: `/api/plugins/${fixture.id}/assets/ui/main.js?v=1` }] });
const server = createServer(async (request, response) => {
  try {
    const url = new URL(request.url, 'http://127.0.0.1');
    const requestLog = { method: request.method, path: url.pathname + url.search, status: null };
    httpRequests.push(requestLog); response.once('finish', () => { requestLog.status = response.statusCode; });
    const json = (value, status = 200) => { response.writeHead(status, { 'Content-Type': 'application/json', 'Cache-Control': 'no-store' }); response.end(JSON.stringify(value)); };
    if (!['GET', 'HEAD'].includes(request.method)) { writes.push({ path: url.pathname, method: request.method }); return json({ ok: true }); }
    if (url.pathname === '/') {
      response.writeHead(200, { 'Content-Type': 'text/html' });
      return response.end(`<!doctype html><html lang="ru"><head><meta charset="utf-8"><title>Remarks plugin source-contract fixture</title><style>@font-face{font-family:'Material Symbols Rounded';font-style:normal;font-weight:100 700;font-display:block;src:url('${symbolFontPath}') format('woff2')}html{font-size:100%}body{margin:20px;background:#f4f6f3;font-family:Arial,sans-serif}button,textarea,select{font:inherit}</style></head><body><main><tg-remarks></tg-remarks></main><script type="module">import '/api/plugins/remarks/assets/ui/main.js'; document.querySelector('tg-remarks').context=${JSON.stringify({ projectId, directory, epoch, active: true })};</script></body></html>`);
    }
    if (url.pathname === symbolFontPath) { response.writeHead(200, { 'Content-Type': 'font/woff2', 'X-Content-Type-Options': 'nosniff' }); return response.end(symbolFont); }
    if (url.pathname === '/api/plugins/remarks/assets/ui/main.js') { response.writeHead(200, { 'Content-Type': 'text/javascript' }); return response.end(pluginCode); }
    if (url.pathname === '/api/plugin-catalog') return json({ slots: [{ id: 'worktree.remarks' }], plugins: [...fixtures.map(summary),
      { id: 'fixture-foreign', name: 'Чужой', version: '1', ownerProjectId: 'other-project', available: true, contributionSlots: ['worktree.remarks'] },
      { id: 'fixture-unrelated', name: 'Не источник', version: '1', ownerProjectId: null, available: true, contributionSlots: ['worktree.tab'] }] });
    const fixture = fixtures.find(item => url.pathname === `/api/plugin-catalog/${item.id}` || url.pathname.startsWith(`/api/plugins/${item.id}/`));
    if (!fixture) return json({ error: 'Unknown/foreign plugin: no import permitted' }, 404);
    if (url.pathname === `/api/plugin-catalog/${fixture.id}`) {
      if (fixture.id === 'fixture-remote' && gateRemote) await remoteGate;
      return json(description(fixture));
    }
    if (url.pathname === `/api/plugins/${fixture.id}/assets/ui/main.js`) {
      imports.push(fixture.id);
      if (!fixture.available) return json({ error: 'Disabled package' }, 403);
      response.writeHead(200, { 'Content-Type': 'text/javascript' }); return response.end(fixture.code);
    }
    if (url.pathname === `/api/plugins/${fixture.id}/projects/${projectId}/state`) {
      reads.push(fixture.id);
      if (!fixture.available) return json({ error: 'Disabled' }, 403);
      if (fixture.id === 'fixture-local' && gateLate) await lateGate;
      if (fixture.error) return json({ error: 'Fixture read error' }, 503);
      return json(snapshot(fixture));
    }
    return json({ error: 'No route' }, 404);
  } catch (error) { response.writeHead(500); response.end(error.message); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const base = `http://127.0.0.1:${server.address().port}`;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] }).catch(async error => {
  releaseRemote(); releaseLate(); await new Promise(resolve => server.close(resolve)); throw error;
});
const context = await browser.newContext({ viewport: null });
await context.addInitScript(() => {
  // Browser-only stub: never request permissions or touch the user's clipboard.
  const clipboard = { writtenText: [] };
  globalThis.__remarksClipboard = clipboard;
  Object.defineProperty(navigator, 'clipboard', { configurable: true, value: {
    async writeText(text) { clipboard.writtenText.push(text); },
  } });
});
const page = await context.newPage(); page.setDefaultTimeout(30000); page.on('pageerror', error => errors.push(error.message));
page.on('console', message => { if (['error', 'warning'].includes(message.type())) browserConsole.push({ type: message.type(), text: message.text(), location: message.location() }); });
page.on('requestfailed', request => failedRequests.push({ method: request.method(), url: request.url(), error: request.failure()?.errorText }));
const root = page.locator('tg-remarks'), local = page.locator('tg-fixture-local'), remote = page.locator('tg-fixture-remote');
const card = key => page.locator('tg-remarks-card').filter({ has: page.locator(`article[data-comment-id="${key}"]`) });
const visibleCards = () => page.locator('tg-remarks-card:visible');
const recheck = async () => root.getByRole('button', { name: 'Перечитать данные', exact: true }).click();
const refreshCatalog = () => root.evaluate(node => node.controller.refresh());
const waitCards = count => page.waitForFunction(count => [...document.querySelector('tg-remarks').shadowRoot.querySelectorAll('tg-remarks-card')].filter(node => !node.hidden).length === count, count);
async function layout(name, scale = 1) {
  const loadedSymbolFaces = await page.evaluate(async () => {
    const faces = await document.fonts.load('20px "Material Symbols Rounded"');
    await document.fonts.ready;
    return faces.length;
  });
  assert(loadedSymbolFaces > 0, 'Local Material Symbols font must load before visual measurement/screenshots');
  const result = await root.evaluate(root => {
    const roots = [root.shadowRoot];
    for (let index = 0; index < roots.length; index++) for (const node of roots[index].querySelectorAll('*')) if (node.shadowRoot) roots.push(node.shadowRoot);
    const visible = node => node.getClientRects().length && !node.closest('[hidden]');
    return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      controls: roots.flatMap(root => [...root.querySelectorAll('button,select,textarea')]).filter(visible).map(node => ({ label: node.getAttribute('aria-label') || node.textContent, size: parseFloat(getComputedStyle(node).fontSize), clipped: node.scrollWidth > node.clientWidth + 3 && getComputedStyle(node).overflowX !== 'auto' })),
      comments: roots.flatMap(root => [...root.querySelectorAll('.comment-text')]).filter(visible).map(node => ({ size: parseFloat(getComputedStyle(node).fontSize), clipped: node.scrollHeight > node.clientHeight + 2 })),
      files: roots.flatMap(root => [...root.querySelectorAll('.remark-file-heading')]).filter(visible).map(node => {
        const icon = node.firstElementChild.getBoundingClientRect(), path = node.querySelector('.remark-file').getBoundingClientRect();
        return { sameRow: Math.abs(icon.top - path.top) < 2, pathAfterIcon: path.left >= icon.right, clipped: node.scrollWidth > node.clientWidth + 1 };
      }),
      codeHeaders: roots.flatMap(root => [...root.querySelectorAll('.original-code')]).filter(visible).map(node => {
        const header = node.querySelector('.code-toolbar'), hint = node.querySelector('.selection-hint');
        return { width: node.clientWidth, height: header.getBoundingClientRect().height,
          hintInHeader: header.contains(hint), hintVisible: hint.getClientRects().length > 0,
          described: node.querySelector('.code-scroll').getAttribute('aria-describedby') === hint.id };
      }),
      authors: roots.flatMap(root => [...root.querySelectorAll('.comment-author-name')]).filter(visible).map(node => ({ size: parseFloat(getComputedStyle(node).fontSize), clipped: node.scrollHeight > node.clientHeight + 2 || node.scrollWidth > node.clientWidth + 1 })),
      columns: roots.flatMap(root => [...root.querySelectorAll('.remark-columns')]).map(node => getComputedStyle(node).gridTemplateColumns) };
  });
  assert.equal(result.overflow, false, name); assert(result.controls.every(control => control.size >= 14 * scale && !control.clipped), name);
  assert(result.comments.every(comment => comment.size >= 16 * scale && !comment.clipped), name);
  assert(result.files.every(file => file.sameRow && file.pathAfterIcon && !file.clipped), name + ': file icon and wrapping path stay aligned');
  assert(result.codeHeaders.every(header => header.hintInHeader && header.hintVisible && header.described), name + ': selection guidance stays visible in the compact toolbar');
  assert(result.codeHeaders.filter(header => header.width >= 700 * scale).every(header => header.height <= 60 * scale), name + ': wide code toolbar does not use a separate instruction row');
  assert(result.authors.every(author => author.size >= 16 * scale && !author.clipped), name);
  geometry.push({ name, ...result }); await page.screenshot({ path: join(output, `${name}.png`), fullPage: false });
}
const errorDetails = error => ({ name: error?.name ?? 'Error', message: error?.message ?? String(error), stack: error?.stack ?? null });
async function failureArtifacts(error) {
  const captures = [
    { path: 'failure.png', action: async () => {
      await page.evaluate(async () => { await document.fonts.load('20px "Material Symbols Rounded"'); await document.fonts.ready; });
      await page.screenshot({ path: join(output, 'failure.png'), fullPage: false, timeout: 10000 });
    } },
    { path: 'failure-dom.json', action: async () => {
      const dom = await page.evaluate(() => {
        const shadows = [];
        function collect(root, prefix) {
          for (const [index, node] of [...root.querySelectorAll('*')].entries()) if (node.shadowRoot) {
            const host = `${prefix}/${node.localName}[${index}]`;
            shadows.push({ host, html: node.shadowRoot.innerHTML }); collect(node.shadowRoot, host);
          }
        }
        collect(document, 'document');
        return { document: document.documentElement.outerHTML, shadows };
      });
      await writeFile(join(output, 'failure-dom.json'), JSON.stringify(dom, null, 2));
    } },
    { path: 'failure-sources.json', action: async () => {
      const sources = await page.evaluate(() => {
        const root = document.querySelector('tg-remarks');
        const attempt = action => { try { return action(); } catch (error) { return { diagnosticError: error.message }; } };
        const nodeInfo = node => node ? { tag: node.localName, isConnected: node.isConnected, context: node.context,
          sourceLoading: node.loading, sourceTicket: node.ticket, sourceDisconnected: node.disconnected,
          projection: attempt(() => typeof node.readRemarks === 'function' ? node.readRemarks() : null) } : null;
        return { url: location.href, remarksDefined: !!customElements.get('tg-remarks'), rootConnected: root?.isConnected,
          context: root?.context, filter: root?.filter, showLocal: root?.showLocal, discovery: root?.discovery,
          controller: root?.controller ? { context: root.controller.context, discovery: root.controller.discovery, disposed: root.controller.disposed,
            revision: root.controller.revision, pendingCatalog: !!root.controller.pending, resolvingPlugins: [...root.controller.operations.keys()] } : null,
          controlsConnected: root?.sourceControls?.isConnected,
          records: (root?.records ?? []).map(record => ({ id: record.id, pluginId: record.pluginId, slot: record.slot, element: record.element,
            entry: record.entry, order: record.order, state: record.state, error: record.error, mounting: !!record.mountAbort,
            node: nodeInfo(record.elementNode), containerConnected: root.shells.get(record.id)?.mount.isConnected })),
          sources: [...(root?.sources?.values() ?? [])].map(source => ({ id: source.id, title: source.title, error: source.error, snapshot: source.snapshot,
            connection: { scope: source.connection.scope, current: attempt(() => source.connection.current()), connected: source.connection.connected,
              disposed: source.connection.disposed, refreshing: source.connection.refreshing, split: source.connection.splitPresentation, panels: source.connection.panels.size },
            node: nodeInfo(source.element) })),
          cards: [...(root?.shadowRoot?.querySelectorAll('tg-remarks-card') ?? [])].map(card => ({ hidden: card.hidden, rowId: card.row?.id,
            sourceId: card.row?.sourceId, key: card.row?.item.key, closedLocally: card.row?.item.closedLocally, connected: card.isConnected,
            rect: { width: card.getBoundingClientRect().width, height: card.getBoundingClientRect().height }, panelError: card.panelError })),
          fonts: { status: document.fonts.status, symbols: document.fonts.check('20px "Material Symbols Rounded"') },
          clipboardStubWrites: globalThis.__remarksClipboard?.writtenText.length };
      });
      await writeFile(join(output, 'failure-sources.json'), JSON.stringify(sources, null, 2));
    } },
    { path: 'failure-errors.json', action: async () => {
      await writeFile(join(output, 'failure-errors.json'), JSON.stringify({ originalError: errorDetails(error), pageErrors: errors,
        browserConsole, failedRequests, httpRequests, imports, reads, writes, geometry,
        fixtureState: fixtures.map(fixture => ({ id: fixture.id, available: fixture.available, error: fixture.error, order: fixture.order, hasMore: fixture.hasMore })) }, null, 2));
    } },
  ];
  const results = await Promise.allSettled(captures.map(capture => capture.action()));
  await writeFile(join(output, 'failure-artifacts.json'), JSON.stringify(captures.map((capture, index) => ({ path: capture.path,
    state: results[index].status, ...(results[index].status === 'rejected' ? { error: errorDetails(results[index].reason) } : {}) })), null, 2));
}
let scenarioError = null;
try {
  await page.goto(base);
  await card('fixture-local:root').waitFor();
  assert.equal(await remote.count(), 0, 'A slow independent source does not block local reading');
  assert.match(await root.getByRole('combobox', { name: 'Фильтр замечаний' }).inputValue(), /open/);
  assert.match(await root.getByRole('combobox', { name: 'Фильтр замечаний' }).locator('option:checked').textContent(), /—/, 'Incomplete total is not a confirmed count');
  gateRemote = false; releaseRemote(); await card('fixture-remote:root').waitFor(); await waitCards(2);
  await remote.getByRole('combobox', { name: 'Модель источника: fixture-remote' }).waitFor();
  await remote.getByRole('combobox', { name: 'Редакция источника: fixture-remote' }).waitFor();
  assert.equal(writes.length, 0, 'Discovery, mount and rendering do not write');
  assert(!imports.includes('fixture-legacy') && !imports.includes('fixture-foreign') && !imports.includes('fixture-unrelated'));
  assert.equal(await page.evaluate(() => globalThis.attacked), undefined, 'Comment/Markdown/code never execute raw HTML');
  assert.equal(await card('fixture-local:root').locator('.comment-text').textContent(), longText);
  assert.equal(await card('fixture-local:root').locator('.comment-author-name').textContent(), 'Автор не указан', 'An unknown source author is not guessed to be the current human');
  assert.equal(await card('fixture-local:root').locator('.comment-block').getAttribute('data-author-known'), 'false');
  assert.equal(await card('fixture-remote:root').locator('.comment-author-name').textContent(), remoteAuthor, 'Source author is attached to the original remark, not technical metadata');
  assert.equal(await card('fixture-remote:root').locator('.comment-note-heading time').getAttribute('datetime'), '2026-11-26T11:00:00Z');
  assert.equal(await card('fixture-remote:root').locator('.remark-location').getByText(remoteAuthor, { exact: true }).count(), 0, 'The author is not duplicated in the technical source line');
  const placement = await card('fixture-remote:root').evaluate(card => {
    const root = card.shadowRoot, left = root.querySelector('.remark-source-column'), content = root.querySelector('.comment-content');
    const author = content.querySelector('.comment-author-name'), text = content.querySelector('.comment-text');
    return { metadataLeft: ['.remark-heading', '.remark-file-heading', '.remark-badges'].every(selector => left.contains(root.querySelector(selector))),
      authorWithText: content.contains(author) && content.contains(text), aligned: Math.abs(author.getBoundingClientRect().left - text.getBoundingClientRect().left) < 1,
      authorBeforeText: !!(author.compareDocumentPosition(text) & Node.DOCUMENT_POSITION_FOLLOWING),
      contextBeforeComment: !!(root.querySelector('.remark-code-context').compareDocumentPosition(content) & Node.DOCUMENT_POSITION_FOLLOWING),
      tagsInsideComment: root.querySelector('.comment-block').contains(root.querySelector('.remark-badges')),
      originalPath: root.querySelector('.remark-file').textContent };
  });
  assert(placement.metadataLeft && placement.authorWithText && placement.aligned && placement.authorBeforeText && placement.contextBeforeComment && placement.tagsInsideComment,
    'Author is directly above the comment body in one aligned content block, with file/code above and statuses attached on the left');
  assert.equal(placement.originalPath, longPath);
  remoteAuthor = longAuthor;
  await remote.evaluate(node => node.refreshRemarks());
  await card('fixture-remote:root').getByText(remoteAuthor, { exact: true }).waitFor();
  assert.equal(await card('fixture-remote:root').locator('.comment-note-heading img').count(), 0, 'Author text is not interpreted as HTML');
  assert.equal(await page.evaluate(() => globalThis.authorAttack), undefined);
  await layout('remark-author-long-wide');
  remoteAuthor = '   '; await remote.evaluate(node => node.refreshRemarks());
  await card('fixture-remote:root').getByText('Автор не указан', { exact: true }).waitFor();
  remoteAuthor = 'Анна Смирнова'; await remote.evaluate(node => node.refreshRemarks());
  await card('fixture-remote:root').getByText(remoteAuthor, { exact: true }).waitFor();
  await card('fixture-remote:root').locator('.comment-block').evaluate(node => node.scrollIntoView({ block: 'center' }));
  await layout('remark-author-note-wide');
  await card('fixture-remote:root').getByText('Внешний сервис: закрыто', { exact: true }).waitFor();
  await card('fixture-remote:root').getByLabel('Локальная отметка: У нас: открыто', { exact: true }).waitFor();
  assert.equal(await card('fixture-remote:root').locator('.local-status-label').textContent(), 'У нас: открыто');
  await layout('remarks-wide');
  const sourceLayout = await root.evaluate(root => [...root.sources.values()].map(source => {
    const shell = root.shells.get(source.id), time = shell.footer.querySelector('time');
    return { updatedAt: source.snapshot.updatedAt, renderedAt: time?.dateTime,
      footerInsideCard: shell.root.contains(shell.footer), timeInHeading: !!shell.header.querySelector('time') };
  }));
  assert(sourceLayout.every(source => source.footerInsideCard && source.updatedAt === source.renderedAt && !source.timeInHeading), 'Each source keeps its actual successful-read time inside its own card footer.');
  assert.equal(await root.locator('.remarks-filters').getByRole('button', { name: 'Перечитать данные', exact: true }).count(), 1, 'Filter controls and their refresh share one visible toolbar.');

  const reply = card('fixture-local:root').getByRole('textbox', { name: 'Ответ источника' });
  await reply.fill('Черновик ответа остаётся у владельца');
  const handle = await reply.elementHandle();
  await root.getByRole('checkbox', { name: 'Показывать локальные' }).uncheck(); await waitCards(1);
  await root.getByRole('checkbox', { name: 'Показывать локальные' }).check(); await waitCards(2);
  assert.equal(await reply.inputValue(), 'Черновик ответа остаётся у владельца');
  assert.equal(await handle.evaluate(node => node.isConnected), true, 'Filter does not detach the source-owned draft');
  await root.getByRole('combobox', { name: 'Фильтр замечаний' }).selectOption('closed'); await waitCards(0);
  await root.getByRole('combobox', { name: 'Фильтр замечаний' }).selectOption('all'); await waitCards(2);
  assert.equal(await reply.inputValue(), 'Черновик ответа остаётся у владельца');
  remoteEarlier = true; await remote.evaluate(node => node.refreshRemarks());
  assert.equal(await handle.evaluate(node => node.isConnected), true, 'Date reorder retains card/panel identity');
  assert.equal(await reply.inputValue(), 'Черновик ответа остаётся у владельца');
  const disconnectedBefore = await local.evaluate(node => node.disconnected);
  fixtures[0].order = 60; await refreshCatalog();
  await page.waitForFunction(() => document.querySelector('tg-remarks').records.find(record => record.pluginId === 'fixture-local')?.order === 60);
  assert.equal(await local.evaluate(node => node.disconnected), disconnectedBefore, 'Contribution reprioritization preserves the source instance');
  fixtures[0].error = true; await local.evaluate(node => node.refreshRemarks());
  await root.getByText('Показаны последние успешно прочитанные данные. Время не обновлено.', { exact: true }).waitFor();
  const sourceProblem = root.locator('.source-problem').filter({ hasText: 'Источник не смог обновить данные' });
  assert.equal(await sourceProblem.getAttribute('role'), 'alert');
  await sourceProblem.getByRole('button', { name: 'Повторить чтение Локальный источник', exact: true }).waitFor();
  await sourceProblem.getByText('Другие источники и их действия остаются доступны.', { exact: true }).waitFor();
  await layout('remarks-source-error');
  assert.equal(await card('fixture-local:root').locator('.comment-text').textContent(), longText);
  assert.equal(await reply.inputValue(), 'Черновик ответа остаётся у владельца');
  assert.equal(await remote.getByRole('button', { name: 'Перечитать данные владельца' }).isEnabled(), true);
  fixtures[0].error = false; await local.evaluate(node => node.refreshRemarks());

  const code = card('fixture-local:root').locator('tg-remarks-code');
  await code.getByRole('button', { name: 'Копировать код', exact: true }).click();
  assert.deepEqual(await page.evaluate(() => globalThis.__remarksClipboard.writtenText), [literalCode]);
  await code.getByRole('button', { name: 'Выбрать строку 17', exact: true }).click();
  await code.getByRole('button', { name: 'Выбрать строку 19', exact: true }).click({ modifiers: ['Shift'] });
  await code.getByRole('button', { name: 'Копировать строки 17–19', exact: true }).click();
  assert.deepEqual(await page.evaluate(() => globalThis.__remarksClipboard.writtenText), [literalCode, literalCode.split('\n').slice(0, 3).join('\n')]);
  await Promise.all([page.waitForResponse(response => new URL(response.url()).pathname === `/api/plugins/fixture-local/projects/${projectId}/reply`),
    card('fixture-local:root').getByRole('button', { name: 'Отправить ответ источника', exact: true }).click()]);
  assert.equal(writes.length, 1); assert.equal(writes[0].path, `/api/plugins/fixture-local/projects/${projectId}/reply`);

  fixtures[0].available = false; await refreshCatalog(); await local.waitFor({ state: 'detached' }); await waitCards(1);
  assert.equal(await handle.evaluate(node => node.isConnected), false, 'Confirmed disable releases source-owned panels');
  await root.getByText('Источник выключен для проекта', { exact: true }).first().waitFor();
  assert.equal(await remote.getByRole('button', { name: 'Перечитать данные владельца' }).isEnabled(), true);
  fixtures[0].available = true; await refreshCatalog(); await local.waitFor(); await waitCards(2);
  fixtures[2].available = true; await refreshCatalog(); await card('fixture-legacy:root').waitFor(); await waitCards(3);
  assert.equal(await card('fixture-legacy:root').getByRole('textbox', { name: 'Ответ источника' }).count(), 1, 'Legacy discussion panel remains compatible');
  fixtures[1].hasMore = true; await remote.evaluate(node => node.refreshRemarks());
  await root.getByRole('button', { name: 'Предыдущие замечания: Удалённый источник', exact: true }).click();
  assert.equal(await remote.evaluate(node => node.readRemarks().hasMore), false);
  await layout('remarks-wide-final');
  const session = await context.newCDPSession(page), windowInfo = await session.send('Browser.getWindowForTarget');
  await session.send('Browser.setWindowBounds', { windowId: windowInfo.windowId, bounds: { windowState: 'normal' } });
  await session.send('Browser.setWindowBounds', { windowId: windowInfo.windowId, bounds: { width: 700, height: 950 } });
  await layout('remarks-narrow');
  await page.evaluate(() => { document.documentElement.style.fontSize = '125%'; }); await layout('remarks-narrow-125', 1.25);
  await card('fixture-local:root').evaluate(node => node.scrollIntoView({ block: 'start' }));
  await layout('remarks-narrow-card-125', 1.25);
  remoteAuthor = longAuthor; await remote.evaluate(node => node.refreshRemarks());
  await card('fixture-remote:root').getByText(remoteAuthor, { exact: true }).waitFor();
  await card('fixture-remote:root').locator('.comment-block').evaluate(node => node.scrollIntoView({ block: 'start' }));
  await layout('remark-author-long-narrow-125', 1.25);
  remoteAuthor = 'Анна Смирнова'; await remote.evaluate(node => node.refreshRemarks());
  await card('fixture-remote:root').getByText(remoteAuthor, { exact: true }).waitFor();
  await card('fixture-remote:root').locator('.comment-block').evaluate(node => node.scrollIntoView({ block: 'center' }));
  await layout('remark-author-note-narrow-125', 1.25);

  gateLate = true; const lateRead = local.evaluate(node => node.refreshRemarks()).catch(() => {});
  await page.waitForFunction(() => document.querySelector('tg-remarks').sources.size === 3);
  epoch++;
  await root.evaluate((node, context) => { node.context = context; }, { projectId, directory: directory + '-new', epoch, active: true });
  gateLate = false; releaseLate(); await lateRead;
  await page.waitForFunction(epoch => [...document.querySelector('tg-remarks').sources.values()].every(source => source.connection.scope.epoch === epoch), epoch);
  const old = await local.elementHandle(); await root.evaluate(node => node.remove());
  assert.equal(await old.evaluate(node => node.isConnected), false);
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'results.json'), JSON.stringify({ fixtureOnly: true, writes, imports, reads, geometry, errors }, null, 2));
  console.log('PASS fixture Chrome integration. This proves the generic consumer/UI protocol, not real provider or installed-host integration. Output: ' + output);
} catch (error) {
  scenarioError = error;
  try { await failureArtifacts(error); }
  catch (captureError) { console.error('Failure diagnostics could not be fully saved:', captureError); }
  throw error; // Diagnostics must never replace the actual failing assertion/exception.
} finally {
  releaseRemote(); releaseLate();
  const cleanup = await Promise.allSettled([browser.close(), new Promise((resolve, reject) => server.close(error => error ? reject(error) : resolve()))]);
  for (const result of cleanup) if (result.status === 'rejected') {
    if (scenarioError) console.error('Secondary cleanup failure (original scenario error preserved):', result.reason);
    else throw result.reason;
  }
}
