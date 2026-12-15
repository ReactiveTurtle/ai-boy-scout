import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const project = process.env.COMPACT_PROJECT ?? '37db93da-0111-4b8f-ba22-db7b003d91bb';
const candidate = process.env.COMPACT_PACKAGE;
const fixture = process.argv.includes('--extensions');
const output = resolve(process.env.COMPACT_OUTPUT ?? `artifacts/worktree-compact/one-line-${Date.now()}`);
await mkdir(output, { recursive: true });
const module = process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs');
const { chromium } = await import(pathToFileURL(module));
const result = { candidate, fixtureExtensions: fixture, writes: [], errors: [], checks: [], layouts: [] };
let page, context, owned;
try {
  if (process.platform === 'win32') {
    const statePath = join(output, 'session-before.json');
    await promisify(execFile)('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', resolve('tests/WorktreeCatalogSmoke/read-session-lock-state.ps1'), '-OutputPath', statePath], { timeout: 15000, windowsHide: true });
    result.sessionBefore = JSON.parse(await readFile(statePath, 'utf8'));
    if (result.sessionBefore.lockState !== 'Unlocked') throw new Error('Видимая проверка заблокирована: разблокируйте Windows. Chrome не запущен, UI не проверен.');
  }
  owned = await launchChrome(chromium, output);
  context = await owned.browser.newContext({ viewport: null, permissions: ['clipboard-read', 'clipboard-write'] });
  page = await context.newPage(); page.setDefaultTimeout(30000);
  page.on('pageerror', error => result.errors.push(error.message));
  const slots = ['repository.row-tags', 'repository.row-details', 'repository.row-menu'];
  let disabled = false, queueFailure = false, queueFixture = null;
  const declaration = slot => ({ slot, element: 'fixture-' + slot.split('.').at(-1), order: 10, entry: '/api/plugins/compact-fixture/assets/main.js' });
  await context.route('**/*', async route => {
    const request = route.request(), url = new URL(request.url());
    if (['http:', 'https:'].includes(url.protocol) && url.origin !== new URL(base).origin) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { result.writes.push(url.pathname); return route.abort(); }
    if (candidate && url.pathname === '/api/plugins/git-worktrees/assets/ui/main.js') return route.fulfill({ contentType: 'text/javascript', body: await readFile(join(candidate, 'ui/main.js')) });
    if (url.pathname.endsWith('/removal-queue') && queueFailure) return route.fulfill({ status: 503, json: { error: 'Проверочная ошибка очереди' } });
    if (url.pathname.endsWith('/removal-queue') && queueFixture) return route.fulfill({ json: { items: queueFixture } });
    if (fixture && url.pathname === '/api/plugin-catalog') {
      const response = await route.fetch(), catalog = await response.json();
      for (const id of slots) if (!catalog.slots.some(s => s.id === id)) catalog.slots.push({ id, context: 'worktree', contextFields: ['projectId', 'directory', 'active', 'epoch'] });
      catalog.plugins.push({ id: 'compact-fixture', name: 'Проверочное расширение', available: !disabled, contributionSlots: slots, reason: disabled ? 'Расширение отключено для проверки' : null });
      return route.fulfill({ json: catalog });
    }
    if (fixture && url.pathname === '/api/plugin-catalog/compact-fixture') return route.fulfill({ json: { id: 'compact-fixture', available: !disabled, contributions: slots.map(declaration) } });
    if (fixture && url.pathname === '/api/plugins/compact-fixture/assets/main.js') return route.fulfill({ contentType: 'text/javascript', body: `
      for (const [name,text] of [['row-tags','CI: проверено'],['row-details','Информация расширения'],['row-menu','Действие расширения']]) {
        if(customElements.get('fixture-'+name))continue;
        customElements.define('fixture-'+name,class extends HTMLElement {
          set context(value){this.currentContext=value;this.render();}get context(){return this.currentContext;}
          connectedCallback(){this.render();}render(){if(!this.currentContext)return;this.textContent=text;this.style.cssText='display:inline-flex;white-space:nowrap;color:#345b9b;background:#eaf0ff;border-radius:6px;padding:2px 8px;font-size:.875rem';}
        });
      }` });
    return route.continue();
  });
  await page.goto(`${base}/projects/${project}`);
  const list = page.locator('tg-worktree-catalog'), cards = list.locator('.worktree-card');
  await cards.first().waitFor(); await page.evaluate(() => document.fonts.ready);
  const inventory = await list.evaluate(element => element.inventory);
  const tree = inventory.worktrees.find(t => !t.isMainWorktree && t.exists); assert(tree);
  // Exact data-tree address is independent of truncation and duplicate branch names.
  const exactRow = list.locator('.worktree-card').filter({ has: page.locator('h3') });
  const index = await cards.evaluateAll((elements, path) => elements.findIndex(e => e.dataset.tree === path), tree.path);
  const addressed = exactRow.nth(index);
  const info = addressed.getByRole('button', { name: 'Информация о worktree ' + (tree.branch ?? 'Detached HEAD'), exact: true });
  const menu = addressed.getByRole('button', { name: 'Дополнительные действия worktree ' + (tree.branch ?? 'Detached HEAD'), exact: true });
  async function inspect(name) {
    const value = await list.evaluate(element => {
      const root = element.shadowRoot, visible = n => !!n.getClientRects().length && getComputedStyle(n).visibility !== 'hidden';
      const walk = root => [...root.querySelectorAll('*')].flatMap(n => [n, ...(n.shadowRoot ? walk(n.shadowRoot) : [])]);
      const nodes = walk(root), rootSize = parseFloat(getComputedStyle(document.documentElement).fontSize);
      return { width: innerWidth, rootSize, overflow: document.documentElement.scrollWidth > innerWidth + 2,
        rows: [...root.querySelectorAll('.worktree-card')].map(card => { const r = card.getBoundingClientRect(), tags = card.querySelector('.row-tags'), action = card.querySelector('.open-action'), information = card.querySelector('.information-action'), heading = card.querySelector('h3'); const a = action.getBoundingClientRect(), i = information.getBoundingClientRect(), h = heading.getBoundingClientRect(); return { path: card.dataset.tree, width: r.width, height: r.height, tagsHeight: tags.getBoundingClientRect().height, wrap: getComputedStyle(tags).flexWrap, openWeight: getComputedStyle(action).fontWeight, detailsWeight: getComputedStyle(information).fontWeight, actionHeight: a.height, infoHeight: i.height, titleCenter: h.top + h.height / 2, actionCenter: a.top + a.height / 2 }; }),
        controls: nodes.filter(n => n.matches('button,a.button') && visible(n)).map(n => ({ text: n.getAttribute('aria-label') ?? n.textContent, font: parseFloat(getComputedStyle(n).fontSize), clipped: n.scrollWidth > n.clientWidth + 3 })),
        popovers: [...root.querySelectorAll(':popover-open')].map(n => { const r = n.getBoundingClientRect(); return { inside: r.left >= 0 && r.top >= 0 && r.right <= innerWidth + 1 && r.bottom <= innerHeight + 1 }; }) };
    });
    assert(!value.overflow, name + ': page overflow');
    assert(value.rows.every(r => r.wrap === 'nowrap'), name + ': one tag line');
    assert(value.rows.every(r => Number(r.openWeight) >= 600), name + ': main action retains a clear hierarchy');
    assert(value.rows.every(r => Math.abs(r.actionHeight-r.infoHeight) < 2), name + ': row control heights align');
    assert(value.rows.filter(r => r.width > value.rootSize * 70).every(r => Math.abs(r.titleCenter-r.actionCenter) < 2), name + ': heading/actions share the same centerline');
    assert(value.controls.every(n => n.font >= value.rootSize * .875 && !n.clipped), JSON.stringify(value.controls.filter(n => n.clipped || n.font < value.rootSize * .875)));
    assert(value.popovers.every(p => p.inside), name + ': menu fits window');
    result.layouts.push({ name, ...value }); await page.screenshot({ path: join(output, name + '.png'), timeout: 10000 });
  }
  await inspect('compact-wide');
  assert.equal(await addressed.locator('.row-information').isVisible(), false);
  await info.focus(); await page.keyboard.press('Enter');
  await addressed.locator('.tree-path').waitFor(); assert((await addressed.locator('.tree-path').innerText()).includes(tree.path));
  if (fixture) {
    await addressed.locator('fixture-row-details').waitFor(); await addressed.locator('fixture-row-tags').waitFor();
    const binding = await addressed.locator('fixture-row-details').evaluate(e => e.context);
    assert.equal(binding.directory, tree.path); assert.equal(binding.projectId, project); assert.equal(binding.tree.path, tree.path);
  }
  await inspect('information-wide');
  await info.click(); assert.equal(await addressed.locator('fixture-row-details').count(), 0);
  await menu.focus(); await page.keyboard.press('Enter');
  await addressed.locator('.row-menu:popover-open').waitFor();
  await addressed.getByRole('button', { name: 'Копировать путь', exact: true }).click();
  await page.waitForFunction(async path => await navigator.clipboard.readText() === path, tree.path);
  if (fixture) await addressed.locator('fixture-row-menu').waitFor();
  await inspect('menu-wide'); await page.keyboard.press('Escape');
  assert(await menu.evaluate(n => n.getRootNode().activeElement === n));
  assert.equal(await addressed.locator('.row-menu:popover-open').count(), 0);
  result.checks.push('information disclosure + exact worktree context + dispose on collapse', 'native popover + clipboard + Escape/focus');
  queueFailure = true; await list.locator('.queue-read-error').waitFor();
  assert(await addressed.getByRole('link', { name: 'Открыть worktree ' + tree.branch, exact: true }).isVisible());
  await inspect('queue-error-visible'); queueFailure = false;
  await list.locator('.queue-read-error').waitFor({ state: 'detached' });
  const inventoryBefore = await list.evaluate(e => e.inventory);
  if (fixture) {
    // Controlled data only, no Git or AInbox writes. Keep errors/decisions outside hidden details.
    queueFixture = [{ requestId: crypto.randomUUID(), directory: tree.path, branch: tree.branch, state: 'AwaitingDelivery', message: 'Нужно решение об удалении.', archive: { decisionKind: 'incomplete', archives: [], deliveryError: 'Проверочный сбой AInbox', deletionStarted: false } }];
    await addressed.getByRole('region', { name: 'Решение об удалении worktree' }).waitFor();
    assert.equal(await info.getAttribute('aria-expanded'), 'false');
    await inspect('decision-visible-without-disclosure'); queueFixture = null;
    await addressed.getByRole('region', { name: 'Решение об удалении worktree' }).waitFor({ state: 'hidden' });
    disabled = true;
    await addressed.locator('tg-contribution-slot[slot-name="repository.row-tags"]').evaluate(e => e.controller.refresh());
    await addressed.locator('fixture-row-tags').waitFor({ state: 'detached' });
    await addressed.getByRole('alert').filter({ hasText: 'Расширение отключено' }).waitFor();
    disabled = false;
    await addressed.locator('tg-contribution-slot[slot-name="repository.row-tags"]').evaluate(e => e.controller.refresh());
    await addressed.locator('fixture-row-tags').waitFor();
    result.checks.push('dynamic tags/menu/details; disable/re-enable; decision remains visible');
    await list.evaluate(element => {
      clearInterval(element.poll); element.poll = null;
      const copy = structuredClone(element.inventory), tree = copy.worktrees[0];
      tree.branch = 'feature/очень-длинное-название-ветки-для-проверки-компактной-строки-без-потери-доступа-к-подробностям';
      tree.summary = { ...tree.summary, state: 'Ready', accessible: true, isDirty: true, hasConflicts: true, changedFileCount: 123, ahead: 45, behind: 67, upstreamState: 'Missing' };
      element.inventory = copy;
    });
    await inspect('controlled-long-tags-wide');
  }
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await inspect('wide-125');
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 544, height: 1000 } });
  await page.waitForFunction(() => innerWidth < 650); await inspect('compact-narrow');
  await info.click(); await inspect('information-narrow'); await info.click();
  await menu.click(); await inspect('menu-narrow'); await page.keyboard.press('Escape');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await inspect('narrow-125');
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 1000);
  if (fixture) await list.evaluate((element, inventory) => { element.inventory = inventory; element.startPoll(); }, inventoryBefore);
  assert.deepEqual((await list.evaluate(e => e.inventory)).worktrees.map(t => t.path), inventoryBefore.worktrees.map(t => t.path));
  await inspect('final-current'); assert.deepEqual(result.errors, []); assert.deepEqual(result.writes, []); result.passed = true;
} catch (error) {
  result.failure = error.stack;
  if (page) await page.screenshot({ path: join(output, 'failure.png'), timeout: 10000 }).catch(error => result.captureError = error.message);
  throw error;
} finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await owned?.close(); }
console.log(JSON.stringify({ passed: result.passed, output, checks: result.checks }));
