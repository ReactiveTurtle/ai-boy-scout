import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/worktree-preferences'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [], checks = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/api/**', route => {
  if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
  writes.push(route.request().url()); return route.abort();
});
const create = page.getByRole('button', { name: 'Создать worktree', exact: true });
async function geometry(name, scale = 1) {
  const result = await page.evaluate(() => {
    const header = document.querySelector('.catalog-heading').getBoundingClientRect();
    const toolbar = document.querySelector('.catalog-toolbar').getBoundingClientRect();
    const button = document.querySelector('tg-worktree-create').shadowRoot.querySelector('.create-worktree');
    const bounds = button.getBoundingClientRect();
    const controls = [...document.querySelectorAll('.catalog-toolbar input,.catalog-toolbar select,.catalog-toolbar button'), button];
    return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      headerGap: toolbar.top - header.bottom, buttonHeight: bounds.height, buttonTextSize: parseFloat(getComputedStyle(button).fontSize), buttonBackground: getComputedStyle(button).backgroundColor, buttonColor: getComputedStyle(button).color,
      sizes: [...document.querySelectorAll('.catalog-toolbar input,.catalog-toolbar select')].map(node => parseFloat(getComputedStyle(node).fontSize)),
      clipped: controls.filter(node => { const rect = node.getBoundingClientRect(); return rect.left < 0 || rect.right > innerWidth + 1 || node.tagName === 'BUTTON' && (node.scrollWidth > node.clientWidth + 1 || node.scrollHeight > node.clientHeight + 1); }).map(node => node.getAttribute('aria-label') ?? node.textContent),
      actionInHeader: bounds.top >= header.top && bounds.bottom <= header.bottom + 1,
      overlap: controls.some((left, i) => controls.slice(i + 1).some(right => { const a = left.getBoundingClientRect(), b = right.getBoundingClientRect(); return Math.min(a.right, b.right) - Math.max(a.left, b.left) > 1 && Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 1; })) };
  });
  assert.equal(result.overflow, false, name); assert.deepEqual(result.clipped, [], name); assert.equal(result.overlap, false, name);
  assert(result.headerGap >= 16, name); assert(result.buttonHeight >= 44, name); assert(result.buttonTextSize >= 14 * scale, name);
  assert.equal(result.buttonColor, 'rgb(255, 255, 255)', name); assert.equal(result.buttonBackground, 'rgb(36, 107, 69)', name);
  assert(result.actionInHeader, name); assert(result.sizes.every(size => size === 16 * scale), name);
  await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true }); checks.push({ name, ...result });
}
try {
  const projects = await (await page.request.get(base + '/api/projects')).json(); assert(projects.length);
  await page.goto(`${base}/projects/${projects[0].id}`); await create.waitFor();
  await page.waitForFunction(() => document.querySelector('section[aria-labelledby="worktrees-heading"]')?.getAttribute('aria-busy') === 'false', null, { timeout: 120000 });
  await geometry('catalog-actions-wide');
  await create.focus(); await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog', { name: 'Создание worktree' }); await dialog.waitFor();
  await page.keyboard.press('Escape'); await dialog.waitFor({ state: 'hidden' });
  assert(await create.evaluate(node => node.getRootNode().activeElement === node), 'Native dialog restores keyboard focus');
  await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await geometry('catalog-actions-125', 1.25);
  await page.evaluate(() => document.documentElement.style.fontSize = '');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 650); await geometry('catalog-actions-narrow');
  // Presentation-only stress case; the production button label remains unchanged.
  await create.evaluate(node => node.lastChild.textContent = 'Создать дополнительную рабочую копию репозитория');
  await geometry('catalog-actions-long-label');
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(resolve(output, 'layout-result.json'), JSON.stringify({ passed: true, checks, errors, writes, dialog: 'opened by keyboard and closed without submission', longLabelFixture: true }, null, 2));
  console.log('PASS installed create-worktree action spacing, visible Chrome wide/narrow/125%, dialog keyboard and long Russian label. ' + output);
} finally { await browser.close(); }
