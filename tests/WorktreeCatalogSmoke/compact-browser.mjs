import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const candidate = process.argv[2] === '--candidate' ? resolve(process.argv[3]) : null;
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve(process.env.COMPACT_OUTPUT ?? `artifacts/worktree-compact/${candidate ? 'candidate' : 'installed'}-${Date.now()}`);
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const browserMode = process.env.COMPACT_CHROME_MODE ?? 'playwright';
assert(['playwright', 'normal'].includes(browserMode), 'Choose an explicit visible Google Chrome launch mode.');
process.env.PROJECT_CONTENT_CHROME_MODE = browserMode === 'normal' ? 'normal' : '';
const owned = await launchChrome(chromium, output), browser = owned.browser;
let context, page;
try {
  context = await browser.newContext({ viewport: null, permissions: ['clipboard-read', 'clipboard-write'] });
  if (process.env.COMPACT_TRACE) await context.tracing.start({ screenshots: true, snapshots: true, sources: false });
  page = await context.newPage(); page.setDefaultTimeout(30000);
} catch (error) { await owned.close(); throw error; }
const result = { candidate, browserMode, checks: [], layouts: [], errors: [], actualWrites: [], simulatedWrites: [] };
let cdp, windowId, catalog;
let queueMode = 'native', queueItems, releaseQueue, queueEntered, acceptConfirm = false;
let queueGate = new Promise(done => releaseQueue = done), entered = new Promise(done => queueEntered = done);
let recoveryGate, releaseRecovery;
let holdCommand = false, releaseCommand, commandEntered;
const commandGate = new Promise(done => releaseCommand = done), commandStarted = new Promise(done => commandEntered = done);
page.on('pageerror', error => result.errors.push(error.message));
page.on('dialog', async dialog => { result.confirmation = dialog.message(); if (acceptConfirm) await dialog.accept(); else await dialog.dismiss(); });
try {
cdp = await context.newCDPSession(page); ({ windowId } = await cdp.send('Browser.getWindowForTarget'));
if (browserMode === 'normal') await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
async function json(path) { const response = await page.request.get(base + path); assert(response.ok(), `${response.status()} ${path}`); return response.json(); }
const projects = await json('/api/projects');
const project = projects.find(p => p.id === process.env.COMPACT_PROJECT) ?? projects.find(p => /service.?management/i.test(p.name));
assert(project, 'Installed ServiceManagement project');
const prefix = `/api/plugins/git-worktrees/projects/${project.id}`;
const nativeQueue = await json(prefix + '/removal-queue'); queueItems = structuredClone(nativeQueue.items);
const nativeCatalog = await json(prefix + '/catalog'); assert(nativeCatalog.loaded, 'Prepared native catalog');
const tree = nativeCatalog.snapshot.worktrees.find(t => !t.isMainWorktree && t.exists && !t.locked && t.summary?.state === 'Ready' && t.summary.accessible !== false && !queueItems.some(j => j.directory === t.path && ['Waiting', 'Running', 'AwaitingDecision', 'AwaitingDelivery', 'Unknown', 'Deferred'].includes(j.state)));
assert(tree, 'An available linked worktree without a pending operation');
result.projectId = project.id; result.directory = tree.path;
const livePlugin = (await json('/api/plugins')).plugins.find(p => p.id === 'git-worktrees'); result.liveVersion = livePlugin.version;
if (!candidate) assert.equal(livePlugin.version, '2.0.6');
await context.route('**/*', async route => {
  const request = route.request(), url = new URL(request.url());
  if (['http:', 'https:'].includes(url.protocol) && url.origin !== new URL(base).origin) return route.abort();
  if (candidate && url.pathname === '/api/plugins/git-worktrees/assets/ui/main.js') return route.fulfill({ contentType: 'text/javascript', body: await readFile(candidate) });
  if (url.pathname === prefix + '/removal-queue' && request.method() === 'GET') {
    if (queueMode === 'hold') { queueEntered(); await queueGate; }
    if (queueMode === 'recover') await recoveryGate;
    if (queueMode === 'error') return route.fulfill({ status: 503, json: { error: 'Проверочный сбой: очередь временно недоступна' } });
    if (queueMode === 'empty-response') return route.fulfill({ status: 200, body: '' });
    if (queueMode === 'fixture') return route.fulfill({ json: { items: queueItems } });
  }
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    const body = request.postDataJSON();
    if (url.pathname === prefix + '/catalog/refresh') {
      result.simulatedRefreshes = (result.simulatedRefreshes ?? 0) + 1;
      return route.fulfill({ json: nativeCatalog });
    }
    if (url.pathname === prefix + '/removal-queue') {
      assert.equal(body.directory, tree.path); assert.equal(body.expectedHead, tree.head); assert.equal(body.expectedBranch, tree.branch);
      result.simulatedWrites.push({ path: url.pathname, body });
      if (holdCommand) { commandEntered(); await commandGate; }
      queueItems = [...nativeQueue.items, { requestId: body.requestId, directory: tree.path, branch: tree.branch, state: 'Waiting', position: 1, includeIgnored: !!body.includeIgnored }];
      queueMode = 'fixture';
      return route.fulfill({ json: { requestId: body.requestId, state: 'Completed', result: { admitted: true } } });
    }
    if (url.pathname.endsWith('/cancel') && queueItems.some(j => url.pathname === `${prefix}/removal-queue/${j.requestId}/cancel` && j.directory === tree.path)) {
      result.simulatedWrites.push({ path: url.pathname, body }); queueItems = queueItems.map(j => j.directory === tree.path ? { ...j, state: 'Canceled' } : j);
      return route.fulfill({ json: { requestId: body.requestId, state: 'Completed', result: { canceled: true } } });
    }
    result.actualWrites.push(url.pathname); return route.abort();
  }
  return route.continue();
});
catalog = page.locator('tg-worktree-catalog'); const cards = catalog.locator('.worktree-card');
const row = cards.filter({ has: page.locator('.tree-path > span').filter({ hasText: tree.path }) });
const widget = row.locator('tg-worktree-remove');
const modal = widget.getByRole('dialog', { name: 'Удаление worktree', exact: true });
const search = catalog.getByRole('searchbox', { name: 'Поиск worktree' });
const queueAlert = catalog.locator('.queue-read-error');
async function open() {
  const button = widget.getByRole('button', { name: /^(Удалить…|Операция…|Проверить исход…)/ });
  if (process.env.COMPACT_TRACE) {
    result.openAttempts ??= [];
    result.openAttempts.push(await button.evaluate(async node => {
      const read = () => { const r = node.getBoundingClientRect(), s = getComputedStyle(node); return { x: r.x, y: r.y, width: r.width, height: r.height, display: s.display, visibility: s.visibility, disabled: node.disabled, connected: node.isConnected }; };
      const samples = [], before = read(); let active = true;
      const frames = new Promise(done => { const tick = time => { if (!active) return; samples.push({ time, ...read() }); if (samples.length === 5) done('five frames'); else requestAnimationFrame(tick); }; requestAnimationFrame(tick); });
      const outcome = await Promise.race([frames, new Promise(done => setTimeout(() => done('no five frames within 1s'), 1000))]); active = false;
      return { before, samples, outcome, visibility: document.visibilityState, focused: document.hasFocus(), scrollY, width: innerWidth, height: innerHeight };
    }));
  }
  await button.click(); await modal.waitFor();
}
async function close() { await modal.getByRole('button', { name: 'Закрыть', exact: true }).click(); await modal.waitFor({ state: 'hidden' }); }
async function retryQueue() {
  const button = queueAlert.getByRole('button', { name: 'Повторить', exact: true });
  await button.scrollIntoViewIfNeeded();
  recoveryGate = new Promise(done => releaseRecovery = done); queueMode = 'recover';
  // Hold a racing automatic read until the real retry click has been dispatched.
  await button.click(); queueMode = 'native'; releaseRecovery();
  await queueAlert.waitFor({ state: 'detached' });
}
async function layout(name, dialog = false) {
  await page.waitForFunction(() => {
    const root = document.querySelector('tg-worktree-catalog')?.shadowRoot;
    const slots = [...(root?.querySelectorAll('tg-contribution-slot[slot-name="repository.row-actions"]') ?? [])];
    return slots.length > 0 && slots.every(slot => slot.records?.some(record => record.elementNode));
  });
  const value = await catalog.evaluate(element => {
    const all = [];
    const walk = root => { for (const n of root.querySelectorAll('*')) { all.push(n); if (n.shadowRoot) walk(n.shadowRoot); } }; walk(element.shadowRoot);
    const visible = n => !!n.getClientRects().length && getComputedStyle(n).visibility !== 'hidden';
    const controls = all.filter(n => n.matches('button,a.button,input,select') && visible(n));
    const rootSize = parseFloat(getComputedStyle(document.documentElement).fontSize);
    const rect = n => { const r = n.getBoundingClientRect(); return { left: r.left, right: r.right, top: r.top, bottom: r.bottom, width: r.width }; };
    const cardFor = n => { while (n && !n.matches?.('.worktree-card')) n = n.parentElement ?? n.getRootNode()?.host; return n; };
    const root = element.shadowRoot;
    return { width: innerWidth, height: innerHeight, rootSize, overflow: document.documentElement.scrollWidth > innerWidth + 2,
      rowHeights: [...root.querySelectorAll('.worktree-card')].map(n => n.getBoundingClientRect().height),
      metadata: [...root.querySelectorAll('.commit-meta')].map(n => ({ hash: rect(n.querySelector('.commit-copy')), date: rect(n.querySelector(':scope > span')) })),
      toolbars: [...root.querySelectorAll('.tree-tools')].map(n => ({ bar: rect(n), footer: rect(n.parentElement) })),
      counter: rect(root.querySelector('.freshness .selection')), freshness: rect(root.querySelector('.freshness > [role="group"]')),
      decisions: all.filter(n => n.matches('.row-decision') && visible(n)).map(n => ({ panel: rect(n), footer: rect(cardFor(n).querySelector('.row-footer')) })),
      controls: controls.map(n => ({ text: n.getAttribute('aria-label') ?? n.textContent, font: parseFloat(getComputedStyle(n).fontSize), input: n.matches('input,select'), clipped: !n.matches('input') && n.scrollWidth > n.clientWidth + 3 })),
      dialogs: all.filter(n => n.matches('dialog[open]')).map(n => { const r = n.getBoundingClientRect(); return { inside: r.left >= 0 && r.right <= innerWidth + 1 && r.top >= 0 && r.bottom <= innerHeight + 1, overflow: n.scrollWidth > n.clientWidth + 2 }; }),
      primaryBackground: getComputedStyle(element.shadowRoot.querySelector('.worktree-card')).backgroundColor,
      titleFont: getComputedStyle(element.shadowRoot.querySelector('h3')).fontSize };
  });
  assert(!value.overflow, JSON.stringify(value));
  assert(value.controls.every(n => n.font >= value.rootSize * .875 && !n.clipped), JSON.stringify(value.controls.filter(n => n.clipped || n.font < value.rootSize * .875)));
  assert(value.controls.filter(n => n.input).every(n => n.font >= value.rootSize), 'Inputs preserve body typography, including long horizontally scrollable search values');
  assert(value.dialogs.every(n => n.inside && !n.overflow), JSON.stringify(value.dialogs));
  assert(value.decisions.every(n => Math.abs(n.panel.left - n.footer.left) < 2 && Math.abs(n.panel.right - n.footer.right) < 2), 'Addressed decisions must use the full row width: ' + JSON.stringify(value.decisions));
  assert(value.toolbars.every(n => Math.abs(n.bar.left - n.footer.left) < 2 && Math.abs(n.bar.right - n.footer.right) < 2), 'Dynamic contributions must receive the full row, not a narrow status column');
  if (value.width > 1400) {
    for (const column of ['hash', 'date']) assert(Math.max(...value.metadata.map(n => n[column].left)) - Math.min(...value.metadata.map(n => n[column].left)) < 2, `Aligned ${column} column`);
    assert(Math.abs((value.counter.top + value.counter.bottom) / 2 - (value.freshness.top + value.freshness.bottom) / 2) < 2, 'Result count shares the freshness line');
  }
  if (name === 'addressed-decision-visible') assert(value.decisions.length > 0);
  if (dialog) assert.equal(value.dialogs.length, 1);
  result.layouts.push({ name, ...value }); await page.screenshot({ path: join(output, name + '.png') });
}
  // A slow queue must not be a barrier for the independently loaded catalog.
  queueMode = 'hold'; await page.goto(`${base}/projects/${project.id}`); await entered;
  await cards.first().waitFor(); await row.waitFor();
  assert.equal(await catalog.locator('.removal-section:visible').count(), 0);
  await search.fill(tree.branch); await open();
  assert(await modal.getByRole('button', { name: 'В очередь удаления', exact: true }).isDisabled());
  await modal.getByRole('status', { name: 'Обновление очереди удаления' }).waitFor();
  queueMode = 'native'; releaseQueue();
  await modal.getByRole('button', { name: 'В очередь удаления', exact: true }).waitFor({ state: 'visible' });
  await page.waitForFunction(() => [...document.querySelectorAll('tg-worktree-catalog')].some(c => {
    const find = root => [...root.querySelectorAll('*')].some(n => n.localName === 'tg-worktree-remove' ? n.queueItems !== null : n.shadowRoot && find(n.shadowRoot)); return find(c.shadowRoot);
  }));
  await close(); await search.fill(''); result.checks.push('Delayed queue: catalog/search remain usable; deletion blocked before first read; no automatic expansion');
  await layout('catalog-wide');
  const main = cards.filter({ has: page.locator('.badge').filter({ hasText: 'Основная' }) }).first();
  assert.equal(await main.locator('tg-worktree-remove').getByRole('button').count(), 0);
  assert.equal(await cards.first().evaluate(n => getComputedStyle(n).backgroundColor), 'rgba(0, 0, 0, 0)');
  for (const [label, expected] of [['Копировать ветку ', tree.branch], ['Копировать путь ', tree.path], ['Копировать хеш ', tree.head]]) {
    await row.getByRole('button', { name: label + tree.branch, exact: true }).click();
    await page.waitForFunction(async expected => await navigator.clipboard.readText() === expected, expected);
  }
  await open(); assert((await modal.innerText()).includes(tree.path));
  const ignored = modal.getByRole('checkbox', { name: 'Включая игнорируемые файлы' });
  await ignored.check(); await modal.getByRole('note').filter({ hasText: 'Безвозвратно, без архива' }).waitFor();
  await layout('removal-dialog-wide', true);
  await page.keyboard.press('Escape'); await modal.waitFor({ state: 'hidden' });
  assert(await widget.getByRole('button', { name: 'Удалить…', exact: true }).evaluate(n => n.getRootNode().activeElement === n));
  await open(); assert.equal(await ignored.isChecked(), false); await ignored.check();
  // Dismissing the final native confirmation sends no command and resets consent.
  await modal.getByRole('button', { name: 'В очередь удаления', exact: true }).click();
  assert.equal(result.simulatedWrites.length, 0); assert.equal(await ignored.isChecked(), false);
  await close(); result.checks.push('Clipboard values, per-tree dialog, ignored warning, Escape/focus return and canceled native confirmation');
  queueMode = 'error'; await queueAlert.waitFor();
  assert.equal(await catalog.locator('.queue-read-error').count(), 1);
  assert.equal(await catalog.locator('.removal-section:visible').count(), 0);
  await search.fill(tree.branch); await open(); assert(await modal.getByRole('button', { name: 'В очередь удаления', exact: true }).isDisabled());
  await close(); await layout('queue-error-compact');
  await retryQueue();
  assert.equal(await search.inputValue(), tree.branch); await search.fill('');
  queueMode = 'empty-response'; await queueAlert.waitFor();
  assert.equal(await catalog.locator('.queue-read-error').count(), 1);
  assert.equal(await catalog.locator('.removal-section:visible').count(), 0);
  await retryQueue();
  result.checks.push('HTTP failure and empty JSON: one queue error, no expanded rows, explicit retry preserves search');
  // The actual affected UI executes its normal POST/RequestId flow against intercepted responses only.
  await open(); await ignored.check(); acceptConfirm = true; holdCommand = true;
  const submit = modal.getByRole('button', { name: 'В очередь удаления', exact: true });
  await submit.click(); await commandStarted;
  assert(await modal.getByRole('button', { name: 'Добавляем в очередь…' }).isDisabled());
  await modal.getByRole('button', { name: 'Добавляем в очередь…' }).evaluate(n => { n.click(); n.click(); });
  assert.equal(result.simulatedWrites.length, 1); assert(result.simulatedWrites[0].body.includeIgnored);
  releaseCommand(); acceptConfirm = false;
  await modal.getByText('В очереди удаления · № 1', { exact: true }).waitFor(); await close();
  await widget.getByRole('status').filter({ hasText: 'В очереди · № 1' }).waitFor();
  await widget.getByRole('button', { name: 'Убрать из очереди', exact: true }).click();
  await widget.getByRole('button', { name: 'Удалить…', exact: true }).waitFor();
  result.checks.push('Simulated admission: identity/ignored/RequestId, duplicate submit blocked, queued status and cancel; zero actual writes');
  // A real addressable decision remains visible in the original row without opening the modal.
  queueItems = [...nativeQueue.items, { requestId: crypto.randomUUID(), directory: tree.path, branch: tree.branch, state: 'AwaitingDelivery', message: 'Не удалось сохранить часть файлов. Нужно решение.', archive: { decisionKind: 'incomplete', archives: [], deliveryError: 'Проверочный сбой AInbox', deletionStarted: false } }];
  await widget.getByRole('region', { name: 'Решение об удалении worktree' }).waitFor();
  await widget.getByText('Разрешить удаление без полного архива?', { exact: true }).first().waitFor();
  assert(await widget.getByRole('button', { name: 'Отменить удаление', exact: true }).isVisible());
  await layout('addressed-decision-visible');
  queueMode = 'native'; await widget.getByRole('region', { name: 'Решение об удалении worktree' }).waitFor({ state: 'hidden' });
  result.checks.push('Undelivered AInbox decision: content and cancel visible across the full originating row; fixed metadata columns and inline count preserved');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await layout('catalog-wide-125');
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 1280, height: 950 } });
  await page.waitForFunction(() => innerWidth > 900 && innerWidth < 1400); await layout('catalog-medium');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await layout('catalog-medium-125');
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 950 } });
  await page.waitForFunction(() => innerWidth < 650); await layout('catalog-narrow');
  await search.fill(tree.branch); await open(); await ignored.check(); await layout('removal-dialog-narrow', true);
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await layout('removal-dialog-narrow-125', true);
  await close(); await layout('catalog-narrow-125');
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await search.fill(''); await page.reload(); await cards.first().waitFor();
  await catalog.evaluate(element => element.scrollIntoView({ block: 'start' }));
  await layout('final-catalog');
  assert.deepEqual(result.errors, []); assert.deepEqual(result.actualWrites, []);
  assert.equal(result.simulatedWrites.length, 2);
  result.unverified = 'No native deletion, archive, actual cancellation or AInbox answer on user data. Command and blocked-state responses explicitly intercepted; final screenshot uses native reads.';
  result.passed = true;
} catch (error) { result.failure = error.stack; result.window = cdp ? await cdp.send('Browser.getWindowBounds', { windowId }).catch(() => null) : null; result.dom = catalog ? await catalog.evaluate(e => ({ error: e.error, notice: e.notice, queueError: e.queueReadError, visibility: document.visibilityState, focused: document.hasFocus(), dialogs: [...e.shadowRoot.querySelectorAll('tg-contribution-slot[slot-name="repository.row-actions"]')].flatMap(slot => (slot.records ?? []).map(r => ({ path: r.elementNode?.context?.tree?.path, open: r.elementNode?.renderRoot.querySelector('dialog')?.open }))) })).catch(() => null) : null; await page.screenshot({ path: join(output, 'failure.png'), timeout: 10000 }).catch(error => result.screenshotFailure = error.message); throw error; }
finally { releaseQueue(); releaseCommand(); releaseRecovery?.(); if (process.env.COMPACT_TRACE) await context.tracing.stop({ path: join(output, 'trace.zip') }).catch(error => result.traceFailure = error.message); await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await owned.close(); }
console.log(`PASS compact worktree catalog (${candidate ? 'candidate assets' : 'installed package'}), visible Chrome, ${result.layouts.length} layouts, zero actual API writes. ${output}`);
