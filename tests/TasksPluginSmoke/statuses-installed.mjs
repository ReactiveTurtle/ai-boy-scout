import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from './chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 and PLAYWRIGHT_MODULE.');
const [relativeOutput, project] = process.argv.slice(2);
if (!relativeOutput || !/^[0-9a-f-]{36}$/i.test(project ?? '')) throw new Error('Pass NEW output and exact projectId.');
const output = resolve(relativeOutput); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207';
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const chrome = await launchTasksChrome(chromium, output, 'statuses-installed-chrome');
const errors = [], forbidden = [], checks = [];
try {
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request();
    if (new URL(request.url()).origin !== base || request.method() !== 'GET') { forbidden.push({ method: request.method(), path: new URL(request.url()).pathname }); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const main = page.locator('tg-tasks'), monitor = page.locator('tg-jira-monitor'), editor = page.locator('tg-jira-status-settings');
  await main.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(project);
  await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  await page.waitForFunction(() => !!document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor')?.snapshot?.statuses);
  const catalog = await main.evaluate(node => node.request('/api/plugins')); assert.equal(catalog.plugins.find(row => row.id === 'tasks')?.version, '0.1.7');
  const expected = await monitor.evaluate(node => {
    const rows = node.snapshot.monitor.items.filter(row => row.issue.assigneeKey === node.snapshot.monitor.account.key);
    const ranks = new Map(node.snapshot.statuses.map((row, index) => [row.id, index])); const compare = new Intl.Collator('ru', { numeric: true, sensitivity: 'base' });
    return rows.sort((a, b) => ranks.get(a.issue.statusId) - ranks.get(b.issue.statusId) || compare.compare(a.issue.key, b.issue.key) || compare.compare(a.issue.id, b.issue.id)).slice(0, 100).map(row => row.issue.id);
  });
  assert.deepEqual(await monitor.locator('.monitor-row').evaluateAll(nodes => nodes.map(node => node.dataset.jiraId)), expected, 'Installed rows not sorted before pagination');
  await monitor.locator('.monitor-sort').scrollIntoViewIfNeeded(); await shot('installed-status-tasks-wide.png');
  await monitor.getByRole('button', { name: 'Порядок и цвета статусов', exact: false }).click();
  await editor.locator('[data-status-id]').first().waitFor();
  const before = await editor.evaluate(node => ({ revision: node.snapshot.revision, items: structuredClone(node.snapshot.items) }));
  assert.deepEqual(await ids(), before.items.map(row => row.id));
  if (before.items.length > 1) {
    await editor.locator(`[data-status-id="${before.items[1].id}"]`).getByRole('button', { name: 'Выше', exact: false }).click();
    assert.equal((await ids())[0], before.items[1].id);
    await editor.locator(`[data-status-id="${before.items[1].id}"] input[type=color]`).evaluate(node => { node.value = '#175cd3'; node.dispatchEvent(new Event('input', { bubbles: true })); });
    assert.equal(await editor.locator(`[data-status-id="${before.items[1].id}"] input`).inputValue(), '#175cd3');
    await editor.getByRole('button', { name: 'Отменить изменения', exact: true }).click();
    assert.deepEqual(await ids(), before.items.map(row => row.id));
  }
  await editor.evaluate(node => node.scrollIntoView({ block: 'start' })); await page.evaluate(() => scrollBy(0, -80));
  await geometry('installed-settings-wide'); await shot('installed-status-settings-wide.png');
  const session = await context.newCDPSession(page); const { windowId } = await session.send('Browser.getWindowForTarget');
  await session.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await session.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 600);
  await editor.evaluate(node => node.scrollIntoView({ block: 'start' })); await page.evaluate(() => scrollBy(0, -80));
  await geometry('installed-settings-narrow'); await shot('installed-status-settings-narrow-top.png');
  await editor.getByRole('button', { name: 'Сохранить настройки статусов', exact: false }).scrollIntoViewIfNeeded(); await shot('installed-status-settings-narrow-actions.png');
  await session.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 1000);
  await editor.evaluate(node => node.scrollIntoView({ block: 'start' })); await page.evaluate(() => scrollBy(0, -80)); await shot('installed-status-settings-final.png');
  const after = await editor.evaluate(node => node.request(node.url('jira/statuses')));
  assert.equal(after.revision, before.revision); assert.deepEqual(after.items, before.items, 'Read-only UI check changed user preferences');
  assert.deepEqual(errors, []); assert.deepEqual(forbidden, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, version: '0.1.7', project, statuses: before.items.map(row => ({ id: row.id, name: row.name, color: row.color })), preferencesUnchanged: true, browserWrites: false, actualSortedFirstPage: true, checks, errors, forbidden }, null, 2));
  async function ids() { return editor.locator('[data-status-id]').evaluateAll(nodes => nodes.map(node => node.dataset.statusId)); }
  async function shot(name) { await page.screenshot({ path: join(output, name), fullPage: false }); }
  async function geometry(label) {
    const result = await editor.evaluate(node => {
      const bounds = node.getBoundingClientRect();
      return { overflow: document.documentElement.scrollWidth > innerWidth + 1,
        bad: [...node.shadowRoot.querySelectorAll('input,button,h2,p,li')].filter(item => { const rect = item.getBoundingClientRect(); return rect.width && (rect.left < Math.max(-1, bounds.left - 1) || rect.right > Math.min(innerWidth + 1, bounds.right + 1)); }).map(item => item.tagName),
        inputSizes: [...node.shadowRoot.querySelectorAll('input')].map(item => getComputedStyle(item).fontSize) };
    });
    assert(!result.overflow && !result.bad.length, label + ': overflow ' + JSON.stringify(result)); assert(result.inputSizes.every(value => parseFloat(value) >= 16), 'Input text too small'); checks.push({ label, ...result });
  }
} finally { await chrome.close(); }
