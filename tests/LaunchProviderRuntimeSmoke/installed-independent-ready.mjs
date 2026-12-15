import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) throw new Error('Use deployment then verification locks.');
const [evidence, requestedDirectory] = process.argv.slice(2); assert(evidence);
const output = resolve(evidence); await mkdir(output);
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const directory = requestedDirectory ?? 'C:\\projects\\service-management\\.worktrees\\feature-TRAVELLINE-34757-edit-weekday-schedule-prices';
assert(['C:/projects/service-management/.worktrees/34756', 'C:/projects/service-management/.worktrees/feature-TRAVELLINE-34757-edit-weekday-schedule-prices', 'C:/projects/service-management/.worktrees/feature-TRAVELLINE-35154-filter-schedule-time-dropdowns'].includes(directory.replaceAll('\\', '/')));
const endpoint = `/api/projects/${projectId}/worktree/application`, query = '?' + new URLSearchParams({ directory });
const url = `${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(), target = new URL(request.url());
    if (target.origin !== base) return route.abort();
    if (target.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      writes.push({ path: target.pathname, method: request.method() }); return route.abort();
    }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(35000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(url, { waitUntil: 'domcontentloaded' });
  const widget = page.locator('tg-application-launch');
   const names = ['nginx', 'ExtranetApi', 'ExtranetWeb', 'InternalApi', 'PublicApi'];
  for (const name of names) {
    const card = widget.getByRole('article', { name: `Компонент ${name}`, exact: true });
    await card.waitFor(); assert(await card.getByRole('button', { name: `Запустить ${name}`, exact: true }).isEnabled());
    assert(await card.getByRole('button', { name: `Остановить ${name}`, exact: true }).isDisabled());
  }
   const web = widget.getByRole('article', { name: 'Компонент ExtranetWeb', exact: true });
   assert.deepEqual(await widget.getByRole('article').evaluateAll(cards => cards.map(card => card.getAttribute('aria-label'))), names.map(name => `Компонент ${name}`));
   assert.equal(await widget.getByRole('region', { name: 'Решение по запуску', exact: true }).count(), 0);
   await web.getByRole('heading', { name: 'Инструменты разработчика', exact: true }).waitFor();
  const rebuild = web.getByRole('button', { name: 'Пересобрать UI', exact: true }); assert(await rebuild.isEnabled());
  assert.equal(await widget.getByRole('checkbox').count(), 0);
  await rebuild.focus(); await page.keyboard.press('Tab'); await page.keyboard.press('Shift+Tab');
  assert(await rebuild.evaluate(node => node.matches(':focus-visible') && getComputedStyle(node).outlineStyle !== 'none'));
  await widget.getByRole('heading', { name: 'Запуск приложения', exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: join(output, 'independent-ready-wide.png'), fullPage: true });
  await widget.getByRole('article', { name: 'Компонент nginx', exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: join(output, 'independent-ready-wide-bottom.png'), fullPage: true });
  const state = await widget.evaluate(node => node.state);
  assert(state.independentComponents && !state.decision && state.services.every(service => service.canStart && !service.canStop && service.processIds.length === 0));
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } }); await page.waitForFunction(() => innerWidth < 700);
  await web.locator('.service-heading').scrollIntoViewIfNeeded(); await page.screenshot({ path: join(output, 'independent-ready-narrow.png'), fullPage: true });
  await widget.getByRole('article', { name: 'Компонент nginx', exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: join(output, 'independent-ready-narrow-bottom.png'), fullPage: true });
  const geometry = await widget.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 1,
    buttons: [...node.shadowRoot.querySelectorAll('.component-actions button')].map(button => getComputedStyle(button).fontSize) }));
  assert(!geometry.overflow && geometry.buttons.length === 11 && geometry.buttons.every(size => parseFloat(size) >= 14));
  const response = await fetch(base + endpoint + query); assert(response.ok); const after = await response.json();
  assert(after.independentComponents && !after.decision && after.services.every(service => service.processIds.length === 0));
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, url, installed: true, realServiceManagementStarted: false, nativeStartOrStopSent: false,
    exactComponentNames: names, rebuildVisibleAndEnabled: true, geometry, state: after, errors, writes }, null, 2), { flag: 'wx' });
  console.log('PASS installed independent cards/rebuild visibility/keyboard focus/wide/narrow/no writes: ' + output);
} finally { await browser.close(); }
