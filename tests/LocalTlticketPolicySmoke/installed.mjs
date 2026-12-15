import assert from 'node:assert/strict';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1');
const { chromium } = await import(pathToFileURL(resolve(process.argv[2], 'index.mjs')));
const base = 'http://127.0.0.1:5207';
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const page = await browser.newPage({ viewport: null });
try {
  const projects = await (await page.request.get(`${base}/api/projects`)).json();
  const project = projects.find(item => /[\\/]service-management[\\/]?$/i.test(item.fullPath));
  assert(project, 'Service Management project missing');
  const cookieRequests = []; page.on('request', request => { if (request.url().includes('/browser-session')) cookieRequests.push(true); });
  await page.goto(`${base}/projects/${project.id}/settings`);
  await page.getByRole('region', { name: 'Локальный проект', exact: true }).waitFor();
  await page.locator('app-project-application').waitFor();
  assert.equal(await page.locator('app-project-browser-session').count(), 0);
  assert.equal(await page.getByRole('heading', { name: 'Вход в Service Management' }).count(), 0);
  assert.equal(cookieRequests.length, 0, 'Settings still request cookie API');
  const removed = await page.request.get(`${base}/api/projects/${project.id}/browser-session`);
  assert(!removed.headers()['content-type']?.includes('application/json'), 'Removed cookie API still returns JSON');
  const catalog = await (await page.request.get(`${base}/api/processes`)).json();
  const builtIn = catalog.find(item => item.isBuiltInDefault);
  assert(builtIn, 'Default process missing');
  const process = await (await page.request.get(`${base}/api/processes/${builtIn.id}`)).json();
  const testing = process.blocks.flatMap(block => block.stages).filter(stage => ['Тестирование UI: Playwright-сценарии', 'Повторные Playwright и локальные API-тесты после review'].includes(stage.title));
  assert.equal(testing.length, 2);
  assert(testing.every(stage => stage.instructions.includes('%LOCALAPPDATA%/opencode/service-management/tlticket.json') &&
    stage.instructions.includes('пользователь прислал новую — агент сам атомарно обновляет файл')));
  await page.screenshot({ path: resolve('artifacts/local-tlticket-no-settings.png'), fullPage: true });
  console.log('PASS installed Chrome: no separate cookie section or metadata requests; former cookie API removed; both live process stages require local-file read/update. No cookie reads/writes, no Service Management launch.');
} finally { await browser.close(); }
