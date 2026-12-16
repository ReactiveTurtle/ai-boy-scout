import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify and PLAYWRIGHT_MODULE.');
const [packageDir, outputArg] = process.argv.slice(2), output = resolve(outputArg); await mkdir(output, { recursive: false });
const bundle = await readFile(join(resolve(packageDir), 'ui/main.js'));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const base = 'http://127.0.0.1:5207', storageKey = 'todograph:tasks:status-filter:v1:board', stamp = '2026-12-16T08:00:00Z';
const checks = [], errors = [], writes = [], requests = [];
const bounded = async promise => { let timer; try { return await Promise.race([promise, new Promise((_, reject) => timer = setTimeout(() => reject(new Error('Held selection not admitted')), 45000))]); } finally { clearTimeout(timer); } };
let page, failRead = false, extra = 0, holdSingle = false, releaseSingle, enteredSingle;
let statuses = [{ id: '3', name: 'Готово', color: '#64748b' }, { id: '1', name: 'В работе', color: '#16834b' }, { id: '2', name: 'На проверке', color: '#64748b' },
  { id: '4', name: 'Ожидание согласования длинного русского названия статуса без обрезания текста', color: '#64748b' }];
function projection(url) {
  const rows = Array.from({ length: 90 }, (_, i) => { const id = i + 1, statusId = String(id % 3 + 1); return {
    issue: { id: String(id), key: `TASK-${id}`, title: `Задача ${id}`, statusId, status: statuses.find(row => row.id === statusId).name,
      assigneeKey: id <= 75 ? 'me' : 'other', assigneeDisplayName: 'Fixture user', sprints: { items: [], error: null } }, firstObservedAt: stamp, readAt: stamp, worktree: null, worktreeRevision: 0
  }; });
  for (let i = 0; i < extra; i++) rows.push({ issue: { id: String(100 + i), key: `TASK-${100 + i}`, title: 'Новый статус', statusId: String(5 + i), status: 'Новый статус ' + (5 + i), assigneeKey: 'me', assigneeDisplayName: 'Fixture user', sprints: { items: [] } }, firstObservedAt: stamp, readAt: stamp, worktree: null, worktreeRevision: 0 });
  const mine = rows.filter(row => row.issue.assigneeKey === 'me').length;
  const query = url.searchParams.get('query') ?? '', group = url.searchParams.get('assignment') ?? 'mine';
  const searched = rows.filter(row => (row.issue.assigneeKey === 'me') === (group === 'mine') && (!query || row.issue.key.includes(query) || row.issue.title.includes(query)));
  const options = statuses.map(status => ({ ...status, count: searched.filter(row => row.issue.statusId === status.id).length }));
  const ids = url.searchParams.has('statusIds') ? url.searchParams.getAll('statusIds') : null;
  const filtered = searched.filter(row => ids === null || ids.includes(row.issue.statusId));
  filtered.sort((a, b) => statuses.findIndex(row => row.id === a.issue.statusId) - statuses.findIndex(row => row.id === b.issue.statusId) || Number(a.issue.id) - Number(b.issue.id));
  const size = 25, index = Math.min(Number(url.searchParams.get('page') ?? 0), Math.max(0, Math.ceil(filtered.length / size) - 1));
  return { projectId: null, monitor: { enabled: false, revision: 1, account: { baseUrl: 'https://jira.example', key: 'me', displayName: 'Fixture user' }, items: filtered.slice(index * size, index * size + size), lastReadAt: stamp },
    active: false, queued: false, statuses, creations: [], searches: [], page: { index, size, total: filtered.length, mine, previous: rows.length - mine, statuses: options } };
}
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', async route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (request.method() !== 'GET') { writes.push(url.pathname); return route.abort(); }
    if (url.pathname === '/api/plugins/tasks/assets/ui/main.js') return route.fulfill({ contentType: 'text/javascript', body: bundle });
    if (url.pathname === '/api/plugins/tasks/board/jira/monitor/page') {
      requests.push(url.search);
      if (holdSingle && JSON.stringify(url.searchParams.getAll('statusIds')) === '["1"]') { enteredSingle?.(); await new Promise(resolve => releaseSingle = resolve); }
      try { return await route.fulfill(failRead ? { status: 503, json: { error: 'Fixture page read unavailable' } } : { json: projection(url) }); } catch { return; }
    }
    return route.continue();
  });
  page = await context.newPage(); page.setDefaultTimeout(45000); page.on('pageerror', error => errors.push(error.message));
  const mount = async () => {
    await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
    await page.waitForFunction(() => customElements.get('tg-jira-monitor'));
    await page.evaluate(() => { const main = document.createElement('main'); main.style.padding = '24px'; const monitor = document.createElement('tg-jira-monitor'); monitor.global = true; main.append(monitor); document.body.replaceChildren(main); });
  };
  await mount(); const monitor = page.locator('tg-jira-monitor');
  const state = () => monitor.evaluate(node => ({ selected: node.selectedStatuses, page: node.page, snapshot: node.snapshot, error: node.readError, preferenceError: node.preferenceError }));
   const ready = async () => { await page.waitForFunction(() => { const node = document.querySelector('tg-jira-monitor'); return node?.snapshot && node.snapshotKey === node.filterKey && !node.reading; }); if (!await monitor.getByRole('dialog', { name: 'Выбор статусов', exact: true }).isVisible()) await monitor.getByRole('button', { name: /^Статусы:/ }).click(); return state(); };
  const box = label => monitor.getByRole('checkbox', { name: new RegExp('^' + label) });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  assert.equal((await cdp.send('Browser.getWindowBounds', { windowId })).bounds.windowState, 'maximized');
  const capture = async name => { await monitor.getByRole('group', { name: 'Показывать статусы' }).scrollIntoViewIfNeeded(); const shot = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false }); await writeFile(join(output, name), Buffer.from(shot.data, 'base64')); };
   let value = await ready(); assert.equal(value.selected, null); assert.equal(value.snapshot.page.total, 75);
   const picker = monitor.locator('tg-status-multiselect'), trigger = picker.getByRole('button', { name: /^Статусы:/ }), dialog = picker.getByRole('dialog', { name: 'Выбор статусов', exact: true });
   await picker.getByRole('button', { name: 'Закрыть', exact: true }).click(); assert.equal(await dialog.isVisible(), false); assert.equal(await trigger.getAttribute('aria-expanded'), 'false');
   await trigger.focus(); await page.keyboard.press('Enter'); await dialog.waitFor();
   const statusSearch = picker.getByRole('searchbox', { name: 'Поиск статуса', exact: true });
   await page.waitForFunction(node => node.shadowRoot.activeElement?.type === 'search', await picker.elementHandle());
   await statusSearch.fill('проверке'); assert.equal(await picker.getByRole('checkbox').count(), 1); assert.equal(await box('На проверке').isVisible(), true);
   await monitor.evaluate(node => node.load()); assert.equal(await statusSearch.inputValue(), 'проверке'); assert.equal(await picker.getByRole('checkbox').count(), 1);
   await statusSearch.fill('no-such-status'); await picker.getByText('Статусы не найдены.', { exact: false }).waitFor(); assert.equal((await state()).selected, null);
   await statusSearch.fill(''); await page.keyboard.press('ArrowDown'); assert.equal(await picker.getByRole('checkbox').first().evaluate(node => node.getRootNode().activeElement === node), true);
   await page.keyboard.press('Escape'); assert.equal(await dialog.isVisible(), false); assert.equal(await trigger.evaluate(node => node.getRootNode().activeElement === node), true);
   assert.equal(await picker.evaluate(node => !!node.cleanup), false);
   await trigger.click(); await monitor.getByRole('heading', { name: 'Задачи Jira', exact: false }).click(); assert.equal(await dialog.isVisible(), false);
   await trigger.click(); checks.push('Compact native popover: Enter/search/empty/ArrowDown/Escape focus return and outside dismissal; no selection change');
  assert.equal(await monitor.getByRole('checkbox').count(), 4); assert.equal(await box('В работе').isChecked(), true);
  assert.equal(await box('Ожидание согласования').isChecked(), true); checks.push('All known statuses including zero-count are initially visible and checked');
  await monitor.getByRole('button', { name: 'Снять всё', exact: true }).click(); value = await ready();
  assert.deepEqual(value.selected, []); assert.equal(value.snapshot.page.total, 0); await monitor.getByText('Статусы не выбраны.', { exact: false }).waitFor();
  assert.equal(await box('В работе').isChecked(), false); checks.push('Explicit none shows no tasks and a clear way to select statuses, not all');
  await box('В работе').check(); await box('Готово').check(); value = await ready();
  assert.deepEqual(value.selected, ['1', '3']); assert.equal(value.snapshot.page.total, 50); assert(value.snapshot.monitor.items.every(row => ['1', '3'].includes(row.issue.statusId)));
  await capture('multi-status-selection.png');
  const first = new Set(value.snapshot.monitor.items.map(row => row.issue.id));
  await monitor.getByRole('button', { name: 'Следующие', exact: true }).click(); value = await ready();
  assert.equal(value.page, 1); assert(value.snapshot.monitor.items.every(row => !first.has(row.issue.id)));
  await box('Готово').uncheck(); value = await ready(); assert.equal(value.page, 0); assert.equal(value.snapshot.page.total, 25);
  await box('Готово').focus(); await page.keyboard.press('Space'); value = await ready(); assert.equal(value.snapshot.page.total, 50);
  assert.equal(await box('Готово').evaluate(node => node.getRootNode().activeElement === node), true);
  checks.push('Multi-status union spans pages; changes reset page; native Space preserves checkbox focus');
  await mount(); value = await ready(); assert.deepEqual(value.selected, ['1', '3']); checks.push('Selected IDs restored on page reopen in this browser');
  statuses.push({ id: '5', name: 'Новый статус 5', color: '#64748b' }); extra = 1;
  await monitor.evaluate(node => node.load()); await ready(); assert.equal(await box('Новый статус 5').isChecked(), false);
  await monitor.getByRole('button', { name: 'Все статусы', exact: true }).click(); value = await ready(); assert.equal(value.selected, null); assert.equal(value.snapshot.page.total, 76);
  statuses.push({ id: '6', name: 'Новый статус 6', color: '#64748b' }); extra = 2;
  await monitor.evaluate(node => node.load()); await ready(); assert.equal(await box('Новый статус 6').isChecked(), true);
  checks.push('Explicit subset does not silently include new status; All includes later statuses');
  const last = await state(); failRead = true; await monitor.evaluate(node => node.load());
  assert.equal((await state()).snapshot.monitor.lastReadAt, last.snapshot.monitor.lastReadAt);
  assert.equal(await monitor.locator('.monitor-rows article').count(), last.snapshot.monitor.items.length);
  assert.equal(await monitor.locator('.monitor-page .preloader').count(), 0); assert.equal(await box('В работе').isEnabled(), true);
  await capture('status-page-refresh-error.png'); failRead = false; await monitor.evaluate(node => node.load()); await ready();
  checks.push('Failed background page read retains tasks/selection/time and independent checkboxes');
  await monitor.getByRole('button', { name: 'Снять всё', exact: true }).click(); await ready();
  holdSingle = true; const entered = new Promise(resolve => enteredSingle = resolve);
  await box('В работе').check(); await bounded(entered); assert.equal(await box('Готово').isEnabled(), true);
  await box('Готово').check(); value = await ready(); assert.deepEqual(value.selected, ['1', '3']);
  holdSingle = false; releaseSingle(); await monitor.evaluate(node => node.load()); value = await ready(); assert.equal(value.snapshot.page.total, 50);
  checks.push('Delayed obsolete selection is aborted and cannot overwrite a newer choice');
  await page.evaluate(key => { window.statusSet = Storage.prototype.setItem; Storage.prototype.setItem = function(k, v) { if (k === key) throw new DOMException('fixture storage unavailable', 'QuotaExceededError'); return window.statusSet.call(this, k, v); }; }, storageKey);
  await box('Готово').uncheck(); value = await ready(); assert.equal(value.snapshot.page.total, 25); assert(value.preferenceError.includes('не сохранился'));
  await monitor.getByText('Фильтр применён, но выбор не сохранился', { exact: false }).waitFor();
  await page.evaluate(() => Storage.prototype.setItem = window.statusSet);
  checks.push('Unavailable browser preference storage is reported, not a dependency of filtering');
  await page.evaluate(key => localStorage.setItem(key, '{"bad":true}'), storageKey); await mount(); value = await ready();
  assert.deepEqual(value.selected, []); assert(value.preferenceError.includes('Не удалось восстановить'));
  await monitor.getByRole('button', { name: 'Все статусы', exact: true }).click(); value = await ready(); assert.equal(value.preferenceError, '');
  checks.push('Malformed stored selection has a visible reset path; never silently substitutes All');
  await page.evaluate(key => localStorage.setItem(key, '["gone"]'), storageKey); await mount(); value = await ready();
  assert.equal(value.snapshot.page.total, 0); assert.equal(await box('Статус gone').isChecked(), true);
  await monitor.getByRole('button', { name: 'Все статусы', exact: true }).click(); await ready();
   checks.push('Unknown restored status ID stays visible and removable instead of losing user choice');
   await monitor.evaluate(node => node.selectStatuses(Array.from({ length: 128 }, (_, id) => 'saved-' + id))); await ready();
   await box('В работе').click();
   await monitor.getByText('Можно выбрать до 128 отдельных статусов.', { exact: false }).waitFor();
   assert.equal((await state()).selected.length, 128); assert.equal(await box('В работе').isChecked(), false, 'Rejected129th option must not look selected');
   await box('В работе').click(); assert.equal(await box('В работе').isChecked(), false, 'Repeated rejection with unchanged owner state must also restore checkbox');
   await monitor.getByRole('button', { name: 'Все статусы', exact: true }).click(); await ready();
   checks.push('129th selection rejected without a phantom checked option; All remains a visible recovery');
   for (let id = 50; id < 62; id++) statuses.push({ id: String(id), name: 'Дополнительный статус ' + id, color: '#64748b' });
   await monitor.evaluate(node => node.load()); await ready();
   await picker.getByRole('checkbox', { name: /^Дополнительный статус 61/ }).scrollIntoViewIfNeeded();
   assert.equal(await statusSearch.isVisible(), true); assert.equal(await picker.getByRole('button', { name: 'Все статусы', exact: true }).isVisible(), true);
   const geometry = await picker.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
     buttons: [...node.shadowRoot.querySelectorAll('button')].map(item => getComputedStyle(item).fontSize),
     labels: [...node.shadowRoot.querySelectorAll('.status-filter-choice .badge')].map(item => getComputedStyle(item).fontSize),
     popupFits: (() => { const r = node.shadowRoot.querySelector('[popover]').getBoundingClientRect(); return r.left >= 0 && r.top >= 0 && r.right <= innerWidth + 1 && r.bottom <= innerHeight + 1; })() }));
  assert.equal(geometry.overflow, false); assert(geometry.buttons.every(size => size === '14px')); assert(geometry.labels.every(size => size === '14px'));
   assert.equal(geometry.popupFits, true); await capture('all-statuses-final.png');
   await picker.getByRole('button', { name: 'Закрыть', exact: true }).click(); assert((await trigger.innerText()).includes('Статусы: все'));
   await page.screenshot({ path: join(output, 'compact-status-filter.png') }); assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'checks.json'), JSON.stringify({ checks, geometry, errors, writes, requests, simulatedResponses: true }, null, 2));
  console.log('PASS visible maximized Chrome status checkbox fixtures: ' + checks.length);
} catch (error) {
  await writeFile(join(output, 'failure.json'), JSON.stringify({ message: error.message, errors, writes, requests }, null, 2));
  if (page) await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {}); throw error;
} finally { await browser.close(); }
