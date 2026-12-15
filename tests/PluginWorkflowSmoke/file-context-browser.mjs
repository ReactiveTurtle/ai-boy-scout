import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join, resolve, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, directory, folder] = process.argv.slice(2), output = resolve(folder);
const reviewCommentsPath = `/api/plugins/git-changes/projects/${projectId}/review/comments`;
const lineSourcesPath = `/api/plugins/git-changes/projects/${projectId}/line-sources`;
assert(resolve(directory).startsWith(output + sep)); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(60000);
const errors = [], requests = [], geometry = [], network = [], checkpoints = []; let gitReads = 0, phase = 'bootstrap', probeError = null;
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { const path = new URL(request.url()).pathname; if (path.startsWith('/api/')) requests.push({ method: request.method(), path, url: request.url(), at: Date.now(), phase }); if (request.method() === 'GET' && /^\/api\/plugins\/git-(?:changes|commit)\/projects\/[^/]+\/(?:state|parent)$/.test(path)) gitReads++; });
// Observation only: retain every Git GET in the strict counter. No timer suppression,
// route rewriting, request allowance or production behavior changes in this probe.
await page.addInitScript(() => {
  const references = new WeakMap(); let reference = 0;
  const id = value => value && typeof value === 'object' ? (references.has(value) ? references.get(value) : (references.set(value, ++reference), reference)) : null;
  const probe = window.__fileContextProbe = { phase: 'bootstrap', events: [] };
  probe.snapshot = () => {
    const node = document.querySelector('tg-git-changes'), root = node?.shadowRoot, body = root?.querySelector('.viewer-body');
    const anchor = body && [...body.querySelectorAll('[data-code-row]')].find(row => row.getBoundingClientRect().bottom > body.getBoundingClientRect().top);
    return { at: Date.now(), url: location.href, epoch: node?.context?.epoch, revision: node?.revision, state: id(node?.state), parentState: id(node?.parentState),
      viewer: id(body), viewerConnected: body?.isConnected, scrollTop: body?.scrollTop, scrollLeft: body?.scrollLeft, documentScrollTop: document.scrollingElement?.scrollTop,
      anchor: anchor?.dataset.codeRow, anchorTop: anchor && body ? anchor.getBoundingClientRect().top - body.getBoundingClientRect().top : null,
      selected: node?.selected, version: node?.currentFile?.()?.file?.version?.id, loading: node?.loading, parentLoading: node?.parentLoading,
      commentBusy: node?.commentBusy, draft: node?.draft ? { fileId: node.draft.fileId, comparison: node.draft.comparison, line: node.draft.line, text: node.draft.text } : null };
  };
  const originalFetch = window.fetch;
  window.fetch = function (...args) {
    try {
      const input = args[0], init = args[1], url = new URL(typeof input === 'string' || input instanceof URL ? input : input.url, location.href);
      if (url.origin === location.origin && url.pathname.startsWith('/api/')) probe.events.push({ kind: 'fetch', phase: probe.phase, at: Date.now(), time: performance.now(),
        method: init?.method ?? input?.method ?? 'GET', url: url.href, stack: new Error('fixture fetch initiator').stack, snapshot: probe.snapshot() });
    } catch { /* Diagnostic capture must not change fetch behavior. */ }
    return originalFetch.apply(this, args);
  };
  window.addEventListener('pluginchange', event => {
    try { probe.events.push({ kind: 'pluginchange', phase: probe.phase, at: Date.now(), time: performance.now(), detail: event.detail,
      source: event.composedPath()[0]?.localName, stack: new Error('fixture pluginchange dispatch').stack, snapshot: probe.snapshot() }); }
    catch { /* Diagnostic capture must not change event dispatch. */ }
  }, true);
});
let probeCdp;
try {
  probeCdp = await context.newCDPSession(page); await probeCdp.send('Network.enable');
  try { await probeCdp.send('Debugger.enable'); await probeCdp.send('Debugger.setAsyncCallStackDepth', { maxDepth: 16 }); }
  catch (error) { probeError = 'Async initiator stacks unavailable: ' + error.message; }
  probeCdp.on('Network.requestWillBeSent', event => { const url = new URL(event.request.url); if (url.pathname.startsWith('/api/')) network.push({ kind: 'request', phase, at: Date.now(),
    id: event.requestId, timestamp: event.timestamp, wallTime: event.wallTime, method: event.request.method, url: event.request.url, initiator: event.initiator }); });
  probeCdp.on('Network.responseReceived', event => { if (new URL(event.response.url).pathname.startsWith('/api/')) network.push({ kind: 'response', phase, at: Date.now(),
    id: event.requestId, timestamp: event.timestamp, url: event.response.url, status: event.response.status }); });
} catch (error) { probeError = 'CDP initiator capture unavailable: ' + error.message; }
async function mark(name) {
  phase = name;
  const snapshot = await page.evaluate(value => { const probe = window.__fileContextProbe; if (!probe) return null; probe.phase = value; return probe.snapshot(); }, name);
  checkpoints.push({ phase, at: Date.now(), gitReads, snapshot });
}
async function diagnostics() {
  const browserProbe = await page.evaluate(() => { const probe = window.__fileContextProbe; return probe ? { phase: probe.phase, events: probe.events, current: probe.snapshot() } : null; }).catch(() => null);
  return { phase, url: page.url(), gitReads, checkpoints, errors, requests, network, probeError, browserProbe };
}
await context.route('**/*', route => ['127.0.0.1', 'localhost', '[::1]'].includes(new URL(route.request().url()).hostname) ? route.continue() : route.abort());
const widget = page.locator('tg-git-changes'), viewer = widget.locator('.file-viewer');
const line = (side, number) => viewer.locator(`.line-comment-trigger[data-side="${side}"][data-number="${number}"]`);
const more = () => viewer.getByRole('button', { name: 'Подгрузить ещё 20 строк контекста файла rename-new.txt', exact: true }).first();
const all = () => viewer.getByRole('button', { name: 'Подгрузить весь контекст файла rename-new.txt', exact: true }).first();
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-git-changes'); return node?.state && node.parentState?.state === 'Ready' && !node.loading && !node.parentLoading; });
const contextSettled = () => page.waitForFunction(() => !Object.keys(document.querySelector('tg-git-changes')?.contextBusy ?? {}).length);
try {
  await page.goto(`${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory })}`);
  await page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: 'Изменения', exact: true }).click(); await settled();
  await mark('open-parent-file');
  await widget.getByRole('button', { name: 'Открыть Parent: rename-new.txt', exact: true }).click();
  assert.equal(await line('New', 20).count(), 0);
  await line('New', 30).click();
  const editor = viewer.getByRole('textbox', { name: 'Текст замечания worktree', exact: true });
  await editor.fill('Черновик сохраняется при подгрузке скрытого контекста');
  await viewer.getByRole('checkbox', { name: 'Файл просмотрен', exact: true }).click();
  const before = await widget.evaluate(node => ({ draft: JSON.stringify(node.draft), selected: JSON.stringify(node.selected), version: node.currentFile().file.version.id }));
  const body = await viewer.elementHandle(), editorHandle = await editor.elementHandle(); const initialReads = gitReads;
  await mark('context-read-baseline');
  let release, admitted;
  const gate = new Promise(resolve => release = resolve), captured = new Promise(resolve => admitted = resolve);
  const pattern = '**/api/plugins/git-changes/projects/*/context?*';
  await page.route(pattern, async route => { const response = await route.fetch(); assert(response.ok()); admitted(); await gate; await route.fulfill({ response }); });
  await mark('expand-context'); await more().click(); await captured;
  await viewer.getByRole('status', { name: 'Подгружаем контекст файла', exact: true }).waitFor();
  assert.equal(await viewer.locator('.viewer-body').getAttribute('aria-busy'), 'true');
  assert.equal(await editor.inputValue(), 'Черновик сохраняется при подгрузке скрытого контекста');
  await page.screenshot({ path: join(output, 'context-loading.png'), fullPage: true });
  await page.emulateMedia({ reducedMotion: 'reduce' });
  assert.equal(await viewer.locator('.preloader').evaluate(node => getComputedStyle(node, '::before').animationName), 'none');
  await page.emulateMedia({ reducedMotion: 'no-preference' });
  release(); await contextSettled(); await page.unroute(pattern);
  await line('New', 20).waitFor();
  assert.equal(await viewer.getByRole('checkbox', { name: 'Файл просмотрен', exact: true }).getAttribute('aria-checked'), 'true');
  assert.deepEqual(await widget.evaluate(node => ({ draft: JSON.stringify(node.draft), selected: JSON.stringify(node.selected), version: node.currentFile().file.version.id })), before);
  assert(await body.evaluate(node => node.isConnected)); assert(await editorHandle.evaluate(node => node.isConnected), 'Keyed code rows preserve the live composer DOM');
  await mark('context-expanded');
  assert.equal(gitReads, initialReads, 'Context loads only this file, never the Git groups or commit state');
  await page.screenshot({ path: join(output, 'context-plus-20-draft.png'), fullPage: true });
  await viewer.locator('.composer').getByRole('button', { name: 'Отмена', exact: true }).click();
  await line('New', 20).click(); await editor.fill('Замечание к ранее скрытой строке New20');
  await mark('save-new20');
  const saved = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === reviewCommentsPath);
  await viewer.getByRole('button', { name: 'Сохранить замечание', exact: true }).click();
  const response = await saved; assert(response.ok()); const remark = (await response.json()).comment;
  await mark('save-new20-response');
  assert.equal(response.request().postDataJSON().contextLines, 23); assert.equal(remark.target.fileVersion.id, before.version); assert.equal(remark.target.line.text, 'line020');
  await viewer.locator(`.line-discussion [data-comment-id="${remark.id}"]`).waitFor();
  await mark('save-new20-inline-visible');
  assert.equal(gitReads, initialReads, 'Saving a context-line comment does not reload Git');
  const savedBefore = checkpoints.find(item => item.phase === 'save-new20').snapshot;
  const savedAfter = checkpoints.at(-1).snapshot;
  for (const field of ['epoch', 'state', 'parentState', 'viewer', 'version', 'scrollTop'])
    assert.equal(savedAfter[field], savedBefore[field], `Saving a comment preserves ${field}`);
  assert.deepEqual(savedAfter.selected, savedBefore.selected, 'Saving a comment preserves the selected file');
  await line('Old', 18).click(); await line('Old', 20).click({ modifiers: ['Shift'] });
  await editor.fill('Диапазон Old18–20 из подгруженного контекста');
  await mark('save-old18-20');
  const ranged = page.waitForResponse(response => response.request().method() === 'POST' && new URL(response.url()).pathname === reviewCommentsPath);
  await viewer.getByRole('button', { name: 'Сохранить замечание', exact: true }).click();
  const rangeResponse = await ranged; assert(rangeResponse.ok()); const range = (await rangeResponse.json()).comment;
  await mark('save-old18-20-response');
  assert.equal(range.target.line.text, 'line018\nline019\nline020'); assert.equal(range.target.line.endNumber, 20);
  await page.waitForFunction(() => !document.querySelector('tg-git-changes')?.draft);
  await mark('full-context');
  await all().click(); await contextSettled();
  assert.equal(await widget.evaluate(node => node.contextFor(node.currentFile().file).complete), true);
  while (await viewer.getByRole('button', { name: 'Показать ещё 400 строк · Parent', exact: true }).count()) await viewer.getByRole('button', { name: 'Показать ещё 400 строк · Parent', exact: true }).click();
  await line('New', 1).waitFor(); await line('New', 120).waitFor(); assert.equal(await viewer.locator('.context-gap').count(), 0);
  await page.screenshot({ path: join(output, 'context-full-inline-remarks.png'), fullPage: true });
  await mark('explicit-page-reload');
  await page.reload(); await settled();
  const looseRange = viewer.locator(`.file-discussions [data-comment-id="${range.id}"]`); await looseRange.waitFor();
  await looseRange.getByRole('button', { name: 'Показать строку в Diff', exact: true }).click(); await contextSettled();
  await line('Old', 18).waitFor(); await viewer.locator(`.line-discussion [data-comment-id="${range.id}"]`).waitFor();
  await page.route(pattern, route => route.abort('failed'));
  await more().click(); await viewer.locator('.context-error').waitFor(); await contextSettled();
  await page.unroute(pattern); await more().click(); await contextSettled(); assert.equal(await viewer.locator('.context-error').count(), 0);
  await line('New', 30).click(); await editor.fill('Этот черновик останется после обнаружения новой версии');
  const renamed = join(directory, 'rename-new.txt'), content = await readFile(renamed, 'utf8');
  const savedInline = viewer.locator(`.inline-comment[data-comment-id="${remark.id}"]`);
  const refreshFile = viewer.getByRole('button', { name: 'Обновить замечания файла', exact: true });
  await writeFile(renamed, 'inserted above\n' + content);
  await refreshFile.click();
  await savedInline.locator('.line-relevance').filter({ hasText: 'Строка актуальна · L21' }).waitFor();
  assert.equal(await editor.inputValue(), 'Этот черновик останется после обнаружения новой версии');
  await savedInline.scrollIntoViewIfNeeded();
  await page.screenshot({ path: join(output, 'comment-line-shifted.png'), fullPage: true });
  await writeFile(renamed, content.replace('line020', 'human changed selected line'));
  await refreshFile.click();
  await savedInline.locator('.line-relevance').filter({ hasText: 'Строка неактуальна' }).waitFor();
  await viewer.locator(`.inline-comment[data-comment-id="${range.id}"] .line-relevance`).filter({ hasText: 'Строка актуальна' }).waitFor();
  await savedInline.scrollIntoViewIfNeeded();
  await page.screenshot({ path: join(output, 'comment-line-outdated.png'), fullPage: true });
  await more().click(); await contextSettled(); await viewer.locator('.context-error').waitFor();
  assert(await viewer.getByRole('button', { name: 'Сохранить замечание', exact: true }).isDisabled());
  assert.equal(await editor.inputValue(), 'Этот черновик останется после обнаружения новой версии');
  await page.screenshot({ path: join(output, 'context-stale-preserved-draft.png'), fullPage: true });
  await viewer.locator('.composer').getByRole('button', { name: 'Отмена', exact: true }).click();
  await widget.getByRole('button', { name: 'Открыть Parent: контекст[1].txt', exact: true }).click();
  let releaseLate, admittedLate;
  const lateGate = new Promise(resolve => releaseLate = resolve), lateCaptured = new Promise(resolve => admittedLate = resolve);
  await page.route(pattern, async route => { const response = await route.fetch(); assert(response.ok()); admittedLate(); await lateGate; await route.fulfill({ response }); });
  await viewer.getByRole('button', { name: 'Подгрузить ещё 20 строк контекста файла контекст[1].txt', exact: true }).first().click(); await lateCaptured;
  await widget.getByRole('button', { name: 'Открыть Staged: контекст[1].txt', exact: true }).click();
  const selected = await viewer.getAttribute('aria-label'), text = await viewer.locator('table').innerText(); releaseLate(); await contextSettled();
  assert.equal(await viewer.getAttribute('aria-label'), selected); assert.equal(await viewer.locator('table').innerText(), text, 'Late Parent context cannot replace the selected Staged content');
  await page.unroute(pattern);
  async function layout(name, scale) {
    await viewer.locator('.file-header').scrollIntoViewIfNeeded();
    const evidence = await widget.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
      controls: [...node.shadowRoot.querySelectorAll('.context-controls button')].filter(button => button.getClientRects().length).map(button => ({ size: getComputedStyle(button).fontSize, clipped: button.scrollWidth > button.clientWidth + 3 || button.scrollHeight > button.clientHeight + 3 })) }));
    assert.equal(evidence.overflow, false); assert(evidence.controls.every(control => parseFloat(control.size) >= 14 * scale && !control.clipped)); geometry.push({ name, ...evidence });
    await viewer.locator('.context-controls').first().scrollIntoViewIfNeeded();
    await page.screenshot({ path: join(output, `context-${name}.png`), fullPage: true });
  }
  await layout('wide', 1); await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await layout('125', 1.25); await page.evaluate(() => document.documentElement.style.fontSize = '');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await layout('narrow', 1);
  await mark('open-remarks-after-save');
  await page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true }).getByRole('button', { name: /^Замечания/ }).click();
  await page.waitForFunction(id => [...document.querySelector('tg-remarks')?.shadowRoot.querySelectorAll('tg-remarks-card') ?? []]
    .some(card => card.row?.item?.key === id), remark.id);
  const savedCard = page.locator('tg-remarks').locator('tg-remarks-card').filter({ hasText: 'Замечание к ранее скрытой строке New20' });
  await savedCard.waitFor();
  await page.screenshot({ path: join(output, 'context-saved-comment-in-remarks.png'), fullPage: true });
  assert.deepEqual(errors, []);
   assert(requests.filter(request => request.method === 'POST').every(request => request.path === reviewCommentsPath || request.path === lineSourcesPath), 'Only explicit fixture comment saves may write; line-sources is read-only');
  await writeFile(join(output, 'file-context-browser-result.json'), JSON.stringify({ passed: true, plus20: true, full: true, canonicalVersionStable: true,
    viewerAndComposerPreserved: true, commentSavePreservesGitSnapshots: true, savedCommentVisibleInRemarks: true, hiddenNewComment: remark.id, hiddenOldRange: range.id, revealAfterReload: true, errorRecovery: true,
    stalePreservesDraft: true, lateResponseFenced: true, lineRelevanceTracksShift: true, changedLineOutdated: true, oldSideRemainsCurrent: true, geometry, errors, requests }, null, 2));
  await body.dispose(); await editorHandle.dispose(); console.log('PASS visible Chrome hidden context: +20/full, live draft/viewer, Old/New range save, reload reveal, error/stale/late response, wide/narrow/125%.');
} catch (error) {
  await page.screenshot({ path: join(output, 'file-context-browser-failure.png'), fullPage: true }).catch(() => {});
  const evidence = await diagnostics();
  await writeFile(join(output, 'file-context-browser-failure.json'), JSON.stringify({ error: { message: error.message, stack: error.stack, actual: error.actual, expected: error.expected },
    ...evidence, dom: await page.content().catch(() => null), widgetShadow: await widget.evaluate(node => node.shadowRoot?.innerHTML).catch(() => null) }, null, 2)).catch(() => {});
  throw error;
} finally {
  await writeFile(join(output, 'file-context-browser-network.json'), JSON.stringify(await diagnostics(), null, 2)).catch(() => {});
  await probeCdp?.detach().catch(() => {}); await browser.close();
}
