import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) throw new Error('Use invoke-update.ps1 to keep the installed UI stable.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/sidebar-concept'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(60000);
const errors = [], writes = [], checks = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.origin !== new URL(base).origin) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
    writes.push({ method: request.method(), path: url.pathname }); return route.abort();
  }
  return route.continue();
});
const sidebar = page.locator('.sidebar'), nav = page.getByRole('navigation', { name: 'Основная навигация', exact: true });
const fonts = () => page.evaluate(async () => { await document.fonts.load('21px "Material Symbols Rounded"'); await document.fonts.ready; });
async function capture(name, { compact = false, fixture = false } = {}) {
  await fonts();
  const state = await sidebar.evaluate(node => {
    const bounds = node.getBoundingClientRect();
    const visible = element => element.getClientRects().length > 0;
    return { width: innerWidth, height: innerHeight, sidebarWidth: bounds.width,
      background: getComputedStyle(node).backgroundImage,
      overflow: document.documentElement.scrollWidth > innerWidth + 1,
      sidebarOverflow: node.scrollWidth > node.clientWidth + 1,
      links: [...node.querySelectorAll('.main-nav a')].map(link => ({
        name: link.getAttribute('aria-label'), href: link.getAttribute('href'), active: link.classList.contains('active'),
        fontSize: parseFloat(getComputedStyle(link).fontSize), height: link.getBoundingClientRect().height,
        right: link.getBoundingClientRect().right, accessible: !!link.getAttribute('aria-label'),
      })),
      clipped: [...node.querySelectorAll('a > span, .main-nav app-icon span, .sidebar-footer > span')].filter(visible)
        .filter(element => element.scrollWidth > element.clientWidth + 2 || element.scrollHeight > element.clientHeight + 2)
        .map(element => element.textContent),
      badges: [...node.querySelectorAll('.inbox-count,.workshop-count')].filter(visible).map(badge => ({ text: badge.textContent, size: parseFloat(getComputedStyle(badge).fontSize) })),
    };
  });
  assert(state.background.includes('sidebar-landscape.svg'));
  assert.equal(state.overflow, false); assert.equal(state.sidebarOverflow, false); assert.deepEqual(state.clipped, []);
  assert(state.links.length >= 7 && state.links.every(link => link.accessible && link.fontSize >= 14));
  assert(state.links.every(link => link.right <= state.sidebarWidth + 1));
  assert(state.badges.every(badge => badge.size >= 12));
  if (compact) { assert.equal(state.sidebarWidth, 64); assert(state.links.every(link => link.height >= 44)); }
  checks.push({ name, fixture, ...state }); await page.screenshot({ path: join(output, name + '.png') });
}
try {
  const asset = await page.request.get(base + '/sidebar-landscape.svg'); assert(asset.ok());
  const digest = bytes => createHash('sha256').update(bytes).digest('hex');
  assert.equal(digest(await asset.body()), digest(await readFile('src/TodoGraph.WebApp/public/sidebar-landscape.svg')), 'Installed sidebar art is not the current source');
  const catalogResponse = await page.request.get(base + '/api/plugins'); assert(catalogResponse.ok());
  const catalog = await catalogResponse.json();
  const extraPages = catalog.plugins.filter(plugin => !plugin.ownerProjectId && plugin.contributions.some(contribution => contribution.slot === 'page'));
  await page.goto(base); await nav.getByRole('link', { name: 'Проекты', exact: true }).waitFor(); await fonts();
  for (const plugin of extraPages) await nav.getByRole('link', { name: plugin.name, exact: true }).waitFor();
  await page.waitForFunction(() => getComputedStyle(document.querySelector('.main-nav a.active')).backgroundColor === 'rgb(35, 87, 61)');
  const links = await nav.locator('a').evaluateAll(nodes => nodes.map(node => ({ name: node.getAttribute('aria-label')?.replace(/\d+/g, '#'), href: node.getAttribute('href') })));
  await capture('sidebar-wide');
  const plugins = nav.getByRole('link', { name: 'Плагины', exact: true });
  await plugins.focus(); await page.keyboard.press('Tab'); await page.keyboard.press('Shift+Tab');
  const focus = await plugins.evaluate(node => ({ focused: node === document.activeElement, style: getComputedStyle(node).outlineStyle, width: parseFloat(getComputedStyle(node).outlineWidth) }));
  assert(focus.focused && focus.style !== 'none' && focus.width >= 2); await capture('sidebar-keyboard-focus');
  await page.keyboard.press('Enter'); await page.waitForURL(base + '/plugins');
  await page.waitForFunction(() => document.querySelector('.main-nav a[href="/plugins"]')?.classList.contains('active'));
  await capture('sidebar-plugins-active');
  await nav.getByRole('link', { name: 'Проекты', exact: true }).click(); await page.waitForURL(base + '/');
  await page.evaluate(() => { document.documentElement.style.fontSize = '125%'; });
  await capture('sidebar-enlarged-text');
  await page.evaluate(() => { document.documentElement.style.fontSize = ''; });
  // Layout-only fixture: no plugin is installed and no data is persisted.
  await nav.evaluate(node => {
    const extra = node.querySelector('a').cloneNode(true); extra.dataset.sidebarFixture = 'true';
    extra.removeAttribute('class'); extra.setAttribute('aria-label', 'Длинное русское название раздела плагина');
    extra.querySelector(':scope > span').textContent = 'Длинное русское название раздела плагина'; node.append(extra);
  });
  await capture('sidebar-long-label-fixture', { fixture: true });
  await page.locator('[data-sidebar-fixture]').evaluate(node => node.remove());
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await capture('sidebar-narrow', { compact: true });
  await plugins.focus(); await page.keyboard.press('Enter'); await page.waitForURL(base + '/plugins');
  assert(await plugins.evaluate(node => node.classList.contains('active')));
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 1100, height: 500 } });
  await page.waitForFunction(() => innerHeight < 440); await nav.locator('a').last().scrollIntoViewIfNeeded();
  await capture('sidebar-short-window');
  await page.emulateMedia({ reducedMotion: 'reduce' });
  assert.equal(await plugins.evaluate(node => getComputedStyle(node).transitionDuration), '0s');
  await page.emulateMedia({ reducedMotion: 'no-preference' });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 1000);
  await nav.getByRole('link', { name: 'Проекты', exact: true }).click(); await page.waitForURL(base + '/');
  await sidebar.evaluate(node => { node.scrollTop = 0; }); await plugins.evaluate(node => node.blur());
  await page.mouse.move(800, 80);
  await page.waitForFunction(() => getComputedStyle(document.querySelector('.main-nav a[href="/plugins"]')).backgroundColor === 'rgba(0, 0, 0, 0)');
  const after = await nav.locator('a').evaluateAll(nodes => nodes.map(node => ({ name: node.getAttribute('aria-label')?.replace(/\d+/g, '#'), href: node.getAttribute('href') })));
  assert.deepEqual(after, links, 'Navigation items/routes changed');
  await capture('sidebar-current');
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, checks, focus, errors, writes, noNewPlugin: true, navigationPreserved: true }, null, 2));
  console.log('PASS installed sidebar concept: wide/narrow/short, keyboard navigation/focus, active route, enlarged text/long label, reduced motion; no writes. ' + output);
} catch (error) {
  await page.screenshot({ path: join(output, 'failure.png') });
  await writeFile(join(output, 'failure.json'), JSON.stringify({ error: error.message, checks, errors, writes }, null, 2)); throw error;
} finally { await browser.close(); }
