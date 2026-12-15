import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]), candidate = resolve(process.argv[3]);
await mkdir(output, { recursive: false });
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', projectId = process.env.COMPACT_PROJECT ?? '37db93da-0111-4b8f-ba22-db7b003d91bb';
const result = { candidate, readOnly: true, controlledQueue: true, checks: [], layouts: [], screenshots: [], captureFailures: [], writes: [], errors: [] };
let owned, page, jobs = null, captureStopped = false;
try {
  const sessionFile = join(output, 'session.json');
  await promisify(execFile)('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', resolve('tests/WorktreeCatalogSmoke/read-session-lock-state.ps1'), '-OutputPath', sessionFile], { timeout: 15000 });
  assert.equal(JSON.parse(await readFile(sessionFile, 'utf8')).lockState, 'Unlocked');
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
  owned = await launchChrome(chromium, output);
  const context = await owned.browser.newContext({ viewport: null }); page = await context.newPage(); page.setDefaultTimeout(30000);
  page.on('pageerror', error => result.errors.push(error.message));
  const origin = new URL(base).origin.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  await context.route(new RegExp(`^(?!${origin}(?:/|$))https?://`), route => route.abort());
  await context.route(new URL('/api/**', base).href, async route => {
    const request = route.request(), url = new URL(request.url());
    if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { result.writes.push(url.pathname); return route.abort(); }
    if (url.pathname === '/api/plugins/git-worktrees/assets/ui/main.js') return route.fulfill({ contentType: 'text/javascript', body: await readFile(join(candidate, 'ui/main.js')) });
    if (jobs && url.pathname === `/api/plugins/git-worktrees/projects/${projectId}/removal-queue`) return route.fulfill({ json: { items: jobs } });
    return route.continue();
  });
  await page.goto(`${base}/projects/${projectId}`, { timeout: 30000 });
  const catalog = page.locator('tg-worktree-catalog'), cards = catalog.locator('.worktree-card');
  await cards.first().waitFor(); await page.evaluate(() => document.fonts.ready);
  const inventory = await catalog.evaluate(element => element.inventory);
  const response = await page.request.get(`${base}/api/plugins/git-worktrees/projects/${projectId}/removal-queue`); assert(response.ok());
  const initial = (await response.json()).items, active = ['Waiting', 'Running', 'AwaitingDecision', 'AwaitingDelivery', 'Unknown', 'Deferred'];
  const tree = inventory.worktrees.filter(tree => !tree.isMainWorktree && tree.exists && !tree.locked && !initial.some(job => job.directory === tree.path && active.includes(job.state))).sort((a, b) => (b.branch?.length ?? 0) - (a.branch?.length ?? 0))[0];
  assert(tree, 'Need one existing idle extra worktree; never create/delete live data');
  result.directory = tree.path;
  const index = await cards.evaluateAll((elements, path) => elements.findIndex(element => element.dataset.tree === path), tree.path);
  const row = cards.nth(index), widget = row.locator('tg-worktree-remove');
  const fixture = { requestId: crypto.randomUUID(), directory: tree.path, branch: tree.branch, permanent: true, state: 'AwaitingDecision', message: 'Удалено частично.\nПапка использовалась: being used by another process', archive: { inboxId: 7, decisionId: crypto.randomUUID(), decisionKind: 'partial', deletionStarted: true, archives: [] } };
  async function setJob(job) { jobs = [...initial, job]; }
  async function inspect(name) {
    await row.scrollIntoViewIfNeeded();
    const layout = await row.evaluate(card => {
      const walk = root => [...root.querySelectorAll('*')].flatMap(node => [node, ...(node.shadowRoot ? walk(node.shadowRoot) : [])]);
      const nodes = walk(card), controls = nodes.filter(node => node.matches('button,a.button') && node.getClientRects().length && getComputedStyle(node).visibility !== 'hidden');
      const box = node => { const r = node.getBoundingClientRect(); return { x: r.x, y: r.y, width: r.width, height: r.height, right: r.right, bottom: r.bottom }; };
      const heading = card.querySelector('.branch-value'), tags = card.querySelector('.row-tags'), retry = nodes.find(node => node.matches('button.decision-retry'));
      return { viewport: innerWidth, rootSize: parseFloat(getComputedStyle(document.documentElement).fontSize), row: box(card), heading: box(heading), tags: box(tags), retry: retry && box(retry), overflow: document.documentElement.scrollWidth > innerWidth + 2,
        buttons: controls.map(node => ({ text: node.textContent.trim(), size: parseFloat(getComputedStyle(node).fontSize), clipped: node.scrollWidth > node.clientWidth + 2 })) };
    });
    result.layouts.push({ name, ...layout });
    assert(!layout.overflow && layout.buttons.every(button => button.size >= layout.rootSize * .875 && !button.clipped), JSON.stringify(layout));
    if (layout.retry) assert(layout.retry.height >= 44 && layout.retry.right <= layout.row.right + 1);
    const inline = Math.abs(layout.heading.y - layout.tags.y) < 3;
    assert(inline ? layout.tags.x - layout.heading.right <= 10 : Math.abs(layout.tags.x - layout.heading.x) < 3 && layout.tags.y - layout.heading.bottom <= 4, 'Metadata stays next to/below branch');
    if (!captureStopped) {
      try { await page.screenshot({ path: join(output, name + '.png'), timeout: 10000 }); result.screenshots.push(name + '.png'); }
      catch (error) { result.captureFailures.push({ name, error: error.message }); captureStopped = true; }
    }
    await writeFile(join(output, 'progress.json'), JSON.stringify(result, null, 2));
  }
  await setJob(fixture);
  const decision = widget.getByRole('region', { name: 'Решение об удалении worktree', exact: true });
  await decision.getByRole('button', { name: 'Повторить удаление', exact: true }).waitFor();
  assert.equal(await decision.getByRole('button').count(), 2, 'Only retry + technical details for ordinary failure');
  await decision.getByText('В прошлый раз папку использовала другая программа.', { exact: false }).waitFor();
  await inspect('stopped-removal-wide');
  const retry = decision.getByRole('button', { name: 'Повторить удаление', exact: true });
  await retry.focus();
  const dismissed = page.waitForEvent('dialog').then(async dialog => { assert.equal(dialog.type(), 'confirm'); assert(dialog.message().includes('без архива')); await dialog.dismiss(); });
  await page.keyboard.press('Enter'); await dismissed;
  result.checks.push('Keyboard retry explains permanent loss; dismissing confirmation sends no mutation');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
  await page.waitForFunction(() => innerWidth < 650); await inspect('stopped-removal-narrow');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await inspect('stopped-removal-narrow-125');
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 650);
  await setJob({ ...fixture, permanent: false, archive: { ...fixture.archive, decisionKind: 'incomplete' }, message: 'Не все файлы удалось сохранить в архиве.' });
  await decision.getByRole('button', { name: 'Не разрешать потерю файлов', exact: true }).waitFor(); await inspect('stopped-removal-new-risk');
  await setJob({ ...fixture, state: 'AwaitingDelivery', archive: { ...fixture.archive, inboxId: null, deliveryError: 'Проверочная недоступность AInbox' } });
  await decision.getByRole('button', { name: 'Проверить состояние запроса', exact: true }).waitFor();
  assert(await decision.getByRole('button', { name: 'Повторить удаление', exact: true }).isDisabled()); await inspect('stopped-removal-delivery-error');
  await setJob({ ...fixture, state: 'Unknown', recovery: { state: 'AwaitingDecision', inboxId: 9, decisionId: crypto.randomUUID(), canContinue: true, message: 'Оставшиеся файлы проверены. Удалённые файлы не восстановятся.' } });
  await widget.getByRole('region', { name: 'Проверка прерванного удаления', exact: true }).waitFor(); await inspect('stopped-removal-unknown');
  await setJob(fixture); await decision.waitFor(); await inspect('stopped-removal-final');
  assert.deepEqual(result.errors, []); assert.deepEqual(result.writes, []);
  assert.deepEqual(result.captureFailures, [], 'Failed capture remains a failed visual verification; no repeat on the stalled renderer');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, ...result }, null, 2));
} catch (error) {
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, error: error.stack, ...result }, null, 2)); throw error;
} finally { if (owned) await owned.close(); }
