import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { directoryUsersPresentation } from './directory-users-presentation.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, output, directory, requestId, pid] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [], geometry = [];
page.on('pageerror', error => errors.push(error.message));
const api = `/api/plugins/git-worktrees/projects/${projectId}/removal-queue/${requestId}/directory-users`;
let mode = 'hold', release, entered;
const held = new Promise(resolve => { release = resolve; }), started = new Promise(resolve => { entered = resolve; });
let releaseLate, enteredLate, finishedLate;
const lateHeld = new Promise(resolve => { releaseLate = resolve; }), lateStarted = new Promise(resolve => { enteredLate = resolve; }), lateFinished = new Promise(resolve => { finishedLate = resolve; });
await context.route('**/*', async route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
  if (url.pathname === api) {
    if (mode === 'late') {
      const response = await route.fetch(); enteredLate(); await lateHeld;
      // Navigation intentionally aborts this old fetch. The finished real response
      // must never update a detached observer or a newly mounted screen.
      await route.fulfill({ response }).catch(() => {}); finishedLate(); return;
    }
    if (mode === 'hold') { entered(); await held; }
    if (mode === 'error') return route.fulfill({ status: 503, json: { error: 'Fixture: диагностика временно недоступна' } });
    if (mode === 'unsupported') return route.fulfill({ json: { state: 'Unsupported', checkedAt: null, processes: [], message: 'Fixture: система не поддерживается. Закройте программы вручную.' } });
    if (['presentation', 'diagnostic-only', 'empty'].includes(mode)) {
      const response = await route.fetch(), value = await response.json();
      const diagnostic = { pid: 2000000001, startedAt: value.checkedAt, name: 'dotnet — служебная проверка', executable: 'C:\\fixture\\Очень длинный путь программы диагностики\\dotnet.exe', error: null, diagnosticProcess: true };
      value.processes = mode === 'empty' ? [] : mode === 'diagnostic-only' ? [diagnostic] : [...value.processes.filter(user => !user.diagnosticProcess), diagnostic];
      return route.fulfill({ response, json: value });
    }
  }
  return route.continue();
});
const exact = value => new RegExp('^' + value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') + '$');
const row = page.locator('.worktree-card').filter({ has: page.locator('.worktree-path').filter({ hasText: exact(directory) }) }).first();
const widget = row.locator('tg-worktree-remove'), users = widget.locator('tg-worktree-directory-users');
async function open() { if (!await row.locator('.row-menu').evaluate(menu => menu.matches(':popover-open'))) await row.locator('.row-menu-trigger').click(); }
async function snapshot(name) {
  await open(); await users.getByRole('button', { name: 'Проверить процессы', exact: true }).scrollIntoViewIfNeeded();
  const result = await users.evaluate(element => {
    const menu = element.getRootNode().host.closest('.row-menu'), rect = menu.getBoundingClientRect(), root = element.shadowRoot;
    return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1 || root.querySelector('section').scrollWidth > root.querySelector('section').clientWidth + 2,
      inside: rect.left >= -1 && rect.right <= innerWidth + 1 && rect.top >= -1 && rect.bottom <= innerHeight + 1,
      text: [...root.querySelectorAll('p,strong,button')].map(node => ({ size: parseFloat(getComputedStyle(node).fontSize), clipped: node.scrollWidth > node.clientWidth + 2 })) };
  });
  assert(result.inside && !result.overflow && result.text.every(text => text.size >= 14 && !text.clipped), JSON.stringify(result));
  const presentation = await directoryUsersPresentation(users);
  assert.equal(await widget.locator('.decision-guidance').count(), 1);
  assert((await widget.locator('.decision-guidance').textContent()).includes('Уже удалённые файлы автоматически не возвращаются'));
  geometry.push({ name, ...result, presentation }); await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
}
try {
  await page.goto(`${base}/projects/${projectId}`); await open(); await started;
  await users.getByRole('status', { name: 'Поиск владельцев папки' }).waitFor();
  assert(await widget.getByRole('button', { name: 'Отложить', exact: true }).isEnabled(), 'Diagnostic GET blocks independent decision');
  assert(await users.getByRole('button', { name: 'Проверить процессы', exact: true }).isDisabled());
  assert.equal(await users.getByText(/Сейчас владельцы папки не найдены/).count(), 0);
  release(); mode = 'normal';
  await users.getByText(`PID ${pid}`, { exact: true }).waitFor(); await snapshot('directory-users-wide');
  await users.getByRole('button', { name: 'Проверить процессы', exact: true }).focus(); await page.keyboard.press('Tab');
  assert(await widget.getByRole('button', { name: 'Повторить после исправления', exact: true }).evaluate(button => button.getRootNode().activeElement === button && getComputedStyle(button).outlineStyle === 'solid'), 'Retry must be keyboard-reachable after diagnostic controls');
  const time = await users.locator('time').getAttribute('datetime');
  mode = 'error'; await users.getByRole('button', { name: 'Проверить процессы', exact: true }).click();
  await users.getByRole('alert').filter({ hasText: 'диагностика временно недоступна' }).waitFor();
  assert(await users.getByText(`PID ${pid}`, { exact: true }).isVisible()); assert.equal(await users.locator('time').getAttribute('datetime'), time);
  await snapshot('directory-users-error');
  mode = 'unsupported'; await users.getByRole('button', { name: 'Проверить процессы', exact: true }).click();
  await users.getByRole('alert').filter({ hasText: 'система не поддерживается' }).waitFor();
  assert.equal(await users.locator('time').getAttribute('datetime'), time);
  mode = 'normal'; await users.getByRole('button', { name: 'Проверить процессы', exact: true }).click();
  await users.getByRole('alert').waitFor({ state: 'detached' });
  for (const scenario of ['presentation', 'diagnostic-only', 'empty']) {
    mode = scenario; await users.getByRole('button', { name: 'Проверить процессы', exact: true }).click();
    await page.waitForFunction(() => [...document.querySelectorAll('tg-worktree-remove')].some(widget => {
      const users = widget.shadowRoot.querySelector('tg-worktree-directory-users'); return users && !users.loading;
    }));
    await snapshot(`directory-users-${scenario}`);
  }
  mode = 'normal'; await users.getByRole('button', { name: 'Проверить процессы', exact: true }).click();
  await users.getByText(`PID ${pid}`, { exact: true }).waitFor();
  const oldElement = await users.elementHandle(), oldTime = await users.locator('time').getAttribute('datetime');
  mode = 'late'; await users.getByRole('button', { name: 'Проверить процессы', exact: true }).click(); await lateStarted;
  assert.equal(await users.locator('time').getAttribute('datetime'), oldTime);
  await page.getByRole('link', { name: 'Проекты', exact: true }).first().click(); await page.waitForURL(url => ['/', '/projects'].includes(url.pathname));
  assert.equal(await oldElement.evaluate(element => element.isConnected), false);
  releaseLate(); await lateFinished;
  assert.equal(await oldElement.evaluate(element => element.result.checkedAt), oldTime, 'Detached observer accepted a late result');
  mode = 'normal'; await page.goto(`${base}/projects/${projectId}`); await open(); await users.getByText(`PID ${pid}`, { exact: true }).waitFor();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650); await snapshot('directory-users-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await snapshot('directory-users-narrow-125');
  await page.evaluate(() => document.documentElement.style.fontSize = ''); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.reload(); await open(); await users.getByText(`PID ${pid}`, { exact: true }).waitFor();
  await snapshot('directory-users-final');
  await page.keyboard.press('Escape'); const panel = page.locator('tg-worktree-removal-queue');
  await panel.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
  const queued = panel.locator(`[data-request-id="${requestId}"] tg-worktree-directory-users`);
  await queued.getByText(`PID ${pid}`, { exact: true }).waitFor();
  await directoryUsersPresentation(queued);
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(resolve(output, 'directory-users-browser-result.json'), JSON.stringify({ passed: true, errors, writes, geometry, pid, requestId }, null, 2));
  console.log('PASS visible Chrome directory users: exact native PID, initial delay/independent actions, refresh error/unsupported preserves data/time, reload, queue, wide/narrow/125%; no writes.');
} catch (error) { await page.screenshot({ path: resolve(output, 'directory-users-failure.png'), fullPage: true }); throw error; }
finally { release(); releaseLate(); await browser.close(); }
