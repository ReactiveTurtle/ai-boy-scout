import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from './chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 + PLAYWRIGHT_MODULE.');
const [relativeOutput, project] = process.argv.slice(2);
assert(relativeOutput && /^[0-9a-f-]{36}$/i.test(project ?? ''));
const output = resolve(relativeOutput); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', errors = [], forbidden = [], checks = [];
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const chrome = await launchTasksChrome(chromium, output, 'recovery-settings-chrome');
try {
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request();
    if (new URL(request.url()).origin !== base || request.method() !== 'GET') { forbidden.push({ method: request.method(), path: new URL(request.url()).pathname }); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const main = page.locator('tg-tasks'), monitor = main.locator('tg-jira-monitor');
  await main.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(project);
  const tabs = main.getByRole('navigation', { name: 'Разделы задач', exact: true });
  await tabs.getByRole('button', { name: 'Задачи', exact: true }).click();
  await monitor.getByRole('heading', { name: 'Задачи Jira', exact: true }).waitFor();
  await page.waitForFunction(() => !!document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor')?.snapshot?.monitor);
  const catalog = await main.evaluate(node => node.request('/api/plugins'));
  assert.equal(catalog.plugins.find(row => row.id === 'tasks')?.version, '0.1.14');
  const live = await monitor.evaluate(node => structuredClone(node.snapshot));
  assert(live.monitor?.problem, 'This installed scenario expects the existing monitor problem; never create one.');
  const text = await monitor.locator('.monitor-panel').innerText();
  assert.doesNotMatch(text, /Квитанц|RequestId|AInbox|Проверить квитанцию|Исходный запрос|Как продолжить наблюдение|Новый ID/);
  assert.equal(await monitor.locator('tg-alert').count(), 1);
  const positions = await main.evaluate(node => {
    const project = node.shadowRoot.querySelector('.project-bar').getBoundingClientRect();
    const tabs = node.shadowRoot.querySelector('.page-tabs').getBoundingClientRect();
    return { belowProject: tabs.top >= project.bottom, alignedLeft: Math.abs(project.left - tabs.left) < 2 };
  });
  assert(positions.belowProject && positions.alignedLeft); checks.push({ label: 'live-user-facing-recovery', ...positions });
  await shot('installed-tasks.png');
  await monitor.locator('tg-alert').getByRole('button', { name: 'Настройки Jira', exact: true }).click();
  const sections = main.getByRole('navigation', { name: 'Разделы настроек', exact: true });
  await sections.getByRole('button', { name: 'Подключение Jira', exact: true }).waitFor();
  await main.getByRole('textbox', { name: 'JIRA_BASE_URL', exact: true }).waitFor();
  await shot('installed-settings-connection.png');
  await sections.getByRole('button', { name: 'Источник задач', exact: true }).click();
  await main.getByRole('textbox', { name: 'Ссылка на доску Jira с быстрым фильтром', exact: true }).waitFor();
  assert.equal(await main.getByRole('textbox', { name: 'JIRA_BASE_URL', exact: true }).isVisible(), false);
  await shot('installed-settings-source.png');
  await sections.getByRole('button', { name: 'Статусы и цвета', exact: true }).click();
  await main.getByRole('heading', { name: 'Порядок и цвета статусов', exact: false }).waitFor();
  await page.waitForFunction(() => !!document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-status-settings')?.snapshot);
  await shot('installed-settings-statuses.png');
  await sections.getByRole('button', { name: 'Подключение Jira', exact: true }).click();
  const address = main.getByRole('textbox', { name: 'JIRA_BASE_URL', exact: true });
  const originalAddress = await address.inputValue(); await address.fill(originalAddress + '/owned-browser-draft');
  await sections.getByRole('button', { name: 'Источник задач', exact: true }).click();
  await sections.getByRole('button', { name: 'Подключение Jira', exact: true }).click();
  assert.equal(await address.inputValue(), originalAddress + '/owned-browser-draft');
  await address.fill(originalAddress); await main.evaluate(node => { node.jiraDirty = false; });
  checks.push({ label: 'settings-three-sections', draftPreserved: true, serverWrites: false });
  await tabs.getByRole('button', { name: 'Задачи', exact: true }).click();
  await monitor.getByRole('button', { name: 'Порядок и цвета статусов', exact: false }).click();
  assert.equal(await sections.getByRole('button', { name: 'Статусы и цвета', exact: true }).getAttribute('aria-pressed'), 'true');
  await tabs.getByRole('button', { name: 'Задачи', exact: true }).click();

  // Browser-only transport fixtures below. No production commands or Jira requests.
  const prefix = `${base}/api/plugins/tasks/projects/${project}`;
  let projection = structuredClone(live), posts = [];
  const original = { path: `/api/plugins/tasks/projects/${project}/jira/monitor/reply`, body: { requestId: crypto.randomUUID(), expectedRevision: live.monitor.revision, decisionId: live.monitor.problem.decisionId, optionId: 'retry' } };
  await page.route(prefix + '/jira/monitor', route => route.fulfill({ contentType: 'application/json', body: JSON.stringify(projection) }));
  await page.route(prefix + '/receipts/' + original.body.requestId, route => route.fulfill({ status: 404, contentType: 'application/json', body: JSON.stringify({ error: 'Квитанция пока не найдена. RequestId raw transport' }) }));
  await page.route(prefix + '/jira/monitor/reply', route => {
    const body = route.request().postDataJSON(); assert.deepEqual(body, original.body); posts.push(body);
    projection = { ...projection, monitor: { ...projection.monitor, revision: projection.monitor.revision + 1, problem: null } };
    return route.fulfill({ contentType: 'application/json', body: JSON.stringify({ requestId: body.requestId, state: 'Completed' }) });
  });
  await monitor.evaluate((node, pending) => { node.pending = pending; sessionStorage.setItem(node.key, JSON.stringify(pending)); node.error = 'Квитанция пока не найдена. RequestId raw transport'; }, original);
  await monitor.evaluate(node => node.load());
  await monitor.getByRole('button', { name: 'Повторить действие', exact: true }).waitFor();
  assert.doesNotMatch(await monitor.locator('.monitor-panel').innerText(), /Квитанц|RequestId|AInbox|Новый ID/);
  await monitor.locator('tg-alert').getByRole('button', { name: 'Настройки Jira', exact: true }).click();
  await sections.getByRole('button', { name: 'Подключение Jira', exact: true }).waitFor();
  await tabs.getByRole('button', { name: 'Задачи', exact: true }).click();
  await monitor.getByRole('button', { name: 'Повторить действие', exact: true }).click();
  await page.waitForFunction(() => !document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor')?.pending);
  assert.equal(posts.length, 1);
  checks.push({ label: 'missing-receipt-exact-retry', browserOnlyFixture: true, originalIdPreserved: true, settingsIndependent: true, automaticPosts: false });

  await page.unroute(prefix + '/jira/monitor'); await page.unroute(prefix + '/jira/monitor/reply');
  await page.unroute(prefix + '/receipts/' + original.body.requestId);
  await monitor.evaluate(node => node.load());
  await page.evaluate(() => scrollTo({ top: 0 })); await shot('installed-final.png');
  const geometry = await main.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
    inputSizes: [...node.shadowRoot.querySelectorAll('input,select,textarea')].map(item => getComputedStyle(item).fontSize) }));
  assert(!geometry.overflow && geometry.inputSizes.every(value => parseFloat(value) >= 16));
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  const window = await cdp.send('Browser.getWindowBounds', { windowId }); assert.equal(window.bounds.windowState, 'maximized');
  assert.deepEqual(errors, []); assert.deepEqual(forbidden, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, version: '0.1.14', window, geometry, checks, serverWrites: false, actualJiraRetry: false, actualSettingsSave: false, errors, forbidden }, null, 2));
  async function shot(name) { await page.screenshot({ path: join(output, name), fullPage: false }); }
} catch (error) { await writeFile(join(output, 'failure.json'), JSON.stringify({ passed: false, error: error.stack, checks, errors, forbidden }, null, 2)); throw error; }
finally { await chrome.close(); }
