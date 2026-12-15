import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]), candidate = process.argv[3] && process.argv[3] !== '--baseline' ? resolve(process.argv[3]) : null;
const baseline = process.argv.includes('--baseline');
await mkdir(output, { recursive: false });
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', projectId = process.env.COMPACT_PROJECT ?? '37db93da-0111-4b8f-ba22-db7b003d91bb';
const result = { baseline, candidate, checks: [], layouts: [], writes: [], errors: [] };
let owned, page;
try {
  const session = join(output, 'session.json');
  await promisify(execFile)('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', resolve('tests/WorktreeCatalogSmoke/read-session-lock-state.ps1'), '-OutputPath', session], { timeout: 15000 });
  assert.equal(JSON.parse(await readFile(session, 'utf8')).lockState, 'Unlocked', 'Unlock Windows before a visible UI check.');
  const module = process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs');
  const { chromium } = await import(pathToFileURL(module));
  owned = await launchChrome(chromium, output);
  const context = await owned.browser.newContext({ viewport: null });
  page = await context.newPage(); page.setDefaultTimeout(30000);
  const pendingFonts = new Map();
  page.on('request', request => { if (request.resourceType() === 'font') pendingFonts.set(request, { path: new URL(request.url()).pathname, startedAt: new Date().toISOString() }); });
  page.on('response', response => { const font = pendingFonts.get(response.request()); if (font) font.status = response.status(); });
  page.on('requestfinished', request => { const font = pendingFonts.get(request); if (font) { font.finishedAt = new Date().toISOString(); result.fonts ??= []; result.fonts.push(font); pendingFonts.delete(request); } });
  result.pendingFonts = pendingFonts;
  page.on('pageerror', error => result.errors.push(error.message));
  let queueOverride = null;
  // Keep static fonts out of CDP Fetch interception. A blanket **/* route stalls
  // this Chrome's font load; narrow API routes preserve the no-writes guard.
  const origin = new URL(base).origin.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  await context.route(new RegExp(`^(?!${origin}(?:/|$))https?://`), route => route.abort());
  await context.route(new URL('/api/**', base).href, async route => {
    const request = route.request(), url = new URL(request.url());
    if (['http:', 'https:'].includes(url.protocol) && url.origin !== new URL(base).origin) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { result.writes.push(url.pathname); return route.abort(); }
    if (candidate && url.pathname === '/api/plugins/git-worktrees/assets/ui/main.js') return route.fulfill({ contentType: 'text/javascript', body: await readFile(join(candidate, 'ui/main.js')) });
    if (queueOverride && url.pathname.endsWith('/removal-queue')) return route.fulfill({ json: { items: queueOverride } });
    return route.continue();
  });
  await page.goto(`${base}/projects/${projectId}`);
  const catalog = page.locator('tg-worktree-catalog'), cards = catalog.locator('.worktree-card');
  await cards.first().waitFor(); await page.evaluate(() => document.fonts.ready);
  const inventory = await catalog.evaluate(element => element.inventory);
  const queue = await page.request.get(`${base}/api/plugins/git-worktrees/projects/${projectId}/removal-queue`); assert(queue.ok());
  const initialQueue = (await queue.json()).items;
  const active = ['Waiting', 'Running', 'AwaitingDecision', 'AwaitingDelivery', 'Unknown', 'Deferred'];
  const tree = inventory.worktrees.find(tree => !tree.isMainWorktree && tree.exists && !tree.locked && !initialQueue.some(job => job.directory === tree.path && active.includes(job.state)));
  assert(tree, 'Need an existing idle additional worktree; never create one in live data.');
  result.directory = tree.path;
  const index = await cards.evaluateAll((elements, path) => elements.findIndex(element => element.dataset.tree === path), tree.path);
  const row = cards.nth(index), widget = row.locator('tg-worktree-remove'), trigger = widget.locator('.removal-trigger');
  await trigger.waitFor();
  async function inspect(name, idle = true) {
    const layout = await row.evaluate(card => {
      const walk = root => [...root.querySelectorAll('*')].flatMap(node => [node, ...(node.shadowRoot ? walk(node.shadowRoot) : [])]);
      const nodes = walk(card), remove = nodes.find(node => node.matches('.removal-trigger')), open = card.querySelector('.open-action'), info = card.querySelector('.information-action'), heading = card.querySelector('.branch-value'), tags = card.querySelector('.row-tags');
      const box = node => { const r = node.getBoundingClientRect(); return { left: r.left, right: r.right, top: r.top, bottom: r.bottom, width: r.width, height: r.height, center: r.top + r.height / 2 }; };
      const style = node => { const s = getComputedStyle(node); return { font: s.fontSize, color: s.color, background: s.backgroundColor, radius: s.borderRadius, border: s.borderColor }; };
      const controls = nodes.filter(node => node.matches('button,a.button') && node.getClientRects().length && getComputedStyle(node).visibility !== 'hidden');
      return { viewport: innerWidth, rootSize: parseFloat(getComputedStyle(document.documentElement).fontSize), row: box(card), heading: box(heading), tags: box(tags), remove: { ...box(remove), ...style(remove), iconSize: getComputedStyle(remove.querySelector('.material-symbols-rounded')).fontSize }, open: box(open), info: { ...box(info), ...style(info) },
        overflow: document.documentElement.scrollWidth > innerWidth + 2, controls: controls.map(node => ({ text: node.textContent.trim(), size: parseFloat(getComputedStyle(node).fontSize), clipped: node.scrollWidth > node.clientWidth + 2 })) };
    });
    result.layouts.push({ name, ...layout });
    await writeFile(join(output, 'progress.json'), JSON.stringify(result, null, 2));
    if (!baseline) {
      assert(!layout.overflow && layout.controls.every(control => control.size >= layout.rootSize * .875 && !control.clipped), JSON.stringify(layout));
      assert(Math.abs(layout.remove.height - layout.info.height) < 2, 'Row action heights must match');
      assert.equal(layout.remove.iconSize, '18px');
      if (idle && layout.row.width > layout.rootSize * 38) assert(Math.abs(layout.remove.center - layout.open.center) < 2, 'Idle removal belongs on the same action row');
      const inline = Math.abs(layout.tags.center - layout.heading.center) < 2;
      if (inline) assert(layout.tags.left - layout.heading.right <= 10 && layout.tags.left >= layout.heading.right - 1, 'Metadata must sit next to the branch, not in a distant grid column');
      else assert(Math.abs(layout.tags.left - layout.heading.left) < 2 && layout.tags.top - layout.heading.bottom <= 4, 'Wrapped metadata must stay directly below the branch');
    }
    await page.screenshot({ path: join(output, name + '.png'), timeout: 10000 });
  }
  await inspect('removal-button-wide');
  if (!baseline) {
    await trigger.focus(); await page.keyboard.press('Enter');
    const modal = widget.getByRole('dialog', { name: 'Удаление worktree', exact: true }); await modal.waitFor();
    await modal.getByText(tree.path, { exact: true }).waitFor();
    await modal.getByRole('button', { name: 'Закрыть', exact: true }).click();
    assert(await trigger.evaluate(node => node.getRootNode().activeElement === node), 'Closing returns focus to the source action');
    result.checks.push('keyboard opens the same addressed confirmation dialog; close restores focus; no removal submitted');
    queueOverride = [{ requestId: crypto.randomUUID(), directory: tree.path, branch: tree.branch, state: 'AwaitingDelivery', message: 'Проверочный адресный запрос.', archive: { decisionKind: 'incomplete', archives: [], deliveryError: 'Проверочная недоступность AInbox', deletionStarted: false } }];
    await row.getByRole('region', { name: 'Решение об удалении worktree' }).waitFor();
    await inspect('removal-button-decision-wide', false);
    queueOverride = initialQueue; await row.getByRole('region', { name: 'Решение об удалении worktree' }).waitFor({ state: 'hidden' });
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
    await page.waitForFunction(() => innerWidth < 650); await inspect('removal-button-narrow');
    await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await inspect('removal-button-narrow-125');
    await page.evaluate(() => document.documentElement.style.fontSize = '');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await page.waitForFunction(() => innerWidth > 650); await inspect('removal-button-final');
  }
  assert.deepEqual(result.errors, []); assert.deepEqual(result.writes, []);
   delete result.pendingFonts;
   await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, ...result }, null, 2));
} catch (error) {
  result.pendingFonts = [...(result.pendingFonts?.values() ?? [])];
  // Diagnostics only: retain FAILED even if a partially loaded page can be seen.
  // This is not a switch to another waitUntil/browser mode or a visual PASS.
  if (page) {
    let timer;
    try { result.failureState = await Promise.race([page.evaluate(() => ({ url: location.href, readyState: document.readyState, catalog: !!document.querySelector('tg-worktree-catalog'), cards: document.querySelector('tg-worktree-catalog')?.shadowRoot?.querySelectorAll('.worktree-card').length ?? 0 })), new Promise((_, reject) => { timer = setTimeout(() => reject(new Error('Failure-state inspection timeout')), 3000); })]); }
    catch (failure) { result.failureStateError = failure.message; } finally { clearTimeout(timer); }
    try { await page.screenshot({ path: join(output, 'failure-ui.png'), timeout: 10000 }); result.failureScreenshot = 'failure-ui.png'; }
    catch (failure) { result.failureScreenshotError = failure.message; }
  }
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, error: error.stack, ...result }, null, 2)); throw error;
} finally { if (owned) await owned.close(); }
