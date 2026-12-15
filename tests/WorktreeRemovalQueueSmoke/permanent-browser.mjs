import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, output, directory, requestId, cleanDirectory] = process.argv.slice(2);
assert.notEqual(new URL(base).port, '5207', 'Never execute this mutating fixture on the installed application.');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const chrome = await launchChrome(chromium, output), browser = chrome.browser;
const context = await browser.newContext({ viewport: null }), page = await context.newPage();
page.setDefaultTimeout(20000);
const errors = [], writes = [], geometry = [];
page.on('pageerror', error => errors.push(error.message));
let queueFailure = false, usersDelay = false, releaseUsers;
const heldUsers = new Promise(resolve => { releaseUsers = resolve; });
await context.route('**/*', async route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (queueFailure && request.method() === 'GET' && url.pathname.endsWith('/removal-queue')) return route.fulfill({ status: 503, json: { error: 'Fixture: очередь временно недоступна' } });
  if (usersDelay && url.pathname.endsWith('/directory-users')) await heldUsers;
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    writes.push({ path: url.pathname, body: request.postDataJSON() });
    assert.equal(url.pathname, `/api/plugins/git-worktrees/projects/${projectId}/removal-queue`);
    assert.equal(request.postDataJSON().directory, cleanDirectory);
    assert.equal(request.postDataJSON().permanent, true);
  }
  return route.continue();
});
const rowFor = path => page.locator(`.worktree-card[data-tree=${JSON.stringify(path)}]`);
const widget = rowFor(directory).locator('tg-worktree-remove');
const decision = widget.getByRole('region', { name: 'Решение об удалении worktree' });
async function screenshot(name) {
  const view = await decision.evaluate(element => {
    const box = element.getBoundingClientRect();
    return { width: innerWidth, height: box.height, overflow: document.documentElement.scrollWidth > innerWidth + 1 || element.scrollWidth > element.clientWidth + 2,
      controls: [...element.querySelectorAll('button')].map(button => ({ text: button.textContent, size: parseFloat(getComputedStyle(button).fontSize), clipped: button.scrollWidth > button.clientWidth + 2 })) };
  });
  assert(!view.overflow && view.controls.every(button => button.size >= 14 && !button.clipped), JSON.stringify(view));
  geometry.push({ name, ...view }); await decision.scrollIntoViewIfNeeded();
  await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true, timeout: 20000 });
}
try {
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded' });
  await decision.getByRole('button', { name: 'Удалить навсегда', exact: true }).waitFor();
  assert.equal(await decision.getByText('Повторить после исправления', { exact: true }).count(), 0);
  assert.equal(await decision.locator('tg-worktree-directory-users').count(), 0, 'Unneeded diagnostics must not be loaded on the main path');
  await decision.getByText(/В прошлый раз папку использовала программа/).waitFor();
  await screenshot('permanent-wide');
  usersDelay = true;
  await decision.getByRole('button', { name: 'Проблемы прошлой попытки', exact: true }).click();
  const problems = widget.getByRole('dialog', { name: 'Проблемы удаления', exact: true });
  await problems.getByRole('status', { name: 'Поиск владельцев папки' }).waitFor();
  assert(await problems.getByRole('button', { name: 'Закрыть', exact: true }).isEnabled());
  await problems.getByRole('button', { name: 'Закрыть', exact: true }).click();
  releaseUsers(); usersDelay = false;
  assert(await decision.getByRole('button', { name: 'Удалить навсегда', exact: true }).isEnabled());
  await decision.getByRole('button', { name: 'Проблемы прошлой попытки', exact: true }).click();
  await problems.getByText(/Останавливать их заранее не нужно/).waitFor();
  await problems.locator('time').waitFor();
  await page.screenshot({ path: resolve(output, 'permanent-problems.png'), fullPage: true, timeout: 20000 });
  await problems.getByRole('button', { name: 'Закрыть', exact: true }).click();
  queueFailure = true;
  await page.getByText(/очередь временно недоступна/).first().waitFor();
  assert(await decision.getByRole('button', { name: 'Удалить навсегда', exact: true }).isDisabled());
  queueFailure = false;
  await page.waitForFunction(() => [...document.querySelectorAll('tg-worktree-catalog')].some(catalog => [...catalog.shadowRoot.querySelectorAll('tg-contribution-slot')].length > 0));
  await decision.getByRole('button', { name: 'Удалить навсегда', exact: true }).waitFor();
  await page.waitForFunction(id => {
    const walk = root => [...root.querySelectorAll('*')].some(element => element.localName === 'tg-worktree-remove' && element.job?.requestId === id && !element.queueError || element.shadowRoot && walk(element.shadowRoot));
    return walk(document);
  }, requestId);
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650); await screenshot('permanent-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await screenshot('permanent-narrow-125');
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  const clean = rowFor(cleanDirectory).locator('tg-worktree-remove');
  await clean.getByRole('button', { name: 'Удалить навсегда', exact: true }).click();
  const confirm = clean.getByRole('dialog', { name: 'Удалить копию навсегда?', exact: true });
  await confirm.getByText(/включая несохранённые изменения и игнорируемые файлы/).waitFor();
  assert.equal(await confirm.getByRole('checkbox').count(), 0);
  await page.screenshot({ path: resolve(output, 'permanent-confirm.png'), fullPage: true, timeout: 20000 });
  await confirm.getByRole('button', { name: 'Удалить навсегда', exact: true }).click();
  await clean.getByText(/Удаление добавлено в очередь|В очереди/).first().waitFor();
  const stop = Date.now() + 20000;
  while (Date.now() < stop) {
    const response = await context.request.get(`${base}/api/plugins/git-worktrees/projects/${projectId}/removal-queue`);
    const jobs = (await response.json()).items;
    if (jobs.some(job => job.directory === cleanDirectory && job.state === 'Completed')) break;
    await page.waitForTimeout(100);
  }
  const queue = await (await context.request.get(`${base}/api/plugins/git-worktrees/projects/${projectId}/removal-queue`)).json();
  assert(queue.items.some(job => job.directory === cleanDirectory && job.state === 'Completed'));
  assert.equal(queue.items.find(job => job.requestId === requestId).state, 'AwaitingDecision', 'Browser continued the blocked fixture without consent');
  assert.equal(writes.length, 1, 'Expected one confirmed intent; no automatic deletion/stop/extra confirmation');
  assert.deepEqual(errors, []);
  await writeFile(resolve(output, 'permanent-browser-result.json'), JSON.stringify({ passed: true, errors, writes, geometry }, null, 2));
  console.log('PASS visible Chrome permanent removal: single action/confirmation, no archive options, compact historical failure, on-demand problems, delayed diagnostics/queue recovery, wide/narrow/125%; own fixture only.');
} catch (error) {
  await writeFile(resolve(output, 'permanent-browser-blocked.json'), JSON.stringify({ passed: false, error: error.message, errors, writes, geometry }, null, 2));
  throw error;
} finally { releaseUsers(); await chrome.close(); }
