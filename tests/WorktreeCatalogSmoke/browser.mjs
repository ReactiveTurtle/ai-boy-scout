import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { execFileSync } from 'node:child_process';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const live = process.argv.includes('--live');
const base = live ? 'http://127.0.0.1:5207' : process.argv[2];
let projectId = live ? null : process.argv[3];
const output = live ? resolve('artifacts/worktree-catalog/installed') : resolve(process.argv[4]);
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null, permissions: ['clipboard-read', 'clipboard-write'] });
const page = await context.newPage(); page.setDefaultTimeout(20000);
const errors = [], writes = [], checks = [], native = [];
let gitRequests = 0, mode = 'native', pendingDetail, detailEntered;
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { const url = new URL(request.url()); if (url.pathname.includes('/git/worktrees')) gitRequests++;
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) writes.push(url.pathname); });
await context.route('**/*', async route => {
  const request = route.request(), url = new URL(request.url());
  if (['http:', 'https:'].includes(url.protocol) && !['localhost', '127.0.0.1', '[::1]'].includes(url.hostname)) return route.abort();
  if (url.pathname.startsWith('/api/') && request.method() === 'POST') {
    if (live) return route.abort();
    if (url.pathname.endsWith('/open-folder')) return route.fulfill({ status: 409, json: { message: 'Fixture: папка недоступна' } });
  }
  if (!live && url.pathname.endsWith('/git/worktrees') && url.searchParams.has('details')) {
    if (mode === 'hold') { detailEntered?.(); await new Promise(resolve => pendingDetail = resolve); }
    if (mode === 'fail') return route.fulfill({ status: 503, json: { message: 'Fixture: Git временно недоступен' } });
    if (['synthetic', 'main-only', 'empty', 'unknown'].includes(mode)) {
      const response = await route.fetch(), data = await response.json();
      if (mode === 'main-only') data.worktrees = data.worktrees.filter(row => row.isMainWorktree);
      else if (mode === 'empty') data.worktrees = [];
      else {
        const row = data.worktrees.find(row => row.branch?.startsWith('feature/TRAVELLINE'));
        row.summary = mode === 'synthetic' ? { ...row.summary, upstreamState: 'Ready', upstream: 'fixture-only/topic', ahead: 3, behind: 7 }
          : { ...row.summary, state: 'Unavailable', isDirty: null, changedFileCount: null, ahead: null, behind: null, upstreamState: 'Unknown', message: 'Fixture: проверка не завершилась' };
      }
      return route.fulfill({ response, json: data }); // UI presentation only, never native Git evidence.
    }
  }
  return route.continue();
});
const cards = page.locator('.worktree-card'), search = page.getByRole('searchbox', { name: 'Поиск worktree', exact: true });
const filter = page.getByRole('button', { name: /^Фильтры/ }), panel = page.locator('#repository-worktree-filters');
const refresh = page.getByRole('button', { name: 'Обновить', exact: true });
async function ready() { await page.waitForFunction(() => document.querySelector('section[aria-labelledby="worktrees-heading"]')?.getAttribute('aria-busy') === 'false', null, { timeout: 120000 }); }
async function reloadCatalog() {
  const detailed = page.waitForResponse(response => response.url().includes('/git/worktrees?details=true'), { timeout: 120000 });
  await refresh.click(); await (await detailed).finished(); await ready();
}
async function count(expected) { await page.waitForFunction(expected => document.querySelectorAll('.worktree-card').length === expected, expected); }
async function geometry(name, scale = 1) {
  // Native toggle is queued after showPopover; Playwright visibility alone does not
  // prove the ToggleEvent handler has repositioned a previously opened panel.
  await page.waitForFunction(() => [...document.querySelectorAll('.repository-popover:popover-open')].every(node => {
    const anchor = document.querySelector(`button[popovertarget="${CSS.escape(node.id)}"]`);
    if (!anchor || !node.style.left || !node.style.top) return false;
    const rect = node.getBoundingClientRect(), source = anchor.getBoundingClientRect();
    const left = Math.max(12, Math.min(source.right - node.offsetWidth, innerWidth - node.offsetWidth - 12));
    const top = Math.max(12, Math.min(source.bottom + 6 + node.offsetHeight <= innerHeight ? source.bottom + 6 : source.top - node.offsetHeight - 6, innerHeight - node.offsetHeight - 12));
    return Math.abs(rect.left - left) < 1 && Math.abs(rect.top - top) < 1 && rect.left >= 12 && rect.right <= innerWidth - 11 && rect.top >= 12 && rect.bottom <= innerHeight - 11;
  }));
  const result = await page.locator('app-repository-page').evaluate(root => {
    const visible = node => !!node.getClientRects().length;
    const controls = [...root.querySelectorAll('button,a,input,select,label')].filter(visible);
    return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      clipped: controls.filter(node => node.scrollWidth > node.clientWidth + 3 || node.scrollHeight > node.clientHeight + 3).map(node => ({ tag: node.tagName, text: node.textContent, width: node.clientWidth, scrollWidth: node.scrollWidth })),
      inputs: [...root.querySelectorAll('input:not([type=radio]):not([type=checkbox]),select')].filter(visible).map(node => getComputedStyle(node).fontSize),
      buttons: [...root.querySelectorAll('button')].filter(visible).map(node => getComputedStyle(node).fontSize),
      popovers: [...root.querySelectorAll(':popover-open')].map(node => { const rect = node.getBoundingClientRect(); return { left: rect.left, right: rect.right, top: rect.top, bottom: rect.bottom, viewportHeight: innerHeight }; }),
      badgesByTitle: [...root.querySelectorAll('.status-badge')].every(node => !!node.closest('.worktree-heading')),
      truncatedTitles: [...root.querySelectorAll('h3,.worktree-path,.path code')].filter(node => node.scrollWidth > node.clientWidth + 1).every(node => !!node.title) };
  });
  await writeFile(resolve(output, `${name}-geometry.json`), JSON.stringify(result, null, 2));
  await page.screenshot({ path: resolve(output, `${name}.png`), fullPage: true });
  assert.equal(result.overflow, false, name); assert.deepEqual(result.clipped, [], name); assert(result.truncatedTitles, name);
  assert(result.badgesByTitle, 'Git statuses must remain beside the branch heading');
  assert(result.inputs.every(size => size === `${16 * scale}px`), name);
  assert(result.buttons.every(size => parseFloat(size) >= 14 * scale), name);
  assert(result.popovers.every(rect => rect.left >= 0 && rect.right <= result.width && rect.top >= 0 && rect.bottom <= rect.viewportHeight), name);
  checks.push({ name, ...result });
}
try {
  if (live) {
    const projects = await (await page.request.get(base + '/api/projects')).json();
    for (const project of projects) {
      const response = await page.request.get(`${base}/api/projects/${project.id}/git/worktrees?details=true`, { timeout: 120000 });
      if (!response.ok()) continue;
      const data = await response.json(); projectId ??= project.id;
      if (data.worktrees.some(row => row.summary?.state === 'Ready' && row.summary.upstreamState === 'Ready')) { projectId = project.id; break; }
    }
    assert(projectId, 'Readable installed repository');
  }
  const endpoint = `${base}/api/projects/${projectId}/git/worktrees`;
  const inventory = await (await page.request.get(endpoint + '?details=true', { timeout: 120000 })).json();
  const primary = inventory.worktrees.find(row => row.isMainWorktree);
  if (live) {
    for (const row of inventory.worktrees.filter(row => row.summary?.state === 'Ready')) {
      const raw = execFileSync('git', ['--no-optional-locks', '-c', 'core.fsmonitor=false', '-c', 'core.longpaths=true', '-C', row.path, 'status', '--porcelain=v2', '--branch', '--ahead-behind', '-z', '--untracked-files=all', '--ignore-submodules=none', '--renames'], { encoding: 'utf8', timeout: 20000 });
      const records = raw.split('\0'); let files = 0;
      for (let i = 0; i < records.length; i++) { if (/^[1?u] /.test(records[i])) files++; else if (records[i].startsWith('2 ')) { files++; i++; } }
      assert.equal(row.summary.changedFileCount, files, row.path);
      const ab = records.find(record => record.startsWith('# branch.ab '));
      if (ab) { const [, ahead, behind] = ab.match(/\+(\d+) -(\d+)/); assert.equal(row.summary.ahead, +ahead); assert.equal(row.summary.behind, +behind); }
      else { assert.equal(row.summary.ahead, null); assert.equal(row.summary.behind, null); }
      native.push({ path: row.path, changedFiles: files, upstream: row.summary.upstream, ahead: row.summary.ahead, behind: row.summary.behind });
    }
  } else { mode = 'hold'; }
  const entered = live ? Promise.resolve() : new Promise(resolve => detailEntered = resolve);
  await page.goto(`${base}/projects/${projectId}`); await entered;
  if (!live) {
    await page.getByRole('status', { name: 'Загрузка списка worktree', exact: true }).waitFor();
    await count(0); assert.equal(await refresh.isDisabled(), true); assert.equal(await search.count(), 0);
    mode = 'native'; pendingDetail();
  }
  await ready(); await search.fill(''); await count(inventory.worktrees.length);
  assert.equal(await cards.first().locator('h3').innerText(), primary.branch ?? 'Detached HEAD');
  await geometry('catalog-wide');
  const beforeSearch = gitRequests;
  for (const value of [primary.branch?.toUpperCase(), primary.path.slice(-14).toUpperCase(), primary.head?.slice(0, 8)].filter(Boolean)) { await search.fill(value); assert(await cards.count() > 0); }
  await search.fill('не-существует-928374'); await count(0); await page.getByRole('heading', { name: 'Worktree не найдены', exact: true }).waitFor();
  await page.getByRole('button', { name: 'Очистить поиск и фильтры' }).click(); await count(inventory.worktrees.length);
  assert.equal(gitRequests, beforeSearch, 'Search stays local');
  await page.getByRole('button', { name: 'Скопировать путь к репозиторию', exact: true }).click();
  await page.getByRole('status').filter({ hasText: 'Путь скопирован' }).waitFor();
  assert.equal(await page.evaluate(() => navigator.clipboard.readText()), inventory.repositoryPath);
  await cards.first().locator('.row-menu-trigger').focus(); await page.keyboard.press('Enter');
  await page.locator('.row-menu:popover-open').waitFor(); await geometry('catalog-menu');
  await page.keyboard.press('Escape'); await page.locator('.row-menu:popover-open').waitFor({ state: 'hidden' });
  await cards.first().locator('.row-menu-trigger').click();
  await page.locator('.row-menu:popover-open').getByRole('button', { name: 'Скопировать хеш коммита', exact: true }).click();
  assert.equal(await page.evaluate(() => navigator.clipboard.readText()), primary.head);
  await filter.click(); await panel.waitFor(); await geometry('catalog-filters');
  await page.getByRole('heading', { name: /^Worktree/ }).click(); await panel.waitFor({ state: 'hidden' });
  await filter.click(); await panel.getByLabel('С незакоммиченными изменениями', { exact: true }).check();
  const dirtyCount = inventory.worktrees.filter(row => row.summary?.isDirty === true).length; await count(dirtyCount);
  await panel.getByLabel('Без незакоммиченных изменений', { exact: true }).check();
  const knownCount = inventory.worktrees.filter(row => row.summary?.state === 'Ready' && row.summary.accessible !== false && row.exists && !row.prunable).length; await count(knownCount);
  await panel.getByLabel('Дополнительные worktree', { exact: true }).check();
  await count(inventory.worktrees.filter(row => !row.isMainWorktree && row.summary?.state === 'Ready' && row.summary.accessible !== false && row.exists && !row.prunable).length);
  await page.keyboard.press('Escape');
  await page.getByRole('combobox', { name: 'Сортировка worktree' }).selectOption('branch-desc');
  await reloadCatalog(); assert.equal(await page.getByRole('combobox', { name: 'Сортировка worktree' }).inputValue(), 'branch-desc');
  await page.getByRole('button', { name: 'Сбросить всё', exact: true }).click();
  if (!live) {
    await search.fill('34756'); mode = 'fail'; await reloadCatalog(); await count(1); await page.getByRole('alert').waitFor();
    assert((await cards.innerText()).includes('Изменённых файлов: 3'), 'Detailed failure retains last native status');
    mode = 'synthetic'; await reloadCatalog(); await page.getByText('+3 впереди', { exact: true }).waitFor(); await page.getByText('−7 позади', { exact: true }).waitFor();
    await geometry('synthetic-upstream-presentation-only');
    await cards.first().locator('.row-menu-trigger').click();
    await page.locator('.row-menu:popover-open').getByRole('button', { name: 'Открыть папку в проводнике', exact: true }).click();
    await page.getByRole('alert').waitFor(); await count(1);
    await search.fill(''); mode = 'main-only'; await reloadCatalog(); await count(1);
    await page.getByText('Дополнительных worktree пока нет. Ниже — основная копия репозитория.', { exact: true }).waitFor(); await geometry('synthetic-main-only-presentation');
    mode = 'empty'; await reloadCatalog(); await count(0);
    await page.getByRole('heading', { name: 'Git не вернул зарегистрированных worktree.', exact: true }).waitFor();
    mode = 'unknown'; await reloadCatalog(); await search.fill('34756'); await count(1);
    await page.getByText('Git-статус недоступен', { exact: true }).waitFor();
    await filter.click(); await panel.getByLabel('Без незакоммиченных изменений', { exact: true }).check(); await count(0); await page.keyboard.press('Escape');
    await page.getByRole('button', { name: 'Очистить поиск и фильтры' }).click();
    mode = 'native'; await reloadCatalog();
    assert.equal(await page.getByRole('button', { name: /Создать worktree|Удалить worktree/ }).count(), 0);
  }
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await geometry('catalog-125', 1.25);
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await geometry('catalog-narrow');
  await filter.click(); await panel.waitFor(); await geometry('catalog-narrow-filters'); await page.keyboard.press('Escape');
  await cards.first().locator('.row-menu-trigger').click(); await page.locator('.row-menu:popover-open').waitFor(); await geometry('catalog-narrow-menu'); await page.keyboard.press('Escape');
  assert.deepEqual(errors, []); if (live) assert.deepEqual(writes, []);
  await writeFile(resolve(output, 'browser-result.json'), JSON.stringify({ passed: true, live, checks, errors, writes, native,
    syntheticUpstreamPresentationOnly: !live, explorer: live ? 'not dispatched (read-only)' : 'UI error path stub; actual endpoint tested separately' }, null, 2));
  console.log(`PASS catalog visible Chrome ${live ? 'installed read-only' : 'isolated native fixture + explicitly synthetic upstream presentation'}: ${checks.length} layouts. ${output}`);
} finally { await browser.close(); }
