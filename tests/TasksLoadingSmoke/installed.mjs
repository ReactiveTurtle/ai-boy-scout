import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE || !process.argv[2]) throw new Error('Use invoke-verify + PLAYWRIGHT_MODULE + NEW output.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const base = 'http://127.0.0.1:5207', errors = [], commands = [], forbidden = [], checks = []; let page;
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url()); if (url.origin !== base) return route.abort();
    if (request.method() !== 'GET') {
      const input = request.postDataJSON();
      if (request.method() === 'POST' && url.pathname === '/api/plugins/tasks/board/jira/monitor' && input.action === 'discover' && commands.length === 0) commands.push(input);
      else { forbidden.push(url.pathname); return route.abort(); }
    }
    return route.continue();
  });
  page = await context.newPage(); page.setDefaultTimeout(60000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const monitor = page.locator('tg-jira-monitor'); await monitor.waitFor();
  const ready = () => page.waitForFunction(node => node.snapshot && !node.reading && !node.busy, awaitableHandle);
  const awaitableHandle = await monitor.elementHandle(); await ready();
  const read = () => page.evaluate(async () => { const get = async path => { const response = await fetch(path); if (!response.ok) throw new Error('Read failed: ' + path); return response.json(); }; return { plugin: await get('/api/plugin-catalog/tasks'), settings: await get('/api/plugins/tasks/board/jira/statuses'), monitor: await get('/api/plugins/tasks/board/jira/monitor') }; });
  const before = await read(); assert.equal(before.plugin.version, '0.1.30'); assert.equal(before.monitor.monitor.enabled, true); assert.equal(before.monitor.monitor.problem, null);
  const original = before.monitor.monitor.items.find(row => row.issue.id === '1206367'); assert(original?.worktree, 'Supplied Jira/worktree link must exist');
  const find = monitor.getByRole('button', { name: 'Найти новые задачи', exact: true }); await find.waitFor(); assert.equal(await find.isEnabled(), true);
  await find.click();
  // Synchronous predicate: this Playwright runtime resolves an async predicate's
  // Promise even when its fulfilled value is false (see diagnostic probe).
  // Observe the actual UI's periodic snapshot, not an earlier backend-only ACK.
  await page.waitForFunction(({ node, stamp }) => node.snapshot?.monitor?.loading?.discovery === 'scheduled' &&
    Date.parse(node.snapshot.monitor.loading.lastDiscoveryAt) > (stamp ? Date.parse(stamp) : 0),
    { node: await monitor.elementHandle(), stamp: before.monitor.monitor.loading?.lastDiscoveryAt ?? null });
  const after = await read();
  const projection = row => ({ issue: row.issue, firstObservedAt: row.firstObservedAt, readAt: row.readAt, worktree: row.worktree, worktreeRevision: row.worktreeRevision, error: row.error });
  for (const row of before.monitor.monitor.items) assert.deepEqual(projection(after.monitor.monitor.items.find(item => item.issue.id === row.issue.id)), projection(row), 'New discovery changed saved task ' + row.issue.id);
  assert.deepEqual(after.settings, before.settings); assert.deepEqual(after.monitor.monitor.items.find(row => row.issue.id === '1206367').worktree, original.worktree);
  assert.equal(after.monitor.monitor.loading.lastRefreshAt, before.monitor.monitor.loading?.lastRefreshAt ?? null);
  assert.equal(commands.length, 1); assert.equal(commands[0].action, 'discover'); checks.push('Actual new-only discovery completed without rereading saved rows/timestamps, changing terminal policy or supplied link');
  const loading = monitor.getByLabel('Загрузка задач Jira', { exact: true }); await loading.getByText('Последняя проверка:', { exact: false }).waitFor();
  assert.equal(await monitor.getByRole('button', { name: 'Обновить сохранённые', exact: true }).isEnabled(), true);
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  assert.equal((await cdp.send('Browser.getWindowBounds', { windowId })).bounds.windowState, 'maximized');
  await monitor.getByRole('heading', { name: 'Задачи Jira', exact: false }).scrollIntoViewIfNeeded();
  const png = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false }); await writeFile(join(output, 'installed-independent-loading.png'), Buffer.from(png.data, 'base64'));
  const geometry = await monitor.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1, buttons: [...node.shadowRoot.querySelectorAll('.monitor-heading button')].map(item => ({ size: getComputedStyle(item).fontSize, fits: item.getBoundingClientRect().right <= innerWidth + 1 })) }));
  assert.equal(geometry.overflow, false); assert(geometry.buttons.every(row => parseFloat(row.size) >= 14 && row.fits));
  await page.reload({ waitUntil: 'domcontentloaded' }); await monitor.waitFor(); await page.waitForFunction(node => node.snapshot && !node.reading, await monitor.elementHandle());
  const restored = await monitor.evaluate(node => node.snapshot.monitor.loading); assert.equal(Date.parse(restored.lastDiscoveryAt), Date.parse(after.monitor.monitor.loading.lastDiscoveryAt)); assert.equal(commands.length, 1);
  checks.push('Installed UI exposes separate actions/timestamps; reload retains completed check without replay');
  assert.deepEqual(errors, []); assert.deepEqual(forbidden, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, version: before.plugin.version, liveJiraRead: true, oneLocalDiscoverCommand: true, refreshKnownLive: false, remoteWrites: false, knownCount: before.monitor.monitor.items.length, afterCount: after.monitor.monitor.items.length, originalLinkUnchanged: true, checks, commands, geometry, errors, forbidden }, null, 2));
  console.log('PASS installed new-only Jira discovery, maximized Chrome; known-task refresh tested privately.');
} catch (error) { const state = page ? await page.locator('tg-jira-monitor').evaluate(node => ({ connected: node.isConnected, reading: node.reading, loading: node.snapshot?.monitor?.loading, pending: node.pending, readError: node.readError })).catch(() => null) : null; await writeFile(join(output, 'failure.json'), JSON.stringify({ error: error.message, errors, commands, forbidden, state }, null, 2)); if (page) await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {}); throw error; }
finally { await browser.close(); }
