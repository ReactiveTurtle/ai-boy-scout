import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, directory, processId, folder] = process.argv.slice(2), output = resolve(folder);
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], tasks = [], writes = [], layouts = [];
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { const url = new URL(request.url()); if (/\/api\/.*\/tasks\//.test(url.pathname)) tasks.push(url.pathname); if (url.pathname.startsWith('/api/') && request.method() !== 'GET') writes.push(url.pathname); });
await context.route('**/*', route => { const url = new URL(route.request().url()); return ['http:', 'https:'].includes(url.protocol) && !['127.0.0.1', 'localhost'].includes(url.hostname) ? route.abort() : route.continue(); });
const work = page.locator('app-worktree-work');
async function layout(name) {
  const result = await work.evaluate(root => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
    inputs: [...root.querySelectorAll('input:not([type=checkbox]),textarea,select')].filter(x => x.getClientRects().length).map(x => getComputedStyle(x).fontSize),
    clipped: [...root.querySelectorAll('button,label,h2,summary')].filter(x => x.getClientRects().length && (x.scrollWidth > x.clientWidth + 3 || x.scrollHeight > x.clientHeight + 3)).map(x => x.textContent) }));
   assert.equal(result.overflow, false, name); assert.deepEqual(result.clipped, [], name); assert(result.inputs.every(x => x === (name.includes('large') ? '20px' : '16px')));
  layouts.push({ name, ...result }); await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
}
async function start() {
  await page.getByRole('button', { name: 'Выбрать процесс', exact: true }).click();
  await work.getByRole('combobox', { name: 'Процесс для worktree', exact: true }).selectOption(processId);
  await work.getByRole('button', { name: 'Запустить новый процесс', exact: true }).click();
  await work.getByRole('region', { name: 'Запрос процесса', exact: true }).waitFor();
}
async function reply() {
  await work.getByRole('textbox', { name: 'Ответ процессу worktree', exact: true }).fill('Продолжить проверку');
  await work.getByRole('button', { name: 'Отправить ответ', exact: true }).click();
  await work.locator('.status-badge').getByText('Завершён', { exact: true }).waitFor();
}
try {
  await page.goto(base + `/projects/${projectId}/worktree?` + new URLSearchParams({ directory }));
  assert.equal(await page.locator('.workspace-tabs button').first().getAttribute('aria-pressed'), 'true');
  await page.getByRole('button', { name: 'Изменения', exact: true }).click();
  await page.getByRole('article', { name: 'Diff файла file.txt', exact: true }).waitFor();
   await page.getByRole('button', { name: /^Работа и процессы/ }).click();
   await page.locator('tg-development-chat [slot=process] app-worktree-work').waitFor();
   assert.equal(await page.getByRole('heading', { name: 'Работа', exact: true }).count(), 0);
  await page.getByRole('button', { name: 'Контекст worktree', exact: true }).click();
  await work.getByRole('textbox', { name: 'Описание работы в worktree', exact: true }).fill('Описание принадлежит worktree, а не процессу. Длинная русская подпись для проверки переносов.');
  const saved = page.waitForResponse(response => response.url().endsWith('/git/workspace/description') && response.request().method() === 'POST');
  await work.getByRole('button', { name: 'Сохранить описание', exact: true }).click(); assert((await saved).ok());
   await start();
   await page.getByRole('button', { name: 'Изменения', exact: true }).click();
   await page.getByRole('button', { name: 'Работа требует внимания — открыть', exact: true }).click();
   await work.getByRole('region', { name: 'Запрос процесса', exact: true }).waitFor();
   await layout('workspace-human-wait-wide'); await reply();
  await page.getByRole('button', { name: 'Документы и история процессов', exact: true }).click();
  await work.locator('.results-panel').getByText('Результат worktree', { exact: true }).click();
  await work.locator('.results-panel > details > app-markdown').getByText('Ответ человека сохранён без создания задачи.', { exact: true }).waitFor();
  await work.locator('.run-history > summary').click(); await layout('workspace-results-wide');
  await start(); await work.getByRole('button', { name: 'Остановить процесс', exact: true }).click();
  await work.getByRole('button', { name: 'Возобновить процесс', exact: true }).waitFor();
  await page.getByRole('button', { name: 'Изменения', exact: true }).click();
  await page.getByRole('button', { name: 'Замечание к файлу file.txt', exact: true }).click();
  await page.getByRole('textbox', { name: 'Текст замечания worktree', exact: true }).fill('Замечание доступно независимо от остановленного процесса.');
  await page.getByRole('button', { name: 'Сохранить замечание', exact: true }).click();
  await page.getByText('Замечание сохранено. Обработка ИИ запускается отдельно.', { exact: true }).waitFor();
  await page.getByRole('button', { name: /^Работа и процессы/ }).click();
  await work.getByRole('button', { name: 'Возобновить процесс', exact: true }).click();
  await work.getByRole('textbox', { name: 'Ответ процессу worktree', exact: true }).waitFor(); await reply();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650); await layout('workspace-narrow');
   await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await layout('workspace-large');
   await page.reload(); await work.getByRole('textbox', { name: 'Описание работы в worktree', exact: true }).waitFor({ state: 'hidden' });
  await page.getByRole('button', { name: /^Работа и процессы/ }).click();
   const nativeMenu = page.locator('.process-tools-menu:visible > summary'); await nativeMenu.waitFor(); await nativeMenu.click();
   await page.getByRole('button', { name: 'Контекст worktree', exact: true }).click(); assert.match(await work.getByRole('textbox', { name: 'Описание работы в worktree' }).inputValue(), /Описание принадлежит worktree/);
  assert.deepEqual(tasks, [], 'No task API for context/process/review'); assert.deepEqual(errors, []);
  await writeFile(resolve(output, 'browser-result.json'), JSON.stringify({ passed: true, layouts, writes, tasks, errors }, null, 2));
  console.log('PASS visible Chrome: optional workspace description, process start/wait/response/results/history, stop/resume, independent comments, reload and narrow layout; zero task API. ' + output);
} catch (error) { await page.screenshot({ path: resolve(output, 'browser-failure.png'), fullPage: true }); throw error; }
finally { await browser.close(); }
