import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const before = process.argv.includes('--before');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve(process.env.REMARKS_UI_OUTPUT ?? resolve('artifacts/remarks-ui', before ? 'before' : 'installed'));
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA,
  'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage(); page.setDefaultTimeout(45000);
const errors = [], writes = [], checks = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
  // This read-only POST supplies line evidence; it does not create remarks or run AI.
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method()) && !url.pathname.endsWith('/line-sources')) {
    writes.push(url.pathname); return route.abort();
  }
  return route.continue();
});
async function geometry(name, scale = 1) {
  const result = await page.locator('.remarks').evaluate(root => {
    const visible = node => !!node.getClientRects().length;
    const controls = [...root.querySelectorAll('button,select,textarea,summary')].filter(visible);
    const toolbar = root.querySelector('.review-toolbar'), empty = root.querySelector('.remarks-empty');
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1,
      toolbarHeight: toolbar.getBoundingClientRect().height,
      toolbarLabels: [...toolbar.querySelectorAll('label')].map(node => ({ display: getComputedStyle(node).display, text: node.querySelector('span').textContent })),
      emptyHeight: empty?.getBoundingClientRect().height ?? null,
      emptyDirection: empty ? getComputedStyle(empty).flexDirection : null,
      clipped: controls.filter(node => node.scrollWidth > node.clientWidth + 3 || node.scrollHeight > node.clientHeight + 3).map(node => node.textContent.trim()),
      inputs: [...root.querySelectorAll('select,textarea')].filter(visible).map(node => getComputedStyle(node).fontSize),
      buttons: [...root.querySelectorAll('button')].filter(visible).map(node => getComputedStyle(node).fontSize) };
  });
  await page.screenshot({ path: resolve(output, `${name}.png`), fullPage: true });
  if (!before) {
    assert.equal(result.overflow, false, name); assert.deepEqual(result.clipped, [], name);
    assert(result.inputs.every(size => size === `${16 * scale}px`), JSON.stringify(result));
    assert(result.buttons.every(size => parseFloat(size) >= 14 * scale), JSON.stringify(result));
    if (result.emptyHeight !== null) assert.equal(result.emptyDirection, name === 'remarks-narrow' ? 'column' : 'row', name);
  }
  checks.push({ name, ...result });
}
try {
  const projects = await (await page.request.get(`${base}/api/projects`)).json();
  let selected, foundOpen = false;
  for (const project of projects) {
    const response = await page.request.get(`${base}/api/projects/${project.id}/git/worktrees`);
    if (!response.ok()) continue;
    const inventory = await response.json();
    for (const tree of inventory.worktrees.filter(tree => tree.exists && !tree.prunable)) {
      const response = await page.request.get(`${base}/api/projects/${project.id}/git/review/comments?${new URLSearchParams({ directory: tree.path })}`);
      if (!response.ok()) continue;
      const remarks = await response.json();
      selected ??= { projectId: project.id, directory: tree.path };
      if (remarks.items.some(item => !item.resolved)) { selected = { projectId: project.id, directory: tree.path }; foundOpen = true; break; }
    }
    if (foundOpen) break;
  }
  assert(selected, 'A registered worktree is required');
  await page.goto(`${base}/projects/${selected.projectId}/worktree?${new URLSearchParams({ directory: selected.directory, tab: 'comments' })}`);
  const nav = page.getByRole('navigation', { name: 'Разделы рабочей копии', exact: true });
  await nav.getByRole('button', { name: /^Замечания/ }).click();
  await page.waitForFunction(() => document.querySelector('.header-actions button[aria-label="Обновить"]')?.disabled === false);
  await page.waitForFunction(() => document.querySelector('.remarks')?.getAttribute('aria-busy') === 'false');
  await page.waitForFunction(() => !document.querySelector('.processing-controls [aria-label="Читаем модели ревью"]'));
  await geometry('remarks-wide');
  if (!before) {
    await page.getByRole('button', { name: 'Обработать все открытые локальные замечания', exact: true }).waitFor();
    const card = page.locator('.remarks .remark').first();
    if (await card.count()) {
      await card.getByRole('button', { name: 'Закрыть замечание', exact: true }).waitFor();
      assert.equal(await card.locator('.remark-disclosure').count(), 0);
      await page.screenshot({ path: resolve(output, 'remarks-inline.png'), fullPage: true });
    } else {
      await page.locator('.remarks-empty').waitFor();
    }
    await page.getByRole('combobox', { name: 'Фильтр замечаний', exact: true }).selectOption('resolved');
    await page.screenshot({ path: resolve(output, 'remarks-resolved.png'), fullPage: true });
    await page.getByRole('combobox', { name: 'Фильтр замечаний', exact: true }).selectOption('open');
    const lastSuccess = await page.locator('.remarks .review-info .review-updated time').getAttribute('datetime');
    let release, admitted, completed;
    const gate = new Promise(resolve => release = resolve), captured = new Promise(resolve => admitted = resolve), handled = new Promise(resolve => completed = resolve);
    await page.route('**/git/review/comments?*', async route => { admitted(); await gate; await route.continue(); completed(); });
    await page.getByRole('button', { name: 'Обновить замечания', exact: true }).click(); await captured;
    assert.equal(await page.getByRole('status', { name: 'Читаем замечания', exact: true }).count(), 0);
    assert.equal(await page.locator('.remarks').getAttribute('aria-busy'), 'false');
    assert.equal(await page.locator('.remarks .review-info .review-updated time').getAttribute('datetime'), lastSuccess);
    await page.screenshot({ path: resolve(output, 'remarks-loading.png'), fullPage: true });
    release(); await handled; await page.unroute('**/git/review/comments?*');
    await page.waitForFunction(old => document.querySelector('.remarks .review-info .review-updated time')?.getAttribute('datetime') !== old, lastSuccess);
    await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await geometry('remarks-125', 1.25);
    await page.evaluate(() => document.documentElement.style.fontSize = '');
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
    await page.waitForFunction(() => innerWidth <= 650); await geometry('remarks-narrow');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await page.waitForFunction(() => innerWidth > 700); await geometry('remarks-final');
    await page.locator('.remarks').evaluate(node => node.scrollIntoView({ block: 'start' }));
    await page.screenshot({ path: resolve(output, 'remarks-current.png') });
  }
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(resolve(output, 'result.json'), JSON.stringify({ passed: true, before, selected, checks, errors, writes }, null, 2));
  console.log(`PASS read-only visible Chrome remarks UI: ${output}`);
} catch (error) { await page.screenshot({ path: resolve(output, 'failure.png'), fullPage: true }).catch(() => {}); throw error; }
finally { await browser.close(); }
