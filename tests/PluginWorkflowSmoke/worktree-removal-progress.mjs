import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/worktree-status-progress'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const projectId = '00000000-0000-4000-8000-00000000c8f3';
const project = { id: projectId, name: 'Проверка индикации worktree', fullPath: 'C:/ui-fixture/repository' };
const now = new Date().toISOString();
const tree = (branch, main, upstreamState) => ({ path: `C:/ui-fixture/${branch}`, branch, isMainWorktree: main, exists: true, locked: false, prunable: false, head: 'a'.repeat(40), summary: {
  state: 'Ready', accessible: true, isDirty: false, changedFileCount: 0, hasConflicts: false, upstreamState, upstream: upstreamState === 'Missing' ? 'origin/feature' : null,
  ahead: null, behind: null, lastCommitAt: now, observedAt: now,
} });
const main = tree('main', true, 'None'), feature = tree('feature', false, 'Missing');
let removed = false, pendingRoute = null, mutations = 0, accept = false;
const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(20000);
const errors = [], checks = [];
page.on('pageerror', error => errors.push(error.message));
page.on('dialog', async dialog => { assert.equal(dialog.type(), 'confirm'); await (accept ? dialog.accept() : dialog.dismiss()); });
await context.route('**/*', async route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  const json = (value, status = 200) => route.fulfill({ status, json: value });
  if (url.pathname === '/api/projects') return json([project]);
  if (url.pathname === `/api/plugins/git-worktrees/projects/${projectId}/branches`) return json([{ name: 'main', reference: 'refs/heads/main', commit: main.head, local: true }]);
  if (url.pathname === `/api/projects/${projectId}/git/worktrees`) return json({ repositoryPath: project.fullPath, observedAt: now, canOpenFolder: true, worktrees: removed ? [main] : [main, feature] });
  if (url.pathname === `/api/plugins/git-worktrees/projects/${projectId}/remove`) {
    assert.equal(request.method(), 'POST'); mutations++; pendingRoute = route; return;
  }
  // All other mutations are blocked; no native worktree is created or removed.
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) throw new Error('Unexpected mutation: ' + url.pathname);
  return route.continue();
});
const card = page.locator('.worktree-card').filter({ has: page.getByRole('heading', { name: 'feature', exact: true }) });
const widget = card.locator('tg-worktree-remove');
const progress = card.locator('.removal-progress');
async function openMenu() { if (!await card.locator('.row-menu').evaluate(node => node.matches(':popover-open'))) await card.locator('.row-menu-trigger').click(); }
async function beginRemoval() {
  await openMenu(); await widget.getByRole('button', { name: 'Удалить worktree', exact: true }).click();
  await progress.waitFor(); assert(pendingRoute, 'The request is held until the UI is verified');
  assert.equal(await card.getAttribute('aria-busy'), 'true');
  assert.equal(await widget.getByRole('button', { name: 'Удаляем worktree…', exact: true }).isDisabled(), true);
  assert.equal(await card.getByRole('button', { name: 'Открыть', exact: true }).isDisabled(), true);
  assert.equal(await card.getByRole('button', { name: 'Открыть worktree', exact: true }).isDisabled(), true);
  assert.equal(await card.getByRole('button', { name: 'Открыть папку в проводнике', exact: true }).isDisabled(), true);
}
async function geometry(name) {
  await progress.scrollIntoViewIfNeeded();
  const result = await progress.evaluate(node => ({ color: getComputedStyle(node).color, fontSize: getComputedStyle(node).fontSize,
    clipped: node.scrollWidth > node.clientWidth + 1 || node.scrollHeight > node.clientHeight + 1,
    overflow: document.documentElement.scrollWidth > innerWidth + 1, animation: getComputedStyle(node.querySelector('app-icon')).animationName }));
  assert.equal(result.clipped, false); assert.equal(result.overflow, false); assert.equal(result.fontSize, '14px');
  await page.screenshot({ path: join(output, name + '.png'), fullPage: true }); checks.push({ name, ...result });
}
async function finish(status, body) { const route = pendingRoute; pendingRoute = null; await route.fulfill({ status, json: body }); }
try {
  await page.goto(`${base}/projects/${projectId}`); await widget.waitFor({ state: 'attached' });
  const badge = card.getByText('Upstream недоступен', { exact: true }); await badge.waitFor();
  assert.equal(await badge.evaluate(node => getComputedStyle(node).color), 'rgb(172, 55, 53)');
  assert.equal(await page.getByText('Нет upstream', { exact: true }).evaluate(node => node.classList.contains('tone-neutral')), true);
  await openMenu(); await widget.getByRole('button', { name: 'Удалить worktree', exact: true }).click();
  assert.equal(mutations, 0); assert.equal(await progress.count(), 0); checks.push({ name: 'cancel', noRequest: true });
  accept = true; await beginRemoval();
  await page.getByRole('heading', { name: project.name, exact: true }).click();
  assert.equal(await card.locator('.row-menu').evaluate(node => node.matches(':popover-open')), false); assert(await progress.isVisible());
  await geometry('pending-wide-menu-closed');
  await page.emulateMedia({ reducedMotion: 'reduce' });
  assert.equal(await progress.locator('app-icon').evaluate(node => getComputedStyle(node).animationName), 'none');
  await page.emulateMedia({ reducedMotion: 'no-preference' });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await geometry('pending-narrow-menu-closed');
  await finish(409, { message: 'Удаление отклонено: worktree содержит изменения.' });
  await progress.waitFor({ state: 'detached' }); assert.equal(await card.getAttribute('aria-busy'), 'false');
  await openMenu(); await widget.getByRole('alert').filter({ hasText: 'Удаление отклонено' }).waitFor();
  assert.equal(await widget.getByRole('button', { name: 'Удалить worktree', exact: true }).isEnabled(), true);
  checks.push({ name: 'failure', rowRetained: true, progressCleared: true, errorVisible: true });
  await beginRemoval(); const original = pendingRoute.request().postDataJSON();
  await finish(503, { message: 'Ответ временно недоступен' });
  await progress.waitFor({ state: 'detached' });
  await widget.getByRole('button', { name: 'Проверить исходный запрос', exact: true }).click();
  await progress.waitFor(); assert(pendingRoute); assert.deepEqual(pendingRoute.request().postDataJSON(), original);
  checks.push({ name: 'retry', originalRequestId: true, progressVisible: true });
  removed = true; await finish(200, { requestId: original.requestId, state: 'Completed', result: { removed: true } });
  await card.waitFor({ state: 'detached' }); assert.equal(await page.locator('.removal-progress').count(), 0);
  checks.push({ name: 'success', removedAfterReceiptAndRefresh: true });
  assert.equal(mutations, 3); assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, checks, errors, mockedMutationRequests: mutations, nativeGitWrites: 0 }, null, 2));
  console.log('PASS visible Chrome: red upstream, delayed removal wide/narrow, closed menu, cancel, failure, retry with original ID, success; no native Git writes. ' + output);
} catch (error) {
  await page.screenshot({ path: join(output, 'failure.png'), fullPage: true });
  await writeFile(join(output, 'failure.json'), JSON.stringify({ message: error.message, errors, checks }, null, 2)); throw error;
} finally { if (pendingRoute) await pendingRoute.abort(); await browser.close(); }
