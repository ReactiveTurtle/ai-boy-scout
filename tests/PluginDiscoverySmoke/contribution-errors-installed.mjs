import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.argv[2] ?? 'artifacts/wish10/checks-new');
const packageRoot = resolve(process.argv[3]);
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs')));
const state = { checks: [], blockedWrites: [], pageErrors: [], catalogRequests: 0, pluginRequests: 0 };
const sha = value => createHash('sha256').update(value).digest('hex');
let browser, releaseCatalog;
try {
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const context = await browser.newContext({ viewport: null });
  const page = await context.newPage(); page.setDefaultTimeout(30000);
  page.on('pageerror', error => state.pageErrors.push(error.message));
  await page.route('**/api/**', async route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    state.blockedWrites.push({ method: route.request().method(), url: route.request().url() });
    return route.fulfill({ status: 405, contentType: 'application/json', body: '{"error":"Browser test forbids mutations"}' });
  });
  const served = await context.request.get('http://127.0.0.1:5207/api/plugins/git-worktrees/assets/ui/main.js');
  assert.equal(served.status(), 200);
  assert.equal(sha(await served.body()), sha(await readFile(join(packageRoot, 'ui/main.js'))));
  state.checks.push('Installed JS SHA256 matches the prepared immutable package');
  await page.goto('http://127.0.0.1:5207');
  await page.getByRole('button', { name: 'Открыть проект TodoGraph', exact: true }).click();
  const catalog = page.locator('tg-worktree-catalog');
  await catalog.locator('.worktree-card').first().waitFor();
  const boundary = catalog.locator('tg-contribution-boundary');
  await boundary.waitFor({ state: 'attached' });
  const settle = () => catalog.evaluate(async owner => {
    for (const slot of owner.shadowRoot.querySelectorAll('tg-contribution-slot-v2')) await slot.whenIdle();
    await owner.updateComplete;
  });
  await settle();
  await page.screenshot({ path: join(output, 'installed-live.png'), fullPage: true });
  if (process.argv.includes('--live-only')) {
    state.liveOnly = true; state.passed = true;
  } else {
    // Freeze only SDK read polling in this browser. Business guards/server settings stay intact.
    await catalog.evaluate(owner => {
      for (const slot of owner.shadowRoot.querySelectorAll('tg-contribution-slot-v2')) { clearInterval(slot.timer); slot.timer = null; }
    });
    const search = catalog.getByRole('searchbox', { name: 'Поиск worktree' });
    await search.fill('boy'); await settle();
    const before = await catalog.evaluate(owner => {
      window.wish10Saved = [...owner.shadowRoot.querySelectorAll('tg-contribution-slot-v2')].map(slot => ({ slot,
        time: slot.discovery.updatedAt, nodes: slot.controller.values().filter(record => record.elementNode).map(record => record.elementNode) }));
      return wish10Saved.reduce((count, item) => count + item.nodes.length, 0);
    });
    assert(before > 0);
    let catalogMode = 'fail', pluginMode = 'pass';
    const delayedCatalog = Promise.withResolvers();
    await page.route('**/api/plugin-catalog?*', async route => {
      state.catalogRequests++;
      if (catalogMode === 'fail') return route.abort('failed');
      if (catalogMode === 'delay') { delayedCatalog.resolve(); await new Promise(resolve => { releaseCatalog = resolve; }); }
      return route.continue();
    });
    const refresh = () => catalog.evaluate(async owner => {
      for (const slot of owner.shadowRoot.querySelectorAll('tg-contribution-slot-v2')) { await slot.controller.refresh(); await slot.whenIdle(); }
    });
    await refresh();
    const problems = boundary.locator('.problem');
    const problemText = async () => {
      const alert = problems.first().locator('tg-alert, tg-alert-v2');
      return (await alert.locator('#alert-heading').innerText()) + '\n' + (await alert.locator('#alert-message').innerText());
    };
    assert.equal(await problems.count(), 1);
    assert.equal(await boundary.locator('tg-alert, tg-alert-v2').first().getAttribute('tone'), 'warning');
    const placement = await problems.first().locator('tg-alert-v2').evaluate(alert => {
      const box = alert.shadowRoot.querySelector('.alert').getBoundingClientRect();
      const copy = alert.shadowRoot.querySelector('.copy').getBoundingClientRect();
      const button = alert.querySelector('[slot="action"] button').getBoundingClientRect();
      return { inside: button.left >= box.left && button.right <= box.right && button.top >= box.top && button.bottom <= box.bottom,
        right: button.left >= copy.right, diagnosticsOutside: !alert.querySelector('pre') && !alert.textContent.includes('Подробности ошибки') };
    });
    assert.deepEqual(placement, { inside: true, right: true, diagnosticsOutside: true });
    state.checks.push('UI-001 v2: UI-003 retry is inside the alert on the right; diagnostics remain separate');
    assert((await problemText()).includes('Не удалось обновить каталог плагинов'));
    assert(!(await problemText()).includes('Failed to fetch'));
    assert.equal(await search.inputValue(), 'boy');
    assert(await page.evaluate(() => wish10Saved.every(item => item.slot.discovery.updatedAt === item.time && item.nodes.every(node => node.isConnected))));
    await page.screenshot({ path: join(output, 'fixture-catalog-failure.png'), fullPage: true });
    state.checks.push('Controlled fetch failure: one common-source alert across all slots; ready DOM, search and last-success times retained');
    await boundary.getByRole('button', { name: 'Подробности ошибки', exact: true }).click();
    assert((await boundary.locator('pre').innerText()).includes('Failed to fetch'));
    await boundary.getByRole('button', { name: 'Скрыть подробности', exact: true }).click();
    assert.equal(await boundary.locator('pre').count(), 0);
    state.checks.push('Raw technical cause is available only through the explicit diagnostics action');
    catalogMode = 'delay';
    const count = state.catalogRequests;
    const retry = boundary.getByRole('button', { name: /^Повторить загрузку:/ });
    await retry.focus(); await page.keyboard.press('Enter');
    await delayedCatalog.promise;
    await boundary.getByRole('button', { name: 'Загружаем…', exact: true }).waitFor();
    await page.waitForFunction(() => document.activeElement != null);
    // An extra activation must not cause another GET while the first is delayed.
    await boundary.getByRole('button', { name: 'Загружаем…', exact: true }).dispatchEvent('click');
    assert.equal(state.catalogRequests, count + 1);
    assert.equal(await problems.count(), 1);
    assert.equal(await search.isEnabled(), true);
    await page.screenshot({ path: join(output, 'fixture-retry-busy.png'), fullPage: true });
    catalogMode = 'pass'; releaseCatalog(); releaseCatalog = null;
    await page.waitForFunction(() => {
      const scan = root => [...root.querySelectorAll('*')].flatMap(element => [element, ...(element.shadowRoot ? scan(element.shadowRoot) : [])]);
      const boundary = scan(document).find(element => element.localName === 'tg-contribution-boundary');
      return boundary && !boundary.busyKey && boundary.problems().length === 0;
    });
    assert(await page.evaluate(() => wish10Saved.every(item => item.nodes.every(node => node.isConnected))));
    assert.equal(await search.inputValue(), 'boy');
    state.checks.push('Enter retry, busy double-activation guard, sequential reads and recovery without ready-DOM remount');

    // Pick an actual confirmed owner, not a guessed name or a business action.
    const target = await catalog.evaluate(owner => {
      for (const slot of owner.shadowRoot.querySelectorAll('tg-contribution-slot-v2')) {
        const record = slot.controller.values().find(record => record.elementNode && !record.optionalInformation);
        if (record) return { id: record.pluginId, name: record.pluginName };
      }
    });
    assert(target?.name);
    await page.route(`**/api/plugin-catalog/${target.id}?*`, async route => {
      state.pluginRequests++;
      if (pluginMode === 'fail') return route.abort('failed');
      if (pluginMode === 'disabled' || pluginMode === 'foreign') {
        const response = await route.fetch(); const description = await response.json();
        if (pluginMode === 'disabled') { description.available = false; description.reason = 'Fixture: disabled for project'; }
        else description.ownerProjectId = '00000000-0000-0000-0000-000000000001';
        return route.fulfill({ response, json: description });
      }
      return route.continue();
    });
    const retryTarget = () => catalog.evaluate(async (owner, id) => {
      for (const slot of owner.shadowRoot.querySelectorAll('tg-contribution-slot-v2')) {
        if (slot.controller.values().some(record => record.pluginId === id)) { await slot.controller.retry(id); await slot.whenIdle(); }
      }
    }, target.id);
    const targetNodes = () => catalog.evaluate((owner, id) => [...owner.shadowRoot.querySelectorAll('tg-contribution-slot-v2')]
      .flatMap(slot => slot.controller.values()).filter(record => record.pluginId === id && record.elementNode).length, target.id);
    pluginMode = 'fail'; await retryTarget();
    assert.equal(await problems.count(), 1);
    assert((await problemText()).includes(`плагина «${target.name}»`));
    assert(!(await problemText()).includes('Failed to fetch'));
    assert(await targetNodes() > 0);
    await page.screenshot({ path: join(output, 'fixture-plugin-failure.png'), fullPage: true });
    pluginMode = 'pass';
    await boundary.getByRole('button', { name: /^Повторить загрузку:/ }).focus();
    await page.keyboard.press('Space');
    await problems.waitFor({ state: 'detached' });
    state.checks.push('Target description failure names the confirmed plugin once; Space read-only retry restores it');
    pluginMode = 'foreign'; await retryTarget();
    assert.equal(await targetNodes(), 0, 'Confirmed foreign ownership revokes already mounted target UI');
    pluginMode = 'pass'; await retryTarget(); await settle();
    assert(await targetNodes() > 0);
    pluginMode = 'disabled'; await retryTarget();
    assert.equal(await targetNodes(), 0);
    assert.equal(await problems.count(), 1);
    assert((await problemText()).includes('отключён или недоступен'));
    await boundary.getByRole('button', { name: /^Повторить загрузку:/ }).click();
    await settle(); assert.equal(await targetNodes(), 0);
    pluginMode = 'foreign'; await retryTarget();
    assert.equal(await targetNodes(), 0);
    assert.equal(await search.inputValue(), 'boy');
    pluginMode = 'pass';
    await boundary.getByRole('button', { name: /^Повторить загрузку:/ }).click();
    await problems.waitFor({ state: 'detached' }); await settle();
    assert(await targetNodes() > 0);
    state.checks.push('Confirmed disable removes only target UI; retry never bypasses disabled/foreign ownership; recovery remounts after current availability checks');
    // Reopen a controlled failure to inspect the actual UI-003 typography/reduced-motion/focus.
    pluginMode = 'fail'; await retryTarget();
    await page.emulateMedia({ reducedMotion: 'reduce' });
    const fontSize = await boundary.getByRole('button', { name: /^Повторить загрузку:/ }).evaluate(button => getComputedStyle(button).fontSize);
    assert.equal(fontSize, '14px');
    await boundary.getByRole('button', { name: /^Повторить загрузку:/ }).focus();
    await page.keyboard.press('Tab');
    await page.keyboard.press('Shift+Tab');
    assert(await boundary.getByRole('button', { name: /^Повторить загрузку:/ }).evaluate(button => button.matches(':focus-visible')));
    await page.screenshot({ path: join(output, 'fixture-plugin-final.png'), fullPage: true });
    state.checks.push('UI-003 14px native button, keyboard focus and reduced-motion in maximized Chrome');
    pluginMode = 'pass'; await retryTarget();
    await search.fill(''); await settle();
    const navigationStarted = Promise.withResolvers(), navigationRelease = Promise.withResolvers();
    const navigationRoute = async route => {
      navigationStarted.resolve(); await navigationRelease.promise;
      await route.continue().catch(() => {}); // The controller aborts its read on final disconnect.
    };
    await page.route('**/api/plugin-catalog?*', navigationRoute);
    await catalog.evaluate(owner => {
      window.wish10OldBoundary = owner.shadowRoot.querySelector('tg-contribution-boundary');
      window.wish10OldSlots = [...owner.shadowRoot.querySelectorAll('tg-contribution-slot-v2')];
    });
    const pendingRead = catalog.evaluate(owner => owner.shadowRoot.querySelector('tg-contribution-slot-v2').controller.refresh());
    await navigationStarted.promise;
    await page.getByRole('link', { name: /Проекты/ }).first().click();
    await page.getByRole('button', { name: 'Открыть проект TodoGraph', exact: true }).waitFor();
    navigationRelease.resolve(); await pendingRead;
    state.lifecycle = await page.evaluate(() => ({ boundaryConnected: wish10OldBoundary.isConnected, sources: wish10OldBoundary.sources.size,
      slots: wish10OldSlots.map(slot => ({ connected: slot.isConnected, controller: slot.controller ? { disposed: slot.controller.disposed, records: slot.controller.records.size } : null, timer: !!slot.timer })) }));
    await page.waitForFunction(() => wish10OldBoundary.sources.size === 0 && wish10OldSlots.every(slot => !slot.controller));
    await page.unroute('**/api/plugin-catalog?*', navigationRoute);
    await page.getByRole('button', { name: 'Открыть проект TodoGraph', exact: true }).click();
    await catalog.locator('.worktree-card').first().waitFor(); await settle();
    state.checks.push('Navigation during delayed catalog read aborts/disposes old mounts and releases all boundary sources; reopening has no stale error');
    await page.screenshot({ path: join(output, 'installed-final.png'), fullPage: true });
    assert.equal(await problems.count(), 0);
    assert.deepEqual(state.blockedWrites, []);
    assert.deepEqual(state.pageErrors, []);
    state.passed = true;
  }
  console.log(JSON.stringify({ passed: state.passed, checks: state.checks, output }, null, 2));
} catch (error) { state.failure = String(error); throw error; }
finally { releaseCatalog?.(); await browser?.close(); await writeFile(join(output, 'result.json'), JSON.stringify(state, null, 2)); }
