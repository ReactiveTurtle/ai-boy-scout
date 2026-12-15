import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) {
  throw new Error('Run through scripts/invoke-update.ps1 to keep the installed UI stable.');
}
if (!process.env.PLAYWRIGHT_MODULE) throw new Error('Set PLAYWRIGHT_MODULE to the existing Playwright index.mjs.');
const before = process.argv.includes('--before');
if (!before) {
  const routes = await readFile('src/TodoGraph.WebApp/src/app/app.routes.ts', 'utf8');
  assert.doesNotMatch(routes, /\bpath:\s*['"]settings['"]/, 'No dedicated settings route or redirect should remain.');
}
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/settings-removal', before ? 'before' : 'after-implementation');
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage();
page.setDefaultTimeout(30000);
const errors = [], writes = [], settingsRequests = [], checks = [], retiredApis = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/settings/')) settingsRequests.push(url.pathname);
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    writes.push({ method: request.method(), path: url.pathname });
    return route.abort();
  }
  return route.continue();
});
const nav = page.getByRole('navigation', { name: 'Основная навигация', exact: true });
async function capture(name) {
  await page.evaluate(async () => { await document.fonts.ready; });
  const layout = await page.evaluate(() => ({
    width: innerWidth,
    overflow: document.documentElement.scrollWidth > innerWidth + 1,
    links: [...document.querySelectorAll('.main-nav a')].map(node => ({
      href: node.getAttribute('href'), label: node.getAttribute('aria-label'),
      fontSize: parseFloat(getComputedStyle(node).fontSize),
    })),
  }));
  assert.equal(layout.overflow, false);
  assert(layout.links.every(link => link.label && link.fontSize >= 14));
  checks.push({ name, ...layout });
  await page.screenshot({ path: join(output, name + '.png') });
}
try {
  await page.goto(base);
  await page.getByRole('heading', { name: 'Проекты', exact: true }).waitFor();
  assert.equal(await nav.locator('a[href="/settings"]').count(), before ? 1 : 0);
  await capture('projects-wide');
  await page.goto(base + '/settings');
  if (before) {
    await page.getByRole('heading', { name: 'Настройки', exact: true }).waitFor();
    await capture('settings-wide');
  } else {
    // Unknown URLs currently share the host wildcard fallback, not a settings redirect.
    await page.waitForURL(base + '/');
    await page.getByRole('heading', { name: 'Проекты', exact: true }).waitFor();
    assert.equal(await page.locator('app-settings-page').count(), 0);
    const settingsFallbackUrl = page.url();
    await page.goto(base + '/settings-removal-unknown-route');
    await page.waitForURL(settingsFallbackUrl);
    await page.getByRole('heading', { name: 'Проекты', exact: true }).waitFor();
    for (const name of ['gitlab', 'vk', 'telegram', 'materials']) {
      const response = await page.request.get(`${base}/api/settings/${name}`);
      const contentType = response.headers()['content-type'] ?? '';
      assert(!contentType.includes('application/json'), `Retired settings API still returns JSON: ${name}`);
      retiredApis.push({ name, status: response.status(), contentType });
    }
    const response = await page.request.get(base + '/api/projects');
    assert(response.ok());
    const projects = await response.json();
    assert(projects.length > 0, 'At least one existing project is required to verify its settings.');
    await page.goto(`${base}/projects/${projects[0].id}/settings`);
    await page.getByRole('heading', { name: 'Настройки проекта', exact: true }).waitFor();
    await page.getByRole('region', { name: 'Локальный проект', exact: true }).waitFor();
    assert.equal(await page.locator('a[href="/settings"]').count(), 0);
    await nav.getByRole('link', { name: 'Плагины', exact: true }).click();
    await page.waitForURL(base + '/plugins');
    await page.getByRole('heading', { name: 'Плагины TodoGraph', exact: true }).waitFor();
    await nav.getByRole('link', { name: 'Проекты', exact: true }).click();
    await page.goto(base);
    await page.getByRole('heading', { name: 'Проекты', exact: true }).waitFor();
    const cdp = await context.newCDPSession(page);
    const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
    await page.waitForFunction(() => innerWidth < 650);
    assert.equal(await nav.locator('a[href="/settings"]').count(), 0);
    await capture('projects-narrow');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await page.waitForFunction(() => innerWidth > 1000);
    await capture('current');
    assert.deepEqual(settingsRequests, [], 'Removed settings page must not load its APIs.');
  }
  assert.deepEqual(errors, []);
  assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, before, checks, errors, writes, settingsRequests, retiredApis }, null, 2));
  console.log(`PASS settings removal ${before ? 'baseline' : 'installed'}: ${output}`);
} catch (error) {
  await page.screenshot({ path: join(output, 'failure.png') });
  throw error;
} finally {
  await browser.close();
}
