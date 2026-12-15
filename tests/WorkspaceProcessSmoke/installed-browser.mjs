import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/workspace-process/installed'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [], layouts = [];
page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { if (new URL(request.url()).pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) writes.push(request.url()); });
await context.route('**/*', route => {
  const url = new URL(route.request().url());
  if (['http:', 'https:'].includes(url.protocol) && !['127.0.0.1', 'localhost'].includes(url.hostname)) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.abort();
  return route.continue();
});
try {
  const projects = await (await page.request.get(base + '/api/projects')).json(); let selected;
  for (const project of projects) {
    const inventory = await page.request.get(`${base}/api/projects/${project.id}/git/worktrees`); if (!inventory.ok()) continue;
    const tree = (await inventory.json()).worktrees.find(x => x.exists && !x.prunable);
    if (tree) { selected = { project, tree }; break; }
  }
  assert(selected, 'Readable installed repository');
  const { project, tree } = selected, query = new URLSearchParams({ directory: tree.path });
  const url = `${base}/api/projects/${project.id}/git/workspace?${query}`;
  const before = await (await page.request.get(url)).json();
  await page.goto(`${base}/projects/${project.id}/worktree?${query}`);
  await page.getByRole('button', { name: /^Работа и процессы/ }).click();
   const work = page.locator('app-worktree-work'); await work.waitFor({ state: 'attached' });
   await page.getByRole('button', { name: 'Контекст worktree', exact: true }).click();
  await page.waitForFunction(expected => document.querySelector('textarea[aria-label="Описание работы в worktree"]')?.value === expected, before.context?.description ?? '');
  assert.equal(await work.getByRole('textbox', { name: 'Описание работы в worktree' }).inputValue(), before.context?.description ?? '');
   const picker = page.getByRole('button', { name: 'Выбрать процесс', exact: true });
   if (await picker.count()) {
     await picker.click();
     await work.getByRole('combobox', { name: 'Процесс для worktree', exact: true }).waitFor();
     await work.getByRole('status', { name: 'Загрузка каталога процессов', exact: true }).waitFor({ state: 'hidden' });
   }
  for (const name of ['installed-workspace-wide', 'installed-workspace-narrow']) {
    if (name.endsWith('narrow')) {
      const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
      await page.waitForFunction(() => innerWidth < 650);
    }
    const layout = await work.evaluate(root => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
      clipped: [...root.querySelectorAll('button,label,h2,summary')].filter(x => x.getClientRects().length && (x.scrollWidth > x.clientWidth + 3 || x.scrollHeight > x.clientHeight + 3)).map(x => x.textContent),
      values: [...root.querySelectorAll('textarea,select')].filter(x => x.getClientRects().length).map(x => getComputedStyle(x).fontSize) }));
    assert(!layout.overflow); assert.deepEqual(layout.clipped, []); assert(layout.values.every(x => x === '16px'));
    layouts.push({ name, ...layout }); await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
  }
  const after = await (await page.request.get(url)).json(); assert.equal(after.context?.id, before.context?.id);
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(resolve(output, 'browser-result.json'), JSON.stringify({ passed: true, base, projectId: project.id, directory: tree.path, contextId: after.context?.id ?? null,
    scope: 'Installed read-only optional workspace/process controls; no process start or external reply', layouts, writes, errors }, null, 2));
  console.log('PASS installed visible Chrome: workspace optional context/process catalog, wide/narrow layout and 16px inputs; no API mutations, no context auto-creation. ' + output);
} finally { await browser.close(); }
