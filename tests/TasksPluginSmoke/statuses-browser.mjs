import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from './chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 and PLAYWRIGHT_MODULE.');
const [base, project, output] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const chrome = await launchTasksChrome(chromium, output, 'statuses-chrome');
const errors = [], checks = [], posts = [];
try {
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => new URL(route.request().url()).origin === base ? route.continue() : route.abort());
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  const prefix = `${base}/api/plugins/tasks/projects/${project}`, statusPath = prefix + '/jira/statuses';
  page.on('request', request => { if (request.method() === 'POST') posts.push(new URL(request.url()).pathname); });
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const main = page.locator('tg-tasks'), monitor = page.locator('tg-jira-monitor'), editor = page.locator('tg-jira-status-settings');
  await main.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(project);
  await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor')?.snapshot?.monitor?.items?.length === 51);
  await monitor.getByRole('button', { name: 'Порядок и цвета статусов', exact: false }).click();
  await editor.locator('[data-status-id="4"]').waitFor(); await geometry('settings-wide-initial'); await shot('status-settings-initial-wide.png');
  await editor.getByRole('button', { name: 'Выше: Завершено', exact: true }).click(); await setColor('4', '#0000ff');
  assert.deepEqual(await ids(), ['4', '3']);
  // Persist once, lose only its ACK, then reconcile on reload without another POST.
  await page.route(statusPath, async route => { if (route.request().method() !== 'POST') return route.continue(); const response = await route.fetch(); assert.equal(response.status(), 200); await route.abort('failed'); });
   await editor.getByRole('button', { name: 'Сохранить настройки статусов', exact: false }).click();
  await editor.getByRole('button', { name: 'Проверить квитанцию', exact: true }).waitFor();
  await editor.getByText('Настройки не сохранены', { exact: true }).waitFor();
  await page.waitForFunction(() => { const node = document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-status-settings'); return !!node?.pending && !node.busy; });
  assert.equal(posts.filter(path => path.endsWith('/jira/statuses')).length, 1);
  await page.unroute(statusPath); await page.reload({ waitUntil: 'domcontentloaded' });
  await main.getByRole('button', { name: 'Настройки', exact: true }).click();
  await page.waitForFunction(() => { const node = document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-status-settings'); return node?.snapshot && !node.pending && !node.dirty; });
   assert.deepEqual(await ids(), ['4', '3']); assert.equal(await editor.locator('[data-status-id="4"] input[type=color]').inputValue(), '#0000ff');
  assert.equal(posts.filter(path => path.endsWith('/jira/statuses')).length, 1, 'Reload repeated status POST');
  await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor')?.snapshot?.statuses?.[0]?.id === '4');
  assert.equal(await monitor.locator('.monitor-row').first().getAttribute('data-jira-id'), '9002');
  assert.deepEqual(await monitor.locator('.monitor-row .badge').first().evaluate(node => ({ bg: getComputedStyle(node).backgroundColor, fg: getComputedStyle(node).color })), { bg: 'rgb(0, 0, 255)', fg: 'rgb(255, 255, 255)' });
  await geometry('tasks-custom-order-wide'); await shot('status-sorted-tasks-wide.png');
  await generation(1);
  await page.waitForFunction(() => document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor')?.snapshot?.statuses?.[0]?.id === '9');
  assert.equal(await monitor.locator('.monitor-row').first().getAttribute('data-jira-id'), '9001');
  await main.getByRole('button', { name: 'Настройки', exact: true }).click(); await editor.locator('[data-status-id="9"]').waitFor();
  assert.deepEqual(await ids(), ['9', '4', '3']); await setColor('3', '#ff8800');
  await generation(4); await main.evaluate(async node => { const project = node.projectId; for (let count = 0; count < 60; count++) { const value = await node.request(`/api/plugins/tasks/projects/${project}/jira/statuses`); if (value.items[0]?.id === '10') return; await new Promise(resolve => setTimeout(resolve, 100)); } throw new Error('New status not discovered'); });
   await editor.getByRole('button', { name: 'Сохранить настройки статусов', exact: false }).click();
  await editor.getByText('Статусы или настройки изменились', { exact: true }).waitFor();
   assert.equal(await editor.locator('[data-status-id="3"] input[type=color]').inputValue(), '#ff8800');
  await editor.getByRole('button', { name: 'Применить мой черновик к новой редакции', exact: true }).click();
  assert.deepEqual(await ids(), ['10', '9', '4', '3']);
   await editor.getByRole('button', { name: 'Сохранить настройки статусов', exact: false }).click();
  await page.waitForFunction(() => { const node = document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-status-settings'); return node?.snapshot && !node.dirty && !node.pending; });
  await editor.evaluate(node => node.scrollIntoView({ block: 'start' })); await page.evaluate(() => scrollBy(0, -80));
  await geometry('settings-new-first-wide'); await shot('status-settings-new-first-wide.png');
  await setColor('3', '#112233');
  await page.route(statusPath, route => route.request().method() === 'GET' ? route.fulfill({ status: 503, json: { error: 'Owned browser fixture: settings read failed.' } }) : route.continue());
  await editor.getByRole('button', { name: 'Перечитать', exact: false }).click(); await editor.getByText('Настройки статусов не прочитаны', { exact: true }).waitFor();
   assert.equal(await editor.locator('[data-status-id="3"] input[type=color]').inputValue(), '#112233'); await shot('status-fixture-read-error-wide.png');
  await page.unroute(statusPath); await editor.getByRole('button', { name: 'Перечитать', exact: false }).click();
  await page.waitForFunction(() => !document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-status-settings')?.reading);
  await editor.getByRole('button', { name: 'Отменить изменения', exact: true }).click();
  const session = await context.newCDPSession(page); const { windowId } = await session.send('Browser.getWindowForTarget');
  await session.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await session.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 600);
  await editor.evaluate(node => node.scrollIntoView({ block: 'start' })); await page.evaluate(() => scrollBy(0, -80));
  await geometry('settings-narrow'); await shot('status-settings-narrow-top.png');
   await editor.getByRole('button', { name: 'Сохранить настройки статусов', exact: false }).scrollIntoViewIfNeeded(); await shot('status-settings-narrow-actions.png');
  await session.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor')?.snapshot?.statuses?.[0]?.id === '10');
  assert.equal(await monitor.locator('.monitor-row').first().getAttribute('data-jira-id'), '9005'); await shot('status-tasks-final-wide.png');
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'statuses-browser-result.json'), JSON.stringify({ passed: true, installed: false, actualOwnerApi: true, orderAndColorPersisted: true, newStatusFirst: true, retainedDraft: true, lostAckReceiptRecovery: true, checks, errors, posts }, null, 2));
  async function ids() { return editor.locator('[data-status-id]').evaluateAll(nodes => nodes.map(node => node.dataset.statusId)); }
  async function setColor(id, color) { await editor.locator(`[data-status-id="${id}"] input[type=color]`).evaluate((node, value) => { node.value = value; node.dispatchEvent(new Event('input', { bubbles: true })); }, color); }
  async function generation(value) { await main.evaluate(async (node, generation) => { await node.request(`/owned-fixture/status-generation/${generation}`, { method: 'POST' }); const state = await node.request(`/api/plugins/tasks/projects/${node.projectId}/jira/monitor`); await node.request(`/api/plugins/tasks/projects/${node.projectId}/jira/monitor`, { method: 'POST', body: JSON.stringify({ requestId: crypto.randomUUID(), expectedRevision: state.monitor.revision, action: 'refresh' }) }); }, value); }
  async function shot(name) { await page.screenshot({ path: join(output, name), fullPage: false }); }
  async function geometry(label) {
    const component = label.startsWith('tasks') ? monitor : editor;
    const result = await component.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
      bad: [...node.shadowRoot.querySelectorAll('input,button,h2,p,li')].filter(item => { const rect = item.getBoundingClientRect(); return rect.width && (rect.left < -1 || rect.right > innerWidth + 1); }).map(item => item.tagName),
      inputSizes: [...node.shadowRoot.querySelectorAll('input')].map(item => getComputedStyle(item).fontSize) }));
    assert(!result.overflow && !result.bad.length, label + ': overflow ' + JSON.stringify(result)); assert(result.inputSizes.every(value => parseFloat(value) >= 16), 'Input text too small'); checks.push({ label, ...result });
  }
} finally { await chrome.close(); }
