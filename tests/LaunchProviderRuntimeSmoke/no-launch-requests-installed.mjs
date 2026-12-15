import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const directory = 'C:\\projects\\service-management\\.worktrees\\34756';
const response = await fetch(`${base}/api/projects/${projectId}/worktree/application?${new URLSearchParams({ directory })}`);
assert(response.ok); const state = await response.json();
assert(!('decision' in state)); assert(state.services.every(service => !('decision' in service)));
assert.equal(state.services.find(service => service.name === 'nginx').state, 'Unknown');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const writes = [], errors = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    writes.push({ method: route.request().method(), url: route.request().url() }); return route.abort();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000);
  page.on('pageerror', error => errors.push(error.message));
  const url = `${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`;
  await page.goto(url, { waitUntil: 'domcontentloaded', timeout: 20000 });
  const widget = page.locator('tg-application-launch');
  await widget.getByRole('heading', { name: 'Запуск приложения', exact: true }).waitFor();
  await widget.getByRole('button', { name: 'Проверить состояние', exact: true }).waitFor();
  assert.equal(await widget.locator('.decision,.recovery-panel,textarea').count(), 0);
  assert(!/Нужно решение|Решить|AInbox|Отправить ответ/.test(await widget.innerText()));
  checks.push('real old nginx Unknown remains fenced, has status check and no appeal UI');
  await page.screenshot({ path: join(output, 'launch-wide.png'), fullPage: true });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 580, height: 980 } });
  await page.waitForFunction(() => innerWidth < 700);
  assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
  await page.screenshot({ path: join(output, 'launch-narrow.png'), fullPage: true });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.goto(`${base}/projects/${projectId}/settings`, { waitUntil: 'domcontentloaded', timeout: 20000 });
  const settings = page.getByRole('region', { name: 'Провайдер запуска', exact: true });
  await page.getByRole('heading', { name: 'Провайдер запуска', exact: true }).waitFor();
  const card = page.locator('#launch-provider');
  assert(!/AInbox|Обращение|Запросить решение|Ответ на исходный запрос/.test(await card.innerText()));
  await page.screenshot({ path: join(output, 'provider-settings.png'), fullPage: true });
  checks.push('direct provider selection retained without question/reply workflow');
  await page.goto(url, { waitUntil: 'domcontentloaded', timeout: 20000 });
  await widget.getByRole('button', { name: 'Проверить состояние', exact: true }).waitFor();
  await widget.getByRole('button', { name: 'Проверить состояние', exact: true }).click();
  await widget.getByRole('button', { name: 'Проверить состояние', exact: true }).waitFor();
  await page.screenshot({ path: join(output, 'final-live.png'), fullPage: true });
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, visibleChrome: true, realServiceManagementStarted: false, writes, errors, checks }, null, 2));
  console.log('PASS installed launch without appeals: ' + output);
} catch (error) {
  await writeFile(join(output, 'failure.json'), JSON.stringify({ message: error.message, writes, errors, checks }, null, 2));
  throw error;
} finally { await browser.close(); }
