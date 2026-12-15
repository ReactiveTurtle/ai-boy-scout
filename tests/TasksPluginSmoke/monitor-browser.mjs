import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from './chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 and PLAYWRIGHT_MODULE.');
const [base, project, output] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const chrome = await launchTasksChrome(chromium, output, 'monitor-chrome');
const errors = [], checks = [], commands = [];
try {
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => new URL(route.request().url()).origin === base ? route.continue() : route.abort());
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  const prefix = `${base}/api/plugins/tasks/projects/${project}`;
  page.on('request', request => { if (request.method() !== 'GET') commands.push(new URL(request.url()).pathname); });
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const main = page.locator('tg-tasks');
  await main.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(project);
  await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  const monitor = page.locator('tg-jira-monitor');
  await monitor.getByRole('button', { name: 'Начать наблюдение', exact: false }).waitFor();
  await geometry('initial-wide'); await shot('monitor-initial-wide.png');
  await monitor.getByRole('button', { name: 'Начать наблюдение', exact: false }).click();
  await page.waitForFunction(() => document.querySelector('tg-tasks')?.shadowRoot?.querySelector('tg-jira-monitor')?.snapshot?.monitor?.items?.length === 51);
  await monitor.locator('.monitor-row').first().waitFor();
  await geometry('active-wide'); await shot('monitor-active-wide.png');
  await main.getByRole('button', { name: 'Новая задача', exact: false }).first().click();
  const title = main.getByRole('textbox', { name: 'Название задачи', exact: true }); await title.waitFor();
  const titleBox = await title.boundingBox(); assert(titleBox && titleBox.y >= 0 && titleBox.y < await page.evaluate(() => innerHeight), 'Local task form hidden below Jira rows');
  assert.equal(commands.filter(path => path === `/api/plugins/tasks/projects/${project}/jira/monitor`).length, 1, 'Duplicate start POST');
  await monitor.getByRole('button', { name: 'Пауза', exact: false }).click();
  await monitor.getByRole('button', { name: 'Продолжить наблюдение', exact: false }).waitFor();
  await page.reload({ waitUntil: 'domcontentloaded' }); await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  await monitor.getByRole('button', { name: 'Продолжить наблюдение', exact: false }).waitFor();
  assert.equal(await monitor.locator('.monitor-row').count(), 51, 'Reload lost durable observations');
  const lastRead = await monitor.evaluate(node => node.snapshot.monitor.lastReadAt);
  await page.route(prefix + '/jira/monitor', route => route.request().method() === 'GET' ? route.fulfill({ status: 503, json: { error: 'Owned browser fixture: чтение состояния недоступно.' } }) : route.continue());
  await monitor.evaluate(node => node.load());
  await monitor.getByText('Состояние наблюдения не обновлено', { exact: true }).waitFor();
  assert.equal(await monitor.locator('.monitor-row').count(), 51); assert.equal(await monitor.evaluate(node => node.snapshot.monitor.lastReadAt), lastRead);
  await shot('monitor-fixture-read-error-wide.png'); await page.unroute(prefix + '/jira/monitor');
  // Explicit browser-only projection for reassignment/blocked layouts; the actual
  // worker's reassignment and AInbox workflow are verified by --monitor separately.
  const snapshot = await monitor.evaluate(node => structuredClone(node.snapshot));
  snapshot.monitor.items[0].issue.assigneeKey = 'another-person'; snapshot.monitor.items[0].issue.assigneeDisplayName = 'Другой исполнитель с длинным русским именем';
  snapshot.monitor.items[0].issue.title = 'Переназначенная задача остаётся в наблюдении и обновляется';
  snapshot.monitor.problem = { code: 'OwnedFixture', message: 'Контролируемый UI-сценарий: подключение Jira требует восстановления. Последние данные сохранены.', decisionId: 123, delivery: 'Pending', deliveryError: null };
  await page.route(prefix + '/jira/monitor', route => route.request().method() === 'GET' ? route.fulfill({ json: snapshot }) : route.abort());
  await monitor.evaluate(node => node.load()); await monitor.getByRole('button', { name: 'Ранее на мне', exact: false }).click();
  await monitor.getByRole('heading', { name: 'Переназначенная задача остаётся в наблюдении и обновляется' }).waitFor();
  await monitor.getByRole('button', { name: 'Подключение исправлено — продолжить', exact: true }).waitFor();
  await geometry('fixture-reassigned-wide'); await shot('monitor-fixture-reassigned-wide.png');
  const session = await context.newCDPSession(page); const { windowId } = await session.send('Browser.getWindowForTarget');
  await session.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await session.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await geometry('fixture-narrow'); await shot('monitor-fixture-narrow.png');
  await session.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.unroute(prefix + '/jira/monitor'); await monitor.evaluate(node => node.load());
  await monitor.getByRole('button', { name: 'На мне', exact: false }).click();
  await shot('monitor-final-paused-wide.png'); assert.deepEqual(errors, []);
  await writeFile(join(output, 'monitor-browser-result.json'), JSON.stringify({ passed: true, installed: false, actualStartPauseReload: true, browserOnlyReassignmentAndBlockedLayout: true, checks, errors, commands }, null, 2));
  async function shot(name) { await page.screenshot({ path: join(output, name), fullPage: false }); }
  async function geometry(label) {
    const result = await monitor.evaluate(node => {
      const bad = [...node.shadowRoot.querySelectorAll('input,button,h2,h3,p,a')].filter(item => { const rect = item.getBoundingClientRect(); return rect.width && (rect.left < -1 || rect.right > innerWidth + 1); }).map(item => item.tagName);
      return { overflow: document.documentElement.scrollWidth > innerWidth + 1, bad, inputSizes: [...node.shadowRoot.querySelectorAll('input')].map(item => getComputedStyle(item).fontSize) };
    });
    assert(!result.overflow && !result.bad.length, label + ': overflow ' + JSON.stringify(result)); assert(result.inputSizes.every(value => parseFloat(value) >= 16), 'Input text too small'); checks.push({ label, ...result });
  }
} finally { await chrome.close(); }
