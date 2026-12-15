import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { createHash } from 'node:crypto';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve(process.env.DIFF_PROFILE_OUTPUT ?? 'artifacts/plugin-workflow/loading-before');
await mkdir(output, { recursive: true });
const result = { api: [], requests: [], errors: [], writes: [] };
async function save() { await writeFile(join(output, 'timing.json'), JSON.stringify(result, null, 2)); }
async function get(path) {
  const start = performance.now(), response = await fetch(base + path);
  const body = await response.json(); assert(response.ok, `${path}: ${response.status} ${JSON.stringify(body)}`);
  return { body, ms: performance.now() - start };
}
function summary(body) {
  function snapshot(value) { return value ? { state: value.state, message: value.message, version: value.version,
    files: value.files.length, patchChars: value.files.reduce((n, file) => n + (file.patch?.length ?? 0), 0),
    digest: createHash('sha256').update(JSON.stringify(value.files)).digest('hex') } : null; }
  return body.worktrees ? { worktrees: body.worktrees.length, states: body.worktrees.map(tree => tree.summary?.state) }
    : body.files ? snapshot(body) : { staged: snapshot(body.staged), unstaged: snapshot(body.unstaged), head: body.head, token: body.token };
}
let browser;
try {
  const { body: projects } = await get('/api/projects');
  const project = process.env.DIFF_PROFILE_PROJECT ? projects.find(p => p.id === process.env.DIFF_PROFILE_PROJECT) : projects[0];
  assert(project, 'Need an existing project');
  const inventoryPath = `/api/projects/${project.id}/git/worktrees`;
  const { body: inventory } = await get(inventoryPath);
  const tree = process.env.TODOGRAPH_TREE_DIRECTORY ? inventory.worktrees.find(t => t.path.toLowerCase() === process.env.TODOGRAPH_TREE_DIRECTORY.toLowerCase())
    : inventory.worktrees.find(t => !t.isMainWorktree && t.exists && !t.prunable);
  assert(tree, 'Need an existing registered worktree');
  result.projectId = project.id; result.directory = tree.path;
  const query = new URLSearchParams({ directory: tree.path });
  const paths = { summaries: inventoryPath + '?details=true', changes: `/api/plugins/git-changes/projects/${project.id}/state?${query}`,
    parent: `/api/plugins/git-changes/projects/${project.id}/parent?${query}`, commit: `/api/plugins/git-commit/projects/${project.id}/state?${query}` };
  for (let round = 0; round < 3; round++) {
    for (const [name, path] of Object.entries(paths)) {
      const { body, ms } = await get(path);
      const item = { round, name, ms, ...summary(body) }; result.api.push(item); console.log(JSON.stringify(item)); await save();
    }
  }
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(120000);
  page.on('pageerror', error => result.errors.push(error.message));
  const starts = new Map();
  page.on('request', request => { if (request.url().includes('/api/')) starts.set(request, performance.now()); });
  page.on('requestfinished', request => { if (starts.has(request)) result.requests.push({ path: new URL(request.url()).pathname, ms: performance.now() - starts.get(request) }); });
  let stateControl = null;
  await context.route('**/*', async route => {
    const request = route.request(), url = new URL(request.url());
    if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
    const lineSources = request.method() === 'POST' && url.pathname === `/api/plugins/git-changes/projects/${project.id}/line-sources` && request.postDataJSON()?.directory === tree.path;
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method()) && !lineSources) { result.writes.push(url.pathname); return route.abort(); }
    const control = request.url() === base + paths.changes ? stateControl : null;
    if (control?.mode === 'hold') { control.entered(); await control.wait; }
    if (control?.mode === 'fail') return route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ error: 'Диагностическая недоступность: перечитайте группы.' }) });
    return route.continue();
  });
  await page.addInitScript(() => {
    window.__diffLongTasks = [];
    new PerformanceObserver(list => window.__diffLongTasks.push(...list.getEntries().map(e => ({ start: e.startTime, duration: e.duration })))).observe({ type: 'longtask', buffered: true });
  });
  const start = performance.now();
  await page.goto(`${base}/projects/${project.id}/worktree?${query}&tab=changes`);
  await page.waitForFunction(() => { const node = document.querySelector('tg-git-changes'); return node && !node.loading && !node.parentLoading && (node.state || node.error); });
  result.openMs = performance.now() - start;
  result.ui = await page.locator('tg-git-changes').evaluate(node => ({ loading: node.loading, error: node.error, state: node.state && { staged: node.state.staged.state, unstaged: node.state.unstaged.state },
    parent: node.parentState?.state, parentError: node.parentError, rows: node.shadowRoot.querySelectorAll('[data-code-row]').length, longTasks: window.__diffLongTasks }));
  await save();
  await page.screenshot({ path: join(output, 'wide.png'), fullPage: true });
  assert.deepEqual(result.errors, []); assert.deepEqual(result.writes, []); assert(!result.ui.error, result.ui.error);
  if (process.env.DIFF_PROFILE_UI_STATES === '1') {
    const widget = page.locator('tg-git-changes');
    const codeFile = await widget.evaluate(node => node.parentState.files.find(file => /\.(cs|ts)$/.test(file.path) && file.kind === 'Text' && file.patch)?.path);
    assert(codeFile, 'Need an existing code diff for the selected-file check');
    await widget.getByRole('button', { name: 'Список', exact: true }).click();
    await widget.getByRole('button', { name: `Открыть Parent: ${codeFile}`, exact: true }).click();
    await widget.locator('.file-viewer').getByRole('button', { name: /^Замечание к строке/ }).first().click();
    await widget.getByRole('textbox', { name: 'Текст замечания worktree', exact: true }).fill('Проверка скорости: несохранённый черновик');
    await widget.locator('.composer').getByRole('button', { name: 'Отмена', exact: true }).click();
    await page.screenshot({ path: join(output, 'wide-code.png'), fullPage: true });
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
    await page.waitForFunction(() => innerWidth <= 650);
    assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), 'No page-wide horizontal overflow');
    await widget.locator('.file-viewer').scrollIntoViewIfNeeded();
    await page.screenshot({ path: join(output, 'narrow.png'), fullPage: true });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    let release, entered;
    const held = new Promise(resolve => { release = resolve; });
    const intercepted = new Promise(resolve => { entered = resolve; });
    stateControl = { mode: 'hold', wait: held, entered };
    await widget.getByRole('button', { name: 'Перечитать группы', exact: true }).click();
    await intercepted;
    await widget.getByRole('status', { name: 'Читаем Staged и Unstaged', exact: true }).waitFor();
    assert.equal(await widget.getByRole('region', { name: 'Staged · В индексе', exact: true }).getAttribute('aria-busy'), 'true');
    assert(await widget.locator('.line-comment-trigger').evaluateAll(nodes => nodes.every(node => node.disabled)), 'Line mutations blocked during refresh');
    await page.screenshot({ path: join(output, 'refresh-loading.png'), fullPage: true });
    release();
    await page.waitForFunction(() => { const node = document.querySelector('tg-git-changes'); return !node.loading && !node.parentLoading; });
    stateControl = { mode: 'fail' };
    await widget.getByRole('button', { name: 'Перечитать группы', exact: true }).click();
    await widget.getByRole('alert').filter({ hasText: 'Диагностическая недоступность' }).waitFor();
    assert(await widget.evaluate(node => node.stale && !node.loading), 'Failure stays explicit and stale, not confirmed empty');
    await page.screenshot({ path: join(output, 'read-error.png'), fullPage: true });
    stateControl = null;
    await widget.getByRole('button', { name: 'Перечитать группы', exact: true }).click();
    await page.waitForFunction(() => { const node = document.querySelector('tg-git-changes'); return !node.loading && !node.parentLoading && !node.stale && !node.error; });
    result.extraUi = { codeFile, draftCancelled: true, narrow: true, delayedRead: true, errorRecovery: true };
    await page.screenshot({ path: join(output, 'recovered.png'), fullPage: true });
    assert.deepEqual(result.errors, []); assert.deepEqual(result.writes, []);
  }
  if (process.env.DIFF_PROFILE_BASELINE) {
    const before = JSON.parse(await readFile(resolve(process.env.DIFF_PROFILE_BASELINE), 'utf8'));
    assert.equal(result.projectId, before.projectId); assert.equal(result.directory, before.directory);
    const identity = ({ round, name, ms, ...identity }) => identity;
    const median = values => values.slice().sort((a, b) => a - b)[Math.floor(values.length / 2)];
    result.comparison = { sameSnapshots: true, api: {}, openBeforeMs: before.openMs, openAfterMs: result.openMs };
    for (const name of ['changes', 'parent', 'commit']) {
      const prior = before.api.filter(item => item.name === name), current = result.api.filter(item => item.name === name);
      for (const item of [...prior, ...current]) assert.deepEqual(identity(item), identity(prior[0]), `${name}: cannot compare timings of different snapshots`);
      const beforeMs = median(prior.map(item => item.ms)), afterMs = median(current.map(item => item.ms));
      result.comparison.api[name] = { beforeMs, afterMs, reductionPercent: 100 * (beforeMs - afterMs) / beforeMs };
    }
    console.log('COMPARISON', JSON.stringify(result.comparison));
  }
  console.log(JSON.stringify({ openMs: result.openMs, ui: result.ui, output }));
} catch (error) { result.failure = String(error); throw error; }
finally { await save(); await browser?.close(); }
