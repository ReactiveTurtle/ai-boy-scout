import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, directory, evidence] = process.argv.slice(2);
assert(new URL(base).hostname === '127.0.0.1' && new URL(base).port !== '5207', 'Owned fixture only.');
const output = resolve(evidence, 'links-browser'); await mkdir(output);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized', '--host-resolver-rules=MAP travelline 127.0.0.1'] });
const errors = [], navigations = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  let allowedUrl;
  await context.route('**/*', route => new URL(route.request().url()).origin === base || route.request().url() === allowedUrl && route.request().method() === 'GET' ? route.continue() : route.abort());
  const page = await context.newPage(); page.setDefaultTimeout(30000); page.on('pageerror', error => errors.push(error.message));
  const url = `${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`;
  await page.goto(url, { waitUntil: 'domcontentloaded' });
  const widget = page.locator('tg-application-launch'), card = widget.getByRole('article', { name: 'Компонент Tools', exact: true });
  await card.getByRole('button', { name: 'Запустить Tools', exact: true }).click();
  const link = card.getByRole('link', { name: /Открыть ServiceManagement/ }); await link.waitFor();
  const state = await widget.evaluate(node => node.state), service = state.services.find(service => service.name === 'Tools');
  allowedUrl = `http://travelline:${service.ports[0].port}/secure/servicemanagement/`;
  assert.equal(await link.getAttribute('href'), allowedUrl); assert.equal(await link.getAttribute('target'), '_blank');
  assert.equal(await link.getAttribute('rel'), 'noopener noreferrer');
  assert.equal(context.pages().length, 1, 'Link must not open automatically.');
  await link.focus(); await page.keyboard.press('Tab'); await page.keyboard.press('Shift+Tab');
  assert(await link.evaluate(node => node.matches(':focus-visible')));
  await card.scrollIntoViewIfNeeded(); await page.screenshot({ path: join(output, 'direct-link-wide.png'), fullPage: true });
  const originalUrl = page.url(), popupEvent = context.waitForEvent('page'); await link.click(); const popup = await popupEvent;
  await popup.waitForLoadState('domcontentloaded'); assert.equal(await popup.locator('body').textContent(), 'owned-fixture-ServiceManagement');
  navigations.push(popup.url()); await popup.close(); assert.equal(page.url(), originalUrl);
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
  await page.waitForFunction(() => innerWidth < 700); await link.scrollIntoViewIfNeeded();
  assert.equal(await link.getAttribute('href'), allowedUrl);
  const geometry = await link.evaluate(node => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1, size: getComputedStyle(node).fontSize }));
  assert(!geometry.overflow && parseFloat(geometry.size) >= 14);
  await page.screenshot({ path: join(output, 'direct-link-narrow.png'), fullPage: true });
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, actualPluginNativeHttp: true, installed: false, realServiceManagementStarted: false,
    explicitLink: allowedUrl, opensOnlyAfterClick: true, originalPagePreserved: true, navigations, geometry, errors }, null, 2));
} finally { await browser.close(); }
