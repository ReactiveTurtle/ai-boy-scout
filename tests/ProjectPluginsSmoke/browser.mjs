import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve, join, sep } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, first, second, firstDirectory, secondDirectory, output] = process.argv.slice(2);
assert(resolve(firstDirectory).startsWith(resolve(output) + sep), 'Only an owned isolated fixture can be mutated.');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], unexpectedWrites = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null });
  context.on('page', page => page.on('pageerror', error => errors.push(error.message)));
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      const entry = { method: request.method(), path: url.pathname, body: request.postDataJSON() }; writes.push(entry);
      if (!new RegExp(`^/api/plugins/projects/(${first}|${second})/[^/]+/enabled$`).test(url.pathname)) { unexpectedWrites.push(entry); return route.abort(); }
    }
    return route.continue();
  });
  const settings = await context.newPage(); settings.setDefaultTimeout(15000);
  const projectPath = `/api/plugins/projects/${first}`;
  let release; const gate = new Promise(resolve => release = resolve);
  const delay = async route => { await gate; await route.continue(); };
  await settings.route(base + projectPath, delay);
  await settings.goto(`${base}/projects/${first}/settings`);
  const panel = settings.locator('app-project-plugins');
  await panel.getByRole('status', { name: 'Загрузка плагинов проекта', exact: true }).waitFor();
  assert.equal(await panel.locator('.plugin-row').count(), 0, 'Do not invent switches before state is read');
  assert.equal(await panel.getByText('Установленных плагинов пока нет.', { exact: true }).count(), 0, 'Loading is not empty');
  assert.equal(await panel.locator('section').getAttribute('aria-busy'), 'true');
  await settings.screenshot({ path: join(output, 'settings-loading.png'), fullPage: true });
  const loadedResponse = settings.waitForResponse(response => response.url() === base + projectPath && response.request().method() === 'GET');
  release(); await loadedResponse; await settings.unroute(base + projectPath, delay);
  const row = (page, id) => page.locator('app-project-plugins .plugin-row').filter({ has: page.getByText(id, { exact: true }) });
  const switchFor = (page, id) => row(page, id).getByRole('switch');
  await switchFor(settings, 'git-changes').waitFor();
  await switchFor(settings, 'owned-proof').waitFor();
  assert.equal(await settings.locator('a[href="/extensions/owned-proof"]').count(), 0, 'Project package must not be global navigation');
  assert.equal(await switchFor(settings, 'git-changes').getAttribute('aria-checked'), 'false');
  assert.equal(await switchFor(settings, 'disabled-proof').isDisabled(), true);
  assert.equal(await switchFor(settings, 'disabled-proof').getAttribute('aria-checked'), 'false');
  const setSwitch = async (page, id, enabled) => {
    const toggle = switchFor(page, id);
    if ((await toggle.getAttribute('aria-checked')) !== String(enabled)) {
      const saved = page.waitForResponse(response => response.url().endsWith(`/api/plugins/projects/${first}/${id}/enabled`) && response.request().method() === 'POST');
      await toggle.click(); assert.equal((await saved).status(), 200);
      await page.waitForFunction(({ id, enabled }) => [...document.querySelectorAll('app-project-plugins .plugin-row')].some(row => row.querySelector('code')?.textContent === id && row.querySelector('[role=switch]')?.getAttribute('aria-checked') === String(enabled)), { id, enabled });
    }
  };
  // Receipt-only state on a delayed, failed save. No backend mutation is sent.
  let finishFailed; const failedGate = new Promise(resolve => finishFailed = resolve);
  const commitPath = `${base}${projectPath}/git-commit/enabled`;
  await settings.route(commitPath, async route => { await failedGate; await route.fulfill({ status: 503, json: { error: 'Owned failure fixture' } }); });
  await switchFor(settings, 'git-commit').click();
  await panel.getByRole('status', { name: 'Загрузка плагинов проекта', exact: true }).waitFor();
  assert.equal(await switchFor(settings, 'git-commit').getAttribute('aria-checked'), 'false', 'No optimistic successful state');
  assert.equal(await switchFor(settings, 'git-commit').isDisabled(), true);
  finishFailed();
  await panel.getByRole('alert').waitFor();
  assert.equal(await panel.getByRole('switch').count(), 0, 'Unconfirmed state is not actionable');
  await settings.unroute(commitPath);
  await panel.getByRole('button', { name: 'Повторить загрузку плагинов', exact: true }).click();
  await switchFor(settings, 'git-commit').waitFor();
  assert.equal(await switchFor(settings, 'git-commit').getAttribute('aria-checked'), 'false');
  await setSwitch(settings, 'git-commit', true); await setSwitch(settings, 'git-worktrees', true);

  const disabledPage = await context.newPage(); disabledPage.setDefaultTimeout(15000);
  const worktreeUrl = (project, directory) => `${base}/projects/${project}/worktree?${new URLSearchParams({ directory })}`;
  await disabledPage.goto(worktreeUrl(first, firstDirectory));
  await disabledPage.getByText('Плагин отключён для этого проекта.', { exact: false }).waitFor();
  assert.equal(await disabledPage.locator('tg-git-changes').count(), 0);
  assert.equal(await disabledPage.locator('.change-views').count(), 0, 'No legacy fallback after explicit disable');
  assert.equal(await disabledPage.locator('app-worktree-review').isVisible(), false);
  await disabledPage.getByRole('link', { name: 'Настроить плагины проекта', exact: true }).waitFor();
  await disabledPage.locator('tg-git-commit').waitFor();
  await disabledPage.locator('tg-project-proof').waitFor();
  assert.equal(await disabledPage.locator('tg-project-proof').getAttribute('data-project'), first, 'Owned UI did not receive exact project context');
  const blocked = await disabledPage.request.get(`${base}/api/plugins/git-changes/projects/${first}/state?${new URLSearchParams({ directory: firstDirectory })}`);
  assert.equal(blocked.status(), 403);

  const otherPage = await context.newPage(); otherPage.setDefaultTimeout(15000);
  const foreignPackageImports = [];
  otherPage.on('request', request => { if (new URL(request.url()).pathname.startsWith('/api/plugins/owned-proof/assets/')) foreignPackageImports.push(request.url()); });
  await otherPage.goto(worktreeUrl(second, secondDirectory));
  await otherPage.locator('tg-git-changes').waitFor();
  await otherPage.locator('tg-git-commit').waitFor();
  assert.equal(await otherPage.locator('tg-project-proof').count(), 0, 'Foreign project rendered owned UI');
  assert.deepEqual(foreignPackageImports, [], 'Foreign project imported owned executable JS');
  const secondSettings = await context.newPage();
  await secondSettings.goto(`${base}/projects/${second}/settings`);
  await switchFor(secondSettings, 'git-changes').waitFor();
  assert.equal(await row(secondSettings, 'owned-proof').count(), 0, 'Foreign settings offered owned package');
  await setSwitch(settings, 'owned-proof', false);
  await disabledPage.locator('tg-project-proof').waitFor({ state: 'detached' });
  await setSwitch(settings, 'owned-proof', true);
  await disabledPage.locator('tg-project-proof').waitFor();
  const globalPage = await context.newPage();
  const globalPackageImports = [];
  globalPage.on('request', request => { if (new URL(request.url()).pathname.startsWith('/api/plugins/owned-proof/assets/')) globalPackageImports.push(request.url()); });
  const globalCatalogLoaded = globalPage.waitForResponse(response => new URL(response.url()).pathname === '/api/plugins');
  await globalPage.goto(`${base}/extensions/owned-proof`);
  await (await globalCatalogLoaded).finished();
  // Observe the rendered state after the catalogue response, not the initial transient "unavailable" heading.
  await globalPage.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  await globalPage.getByText('Плагин недоступен', { exact: false }).waitFor();
  assert.equal(await globalPage.locator('tg-project-proof').count(), 0, 'Unscoped page rendered owned UI');
  assert.deepEqual(globalPackageImports, [], 'Unscoped page imported owned JS');
  await setSwitch(settings, 'git-changes', true);
  await disabledPage.locator('tg-git-changes').waitFor(); // Broadcast updates an already open tab.
  await setSwitch(settings, 'git-changes', false);
  await disabledPage.locator('tg-git-changes').waitFor({ state: 'detached' });
  assert.equal(await otherPage.locator('tg-git-changes').count(), 1, 'Another project stays enabled');
  await settings.reload(); await switchFor(settings, 'git-changes').waitFor();
  assert.equal(await switchFor(settings, 'git-changes').getAttribute('aria-checked'), 'false', 'Reload keeps saved state');
  await settings.screenshot({ path: join(output, 'settings-wide.png'), fullPage: true });
  await disabledPage.screenshot({ path: join(output, 'disabled-worktree.png'), fullPage: true });

  // Error and recovery on a newly opened slot: no fallback during unknown state.
  const errorPage = await context.newPage(); errorPage.setDefaultTimeout(15000);
  await errorPage.route(base + projectPath, route => route.fulfill({ status: 503, json: {} }));
  await errorPage.goto(worktreeUrl(first, firstDirectory));
  await errorPage.getByRole('alert').filter({ hasText: 'Не удалось загрузить плагины проекта.' }).first().waitFor();
  assert.equal(await errorPage.locator('tg-git-changes').count(), 0);
  assert.equal(await errorPage.locator('.change-views').count(), 0);
  assert.equal(await errorPage.locator('app-worktree-review').isVisible(), false);
  await errorPage.unroute(base + projectPath);
  await errorPage.getByRole('button', { name: 'Повторить загрузку плагинов', exact: true }).first().click();
  await errorPage.getByText('Плагин отключён для этого проекта.', { exact: false }).waitFor();

  async function geometry(label) {
    const result = await panel.evaluate(root => {
      const visible = node => !!node.getClientRects().length;
      return { overflow: document.documentElement.scrollWidth > innerWidth + 1,
        buttons: [...root.querySelectorAll('button')].filter(visible).map(node => getComputedStyle(node).fontSize),
        titles: [...root.querySelectorAll('h3')].filter(visible).map(node => getComputedStyle(node).fontSize),
        states: [...root.querySelectorAll('.plugin-state')].filter(visible).map(node => getComputedStyle(node).fontSize),
        overlapping: [...root.querySelectorAll('.plugin-row')].some(row => row.querySelector('.plugin-description').getBoundingClientRect().right > row.querySelector('button').getBoundingClientRect().left),
      };
    });
    assert.equal(result.overflow, false, label); assert.equal(result.overlapping, false, label);
    assert(result.buttons.every(size => parseFloat(size) >= 14)); assert(result.titles.every(size => size === '18px')); assert(result.states.every(size => size === '16px'));
    checks.push({ label, ...result });
  }
  await settings.bringToFront(); await panel.scrollIntoViewIfNeeded(); await geometry('wide');
  const cdp = await context.newCDPSession(settings); const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await settings.waitForFunction(() => innerWidth < 600);
  await geometry('narrow'); await settings.screenshot({ path: join(output, 'settings-narrow.png'), fullPage: true });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  assert.deepEqual(errors, []); assert.deepEqual(unexpectedWrites, []);
  await writeFile(join(output, 'browser-result.json'), JSON.stringify({ passed: true, errors, writes, checks, loading: true, failedSave: true, reload: true, twoProjects: true, crossTab: true, noLegacyFallback: true,
    installedProjectPackage: true, foreignPackageImports, globalPackageImports, ownedUiDisableReenable: true }, null, 2));
  console.log('PASS visible Chrome: project settings, immediate cross-tab enable/disable, other project unchanged, reload, global guard, loading/save failure/recovery, no legacy fallback, typography wide/narrow.');
} catch (error) {
  for (const [index, page] of browser.contexts().flatMap(context => context.pages()).entries()) {
    await page.screenshot({ path: join(output, `failure-${index}.png`), fullPage: true }).catch(() => {});
  }
  await writeFile(join(output, 'browser-failure.json'), JSON.stringify({ error: String(error), errors, writes, unexpectedWrites, checks }, null, 2));
  throw error;
} finally { await browser.close(); }
