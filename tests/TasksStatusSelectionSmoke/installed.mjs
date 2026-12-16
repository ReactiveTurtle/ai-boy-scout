import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE || !process.argv[2]) throw new Error('Use invoke-verify + PLAYWRIGHT_MODULE + NEW output.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const base = 'http://127.0.0.1:5207', errors = [], writes = [], checks = [], requests = []; let page;
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (request.method() !== 'GET') { writes.push(url.pathname); return route.abort(); }
    if (url.pathname.endsWith('/jira/monitor/page')) requests.push(url.search);
    return route.continue();
  });
  page = await context.newPage(); page.setDefaultTimeout(45000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const monitor = page.locator('tg-jira-monitor');
  const ready = async () => {
    await monitor.waitFor(); await page.waitForFunction(node => node.snapshot && node.snapshotKey === node.filterKey && !node.reading, await monitor.elementHandle());
     if (!await monitor.getByRole('dialog', { name: 'Выбор статусов', exact: true }).isVisible()) await monitor.getByRole('button', { name: /^Статусы:/ }).click();
     return monitor.evaluate(node => ({ selected: node.selectedStatuses, snapshot: node.snapshot, preferenceError: node.preferenceError }));
  };
  let value = await ready(); const allTotal = value.snapshot.page.total, statuses = value.snapshot.page.statuses.filter(row => row.count > 0);
  assert.equal(value.selected, null); assert(statuses.length >= 2, 'Need two actual nonempty Jira statuses, do not manufacture real tasks.');
  const chosen = statuses.slice(0, 2), ids = chosen.map(row => row.id).sort(), expected = chosen.reduce((sum, row) => sum + row.count, 0);
  await monitor.getByRole('button', { name: 'Снять всё', exact: true }).click(); value = await ready();
  assert.equal(value.snapshot.page.total, 0); assert.deepEqual(value.selected, []); checks.push('Actual backend empty selection is none, not all');
  for (const id of ids) await monitor.locator(`input[type="checkbox"][value=${JSON.stringify(id)}]`).check();
   value = await ready(); assert.deepEqual(value.selected, ids); assert.equal(value.snapshot.page.total, expected);
   assert(value.snapshot.monitor.items.every(row => ids.includes(row.issue.statusId))); checks.push('Two actual Jira statuses selected together; server union/count before pagination');
   const search = monitor.getByRole('searchbox', { name: 'Поиск статуса', exact: true });
   await search.fill(chosen[0].name);
   const matching = value.snapshot.page.statuses.filter(row => row.name.toLocaleLowerCase('ru').includes(chosen[0].name.toLocaleLowerCase('ru')));
   assert.equal(await monitor.getByRole('checkbox').count(), matching.length); assert.deepEqual((await ready()).selected, ids);
   await search.fill(''); await page.keyboard.press('Escape');
   assert.equal(await monitor.getByRole('dialog', { name: 'Выбор статусов', exact: true }).isVisible(), false);
   assert.equal(await monitor.locator('tg-status-multiselect').getByRole('button', { name: /^Статусы:/ }).evaluate(node => node.getRootNode().activeElement === node), true);
   checks.push('Actual status search narrows options without changing selection; Escape closes and returns focus');
   await page.reload({ waitUntil: 'domcontentloaded' }); value = await ready();
  assert.deepEqual(value.selected, ids); assert.equal(value.snapshot.page.total, expected); assert.equal(value.preferenceError, '');
  checks.push('Browser-local choice restored after actual app reload');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  assert.equal((await cdp.send('Browser.getWindowBounds', { windowId })).bounds.windowState, 'maximized');
  await monitor.getByRole('group', { name: 'Показывать статусы' }).scrollIntoViewIfNeeded();
  const shot = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false });
  await writeFile(join(output, 'selected-statuses.png'), Buffer.from(shot.data, 'base64'));
   const geometry = await monitor.locator('tg-status-multiselect').evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
     popupFits: (() => { const r = node.shadowRoot.querySelector('[popover]').getBoundingClientRect(); return r.left >= 0 && r.top >= 0 && r.right <= innerWidth + 1 && r.bottom <= innerHeight + 1; })(),
     buttons: [...node.shadowRoot.querySelectorAll('button')].map(item => getComputedStyle(item).fontSize),
    labels: [...node.shadowRoot.querySelectorAll('.status-filter-choice .badge')].map(item => getComputedStyle(item).fontSize) }));
   assert.equal(geometry.overflow, false); assert.equal(geometry.popupFits, true); assert(geometry.buttons.every(value => value === '14px')); assert(geometry.labels.every(value => value === '14px'));
  await monitor.getByRole('button', { name: 'Все статусы', exact: true }).click(); value = await ready();
   assert.equal(value.selected, null); assert.equal(value.snapshot.page.total, allTotal); checks.push('All statuses restored without changing Jira or task links');
   await monitor.getByRole('button', { name: 'Закрыть', exact: true }).click(); await page.screenshot({ path: join(output, 'compact-status-filter.png') });
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, readOnly: true, chosen, allTotal, expected, geometry, checks, requests, errors, writes }, null, 2));
  console.log('PASS actual installed maximized Chrome status checkbox flow: ' + checks.length);
} catch (error) {
  await writeFile(join(output, 'failure.json'), JSON.stringify({ error: error.message, errors, writes, requests }, null, 2));
  if (page) await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {}); throw error;
} finally { await browser.close(); }
