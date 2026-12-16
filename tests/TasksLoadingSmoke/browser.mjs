import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify and PLAYWRIGHT_MODULE.');
const [packageDir, outputArg] = process.argv.slice(2), output = resolve(outputArg); await mkdir(output, { recursive: false });
const bundle = await readFile(join(resolve(packageDir), 'ui/main.js'));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const base = 'http://127.0.0.1:5207', stamp = '2026-12-16T08:00:00Z', latest = '2026-12-16T09:00:00Z', checks = [], errors = [], commands = [], leaked = [];
const state = { projectId: null, active: false, queued: false, statuses: [{ id: '1', name: 'В работе', color: '#64748b' }], creations: [], searches: [],
  monitor: { enabled: true, revision: 1, account: { baseUrl: 'https://jira.invalid', key: 'me', displayName: 'Fixture user' }, lastReadAt: stamp,
    loading: { discovery: 'scheduled', refresh: 'scheduled', lastDiscoveryAt: stamp, lastRefreshAt: stamp, pendingNew: 0, refreshDone: 0, refreshTotal: null },
    items: Array.from({ length: 3 }, (_, i) => ({ issue: { id: String(i + 1), key: `TASK-${i + 1}`, title: `Сохранённая задача ${i + 1}`, statusId: '1', status: 'В работе', assigneeKey: 'me', assigneeDisplayName: 'Fixture user', sprints: { items: [] } }, firstObservedAt: stamp, readAt: stamp, worktree: null, worktreeRevision: 0 })) },
  page: { index: 0, size: 25, total: 3, mine: 3, previous: 0, statuses: [{ id: '1', name: 'В работе', color: '#64748b', count: 3 }] } };
let failPage = false, holdCommand = false, entered, release;
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', async route => {
    const request = route.request(), url = new URL(request.url()); if (url.origin !== base) return route.abort();
    if (url.pathname === '/api/plugins/tasks/assets/ui/main.js') return route.fulfill({ contentType: 'text/javascript', body: bundle });
    if (url.pathname === '/api/plugins/tasks/board/jira/monitor/page') return route.fulfill(failPage ? { status: 503, json: { error: 'Controlled snapshot unavailable' } } : { json: state });
    if (url.pathname === '/api/plugins/tasks/board/jira/monitor' && request.method() === 'POST') {
      const input = request.postDataJSON(); commands.push(input); assert.equal(input.expectedRevision, state.monitor.revision); assert(['discover', 'refreshKnown'].includes(input.action));
      if (holdCommand) { entered?.(); await new Promise(resolve => release = resolve); }
      state.monitor.revision++; state.monitor.loading[input.action === 'discover' ? 'discovery' : 'refresh'] = 'queued';
      return route.fulfill({ json: { requestId: input.requestId, state: 'Completed', monitorRevision: state.monitor.revision } });
    }
    if (request.method() !== 'GET') { leaked.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(30000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  await page.waitForFunction(() => customElements.get('tg-jira-monitor'));
  await page.evaluate(() => { const main = document.createElement('main'); main.style.padding = '24px'; const monitor = document.createElement('tg-jira-monitor'); monitor.global = true; main.append(monitor); document.body.replaceChildren(main); });
  const monitor = page.locator('tg-jira-monitor'), loading = monitor.getByLabel('Загрузка задач Jira', { exact: true });
  const ready = () => page.waitForFunction(() => { const node = document.querySelector('tg-jira-monitor'); return node?.snapshot && node.snapshotKey === node.filterKey && !node.reading; });
  const reload = async () => { await monitor.evaluate(node => node.load()); await ready(); };
  await ready(); const find = monitor.getByRole('button', { name: 'Найти новые задачи', exact: true }), refresh = monitor.getByRole('button', { name: 'Обновить сохранённые', exact: true });
  assert.equal(await find.isEnabled(), true); assert.equal(await refresh.isEnabled(), true);
  const before = await loading.innerText(); await find.click(); await ready();
  assert.equal(commands.length, 1); assert.equal(commands[0].action, 'discover'); assert.equal(await find.isDisabled(), true); assert.equal(await refresh.isEnabled(), true);
  assert.equal(state.monitor.loading.lastDiscoveryAt, stamp); checks.push('Discover button sends only discover; queued state preserves last confirmed check and independent refresh action');
  state.monitor.loading.discovery = 'running'; state.monitor.loading.pendingNew = 2; state.active = true; await reload();
  await loading.getByText('Поиск новых:', { exact: false }).waitFor(); assert((await loading.innerText()).includes('Ожидают загрузки: 2'));
  assert.equal(await monitor.locator('.monitor-row').count(), 3); checks.push('Running discovery leaves saved rows and navigation available');
  state.monitor.loading.discovery = 'scheduled'; state.monitor.loading.pendingNew = 0; state.monitor.loading.lastDiscoveryAt = latest; state.active = false; await reload();
  holdCommand = true; const admitted = new Promise(resolve => entered = resolve); await refresh.click(); await admitted;
  await monitor.getByRole('button', { name: 'Обновить сохранённые', exact: true }).click({ force: true });
  assert.equal(commands.length, 2); release(); holdCommand = false; await ready();
  await page.waitForFunction(() => !document.querySelector('tg-jira-monitor')?.busy);
  assert.equal(commands[1].action, 'refreshKnown'); checks.push('Refresh sends only refreshKnown; pending ACK blocks duplicate command');
  state.monitor.loading.refresh = 'running'; state.monitor.loading.refreshDone = 1; state.monitor.loading.refreshTotal = 3; state.active = true;
  state.monitor.loading.lastRefreshAt = latest; state.monitor.items[0].issue.title = 'Первая задача уже обновлена'; state.monitor.items[0].readAt = latest;
  await reload(); await monitor.getByRole('heading', { name: 'Первая задача уже обновлена', exact: true }).waitFor();
  assert.equal(await monitor.locator('[data-jira-id="2"]').getByRole('heading').innerText(), 'Сохранённая задача 2');
  assert((await loading.innerText()).includes('Обработано 1 из 3')); assert.equal(await find.isEnabled(), true); assert.equal(await refresh.isDisabled(), true);
  const input = monitor.getByRole('searchbox', { name: 'Поиск задач Jira', exact: true }); await input.fill('TASK'); await ready();
  assert.equal(await input.inputValue(), 'TASK'); checks.push('First refreshed task is visible before delayed next task; filter input remains usable');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  assert.equal((await cdp.send('Browser.getWindowBounds', { windowId })).bounds.windowState, 'maximized');
  const shot = async name => { const png = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false }); await writeFile(join(output, name), Buffer.from(png.data, 'base64')); };
  await shot('independent-loading-partial.png');
  failPage = true; await monitor.evaluate(node => node.load());
  await monitor.getByText('Не удалось загрузить задачи', { exact: true }).waitFor();
  assert.equal(await monitor.locator('.monitor-row').count(), 3); assert.equal(await input.inputValue(), 'TASK');
  assert((await loading.innerText()).includes(new Date(latest).toLocaleString('ru-RU')) || (await loading.innerText()).includes('16.12.2026'));
  checks.push('Failed background snapshot retains rows/input/last-success timestamps');
  failPage = false; state.monitor.loading.refresh = 'scheduled'; state.monitor.loading.refreshDone = 0; state.monitor.loading.refreshTotal = null; state.active = false; await reload();
  assert.equal(await refresh.isEnabled(), true); assert.equal(await find.isEnabled(), true); assert.notEqual(await loading.innerText(), before);
  const geometry = await monitor.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
    buttons: [...node.shadowRoot.querySelectorAll('.monitor-heading button')].map(item => ({ size: getComputedStyle(item).fontSize, right: item.getBoundingClientRect().right })) }));
  assert.equal(geometry.overflow, false); assert(geometry.buttons.every(row => parseFloat(row.size) >= 14));
  await shot('independent-loading-final.png'); assert.deepEqual(errors, []); assert.deepEqual(leaked, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, actualBundle: true, controlledApi: true, installed: false, checks, commands, errors, geometry }, null, 2));
  console.log('PASS independent loading Chrome: ' + checks.length + ' checks; live state unchanged.');
} finally { await browser.close(); }
