import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, directory, folder] = process.argv.slice(2), output = resolve(folder);
assert(resolve(directory).startsWith(output + sep), 'Only isolated worktree fixtures may be used');
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [], checks = []; page.on('pageerror', error => errors.push(error.message));
let mode = 'loading', release; const delayed = new Promise(resolve => release = resolve);
const job = (state, number) => ({ requestId: `00000000-0000-4000-8000-${String(number).padStart(12, '0')}`, state,
  directory: directory + '/длинное имя рабочей копии с русской подписью', branch: 'feature/очень-длинная-ветка-для-проверки-переносов', position: state === 'Waiting' ? 1 : null,
  message: state === 'Unknown' ? 'Исход не подтверждён; автоматический повтор не выполняется.' : null });
await context.route('**/*', async route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && request.method() !== 'GET') { writes.push({ method: request.method(), path: url.pathname }); return route.abort(); }
  if (url.pathname.endsWith('/removal-queue')) {
    if (mode === 'loading') await delayed;
    if (mode === 'error') return route.fulfill({ status: 503, json: { error: 'Тестовая недоступность очереди' } });
    return route.fulfill({ json: { items: mode === 'attention' ? [job('Failed', 1), job('Unknown', 2), job('Waiting', 3), job('Running', 4)] : [] } });
  }
  return route.continue();
});
const queue = page.locator('tg-worktree-removal-queue'), entry = queue.getByRole('button', { name: 'Очередь удаления', exact: true });
const panel = queue.getByRole('dialog', { name: 'Очередь удаления worktree', exact: true });
async function geometry(name, horizontal = false) {
  const result = await page.evaluate(() => {
    const buttons = ['tg-worktree-create', 'tg-worktree-removal-queue'].map(tag => document.querySelector(tag)?.shadowRoot.querySelector('button'));
    const rects = buttons.map(node => { const r = node.getBoundingClientRect(); return { x: r.x, y: r.y, right: r.right, bottom: r.bottom }; });
    const nodes = []; const walk = root => { for (const node of root.querySelectorAll('*')) { if (node.getClientRects().length) nodes.push(node); if (node.shadowRoot) walk(node.shadowRoot); } }; walk(document.querySelector('main'));
    return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1, rects,
      buttons: nodes.filter(node => node.matches('button')).map(node => getComputedStyle(node).fontSize),
      clipped: nodes.filter(node => node.matches('button') && node.scrollWidth > node.clientWidth + 3).map(node => node.textContent.trim()) };
  });
  assert.equal(result.overflow, false, name); assert.deepEqual(result.clipped, [], name); assert(result.buttons.every(size => parseFloat(size) >= 14));
  if (horizontal) { assert(result.rects[0].right <= result.rects[1].x + 1, 'Primary and secondary actions must be horizontal'); assert(Math.abs(result.rects[0].y - result.rects[1].y) < 5); }
  checks.push({ name, ...result }); await page.screenshot({ path: join(output, name + '.png') });
}
try {
  await page.goto(`${base}/projects/${projectId}`); await entry.waitFor();
  assert.equal(await page.locator('tg-gitlab-comments').count(), 0, 'MR must not be connected in project toolbar');
  const toolbar = page.locator('app-plugin-slot[slot="repository.toolbar"]');
  assert.equal(await toolbar.getByRole('button').count(), 2, 'Exactly create and queue entry');
  await queue.getByRole('status', { name: 'Загрузка очереди удаления', exact: true }).waitFor();
  assert.equal(await entry.locator('.badge').count(), 0, 'Loading must not show an unconfirmed zero');
  await geometry('catalog-toolbar-loading', true); mode = 'empty'; release();
  await page.waitForFunction(() => document.querySelector('tg-worktree-removal-queue')?.queueItems !== null);
  await entry.focus(); await page.keyboard.press('Enter'); await panel.getByText('Очередь пуста', { exact: true }).waitFor();
  await panel.getByRole('button', { name: 'Закрыть', exact: true }).click();
  mode = 'attention'; await queue.getByLabel('Требуют внимания: 2', { exact: true }).waitFor();
  await queue.getByRole('status', { name: 'Выполняется удаление worktree', exact: true }).waitFor();
  assert.equal(await toolbar.getByRole('button').count(), 2, 'Attention must not create a third entry');
  await geometry('catalog-toolbar-attention', true);
  await entry.click(); await panel.getByText('В очереди и работе: 2 · Требуют внимания: 2', { exact: true }).waitFor();
  await panel.getByText('Нужна проверка исхода', { exact: true }).waitFor();
  await geometry('catalog-queue-dialog-wide'); await page.keyboard.press('Escape'); await panel.waitFor({ state: 'hidden' });
  assert(await entry.evaluate(node => node === node.getRootNode().activeElement), 'Keyboard focus must return to queue entry');
  mode = 'error'; await entry.getByText('Нет данных', { exact: true }).waitFor(); await entry.click();
  await panel.getByRole('alert').filter({ hasText: 'Тестовая недоступность очереди' }).waitFor();
  assert(await panel.getByRole('button', { name: 'Убрать из очереди', exact: true }).isDisabled());
  await geometry('catalog-queue-error'); mode = 'empty'; await panel.getByRole('button', { name: 'Повторить', exact: true }).click();
  await panel.getByText('Очередь пуста', { exact: true }).waitFor(); await page.keyboard.press('Escape');
  mode = 'attention'; await queue.getByLabel('Требуют внимания: 2', { exact: true }).waitFor();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await geometry('catalog-toolbar-narrow'); await entry.click(); await geometry('catalog-queue-dialog-narrow'); await page.keyboard.press('Escape');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.goto(`${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory })}`);
  await page.getByRole('button', { name: 'GitLab review', exact: true }).click();
  const gitlab = page.locator('tg-gitlab-comments'); await gitlab.getByText('Собственный MR не подключён', { exact: true }).waitFor();
  assert.equal(await page.locator('app-plugin-slot[slot="worktree.toolbar"] tg-gitlab-comments').count(), 0, 'The plugin tab must not duplicate its toolbar entry');
  assert.equal(await gitlab.getByRole('dialog').count(), 0, 'GitLab content must be placed directly in its tab');
  await page.screenshot({ path: join(output, 'worktree-toolbar-gitlab.png') });
  assert.deepEqual(errors, []); assert.deepEqual(writes, [], 'Toolbar checks must not delete worktrees or write settings');
  await writeFile(join(output, 'catalog-toolbar-result.json'), JSON.stringify({ passed: true, checks, errors, writes, queueStates: ['loading', 'empty', 'attention', 'running', 'error', 'retry'], keyboard: true, worktreeEntry: true }, null, 2));
  console.log('PASS visible Chrome compact repository actions, all queue states, wide/narrow, keyboard, worktree-only GitLab. ' + output);
} catch (error) {
  await page.screenshot({ path: join(output, 'catalog-toolbar-failure.png') }); await writeFile(join(output, 'catalog-toolbar-failure.json'), JSON.stringify({ error: error.message, errors, writes, checks }, null, 2)); throw error;
} finally { release(); await browser.close(); }
