import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { mkdir, readFile, readdir, writeFile } from 'node:fs/promises';
import { resolve, join, dirname, extname, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
import { normalChrome } from '../BoyScoutPluginSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [uiDirectory, destination] = process.argv.slice(2), output = resolve(destination);
await mkdir(dirname(output), { recursive: true }); await mkdir(output, { recursive: false });
const web = resolve('src/TodoGraph.Api/wwwroot'), plugin = resolve(uiDirectory, 'git-worktrees/ui/main.js');
const projects = [{ id: '11111111-1111-1111-1111-111111111111', name: 'Альфа', fullPath: 'C:/pin-fixture/a' }, { id: '22222222-2222-2222-2222-222222222222', name: 'Бета — проект с длинным русским названием', fullPath: 'C:/pin-fixture/b' }, { id: '33333333-3333-3333-3333-333333333333', name: 'Гамма', fullPath: 'C:/pin-fixture/c' }];
const tree = (path, branch, main) => ({ path, branch, isMainWorktree: main, exists: true, locked: false, prunable: false, head: '0123456789', summary: { state: 'Ready', accessible: true, isDirty: false, changedFileCount: 0, ahead: 0, behind: 0, upstreamState: 'None', lastCommitAt: '2026-01-01T00:00:00Z' } });
const inventory = { repositoryPath: 'C:/pin-fixture', canOpenFolder: false, worktrees: [tree('C:/pin-fixture', 'main', true), tree('C:/pin-fixture/worktrees/alpha', 'alpha', false), tree('C:/pin-fixture/worktrees/zeta', 'длинная-русская-ветка-zeta', false)] };
const style = (await readdir(web)).find(file => /^styles.*\.css$/.test(file));
const writes = [], errors = [], checks = [], requests = [];
const server = createServer(async (request, response) => {
  try {
    const url = new URL(request.url, 'http://127.0.0.1'); const json = value => { response.setHeader('content-type', 'application/json'); response.end(JSON.stringify(value)); };
    if (request.method !== 'GET' && request.method !== 'HEAD') { writes.push(request.url); response.writeHead(405); response.end(); return; }
    if (url.pathname === '/api/projects') return json(projects);
    if (url.pathname === '/api/plugins') return json({ plugins: [], errors: [] });
    if (url.pathname === '/api/plugin-catalog') return json({ plugins: [], slots: ['repository.toolbar', 'repository.row-tags', 'repository.row-menu', 'repository.row-details', 'repository.row-actions'].map(id => ({ id, context: 'project', requiredContextFields: ['projectId'] })) });
    if (url.pathname.endsWith('/catalog')) return json({ loaded: true, observedAt: '2026-12-07T10:00:00Z', snapshot: inventory });
    if (url.pathname.endsWith('/sizes')) return json({ loaded: true, snapshot: { repositoryPath: inventory.repositoryPath, worktrees: inventory.worktrees.map(tree => ({ path: tree.path, bytes: 1024, observedAt: '2026-12-07T10:00:00Z' })) } });
    if (url.pathname.includes('removal-queue')) return json({ items: [] });
    if (url.pathname === '/worktree-fixture') {
      response.setHeader('content-type', 'text/html'); return response.end(`<!doctype html><html lang="ru"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><link rel="stylesheet" href="/${style}"></head><body style="padding:16px;margin:0"><main><h1>Проверка закрепления worktree</h1><tg-worktree-catalog></tg-worktree-catalog></main><script type="module">import '/candidate.js';const widget=document.querySelector('tg-worktree-catalog');widget.context={projectId:new URLSearchParams(location.search).get('project')||'${projects[0].id}',repositoryPath:'C:/pin-fixture',directory:'C:/pin-fixture',epoch:1};</script></body></html>`);
    }
    if (url.pathname.startsWith('/api/')) return json({ items: [], sourceErrors: [], errors: [] });
    const file = url.pathname === '/candidate.js' ? plugin : resolve(web, '.' + decodeURIComponent(url.pathname));
    if (file !== plugin && file !== web && !file.startsWith(web + sep)) { response.writeHead(403); response.end(); return; }
    let bytes, actual = file;
    try { bytes = await readFile(actual); } catch { actual = join(web, 'index.html'); bytes = await readFile(actual); }
    response.setHeader('content-type', ({ '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.woff2': 'font/woff2' })[extname(actual)] ?? 'application/octet-stream'); response.end(bytes);
  } catch (error) { response.writeHead(500); response.end(error.message); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve)); const base = `http://127.0.0.1:${server.address().port}`;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'));
let browser;
try {
  const normal = process.env.PIN_NORMAL_CHROME === 'true' ? await normalChrome(chromium, output) : null;
  const chromeOptions = { channel: 'chrome', headless: false, args: ['--start-maximized'], viewport: null, timeout: 15000 };
  let context = normal?.context ?? await chromium.launchPersistentContext(join(output, 'chrome-profile'), chromeOptions);
  browser = normal?.browser ?? context.browser();
  let page = normal?.page ?? context.pages()[0] ?? await context.newPage(); page.setDefaultTimeout(10000); page.on('pageerror', error => errors.push(error.message)); page.on('request', request => requests.push(request.url()));
  await page.goto(base, { waitUntil: 'domcontentloaded', timeout: 15000 });
  const projectRows = page.locator('.project-card'), projectPin = projectRows.filter({ hasText: projects[1].name }).locator('.pin-action');
  await projectPin.click(); assert.equal(await projectRows.first().getAttribute('data-project-id'), projects[1].id); assert.equal(await projectPin.getAttribute('aria-pressed'), 'true'); assert.equal(new URL(page.url()).pathname, '/');
  await projectPin.focus(); await page.keyboard.press('Space'); assert.equal(await projectRows.first().getAttribute('data-project-id'), projects[0].id); assert(await projectPin.evaluate(node => node === document.activeElement), 'Project focus lost on reorder');
  await projectPin.click(); await page.reload(); assert.equal(await projectRows.first().getAttribute('data-project-id'), projects[1].id); checks.push('real Angular project buttons: pin/unpin/keyboard/reload/no navigation');
  await screenshot('projects-wide'); await layout('projects-wide');
  const tab = await context.newPage(); await tab.goto(base, { waitUntil: 'domcontentloaded', timeout: 15000 });
  await tab.locator('.project-card').filter({ hasText: projects[1].name }).locator('.pin-action').click();
  await page.waitForFunction(id => document.querySelector('.project-card')?.dataset.projectId === id, projects[0].id); await tab.close(); checks.push('project cross-tab update');
  await projectPin.click();
  await page.evaluate(() => { window.savedSetItem = Storage.prototype.setItem; Storage.prototype.setItem = function(key, value) { if (key.startsWith('todograph.pins.')) throw new DOMException('Fixture quota', 'QuotaExceededError'); return window.savedSetItem.call(this, key, value); }; });
  await projectPin.click(); await page.getByRole('alert').filter({ hasText: 'Закрепление не подтверждено' }).waitFor(); assert.equal(await projectPin.getAttribute('aria-pressed'), 'true');
  await screenshot('projects-storage-error'); await page.evaluate(() => Storage.prototype.setItem = window.savedSetItem); await page.getByRole('button', { name: 'Перечитать закрепления', exact: true }).click(); await projectPin.click();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  const narrow = async () => { await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } }); await page.waitForFunction(() => innerWidth < 600); };
  await narrow(); await screenshot('projects-narrow'); await layout('projects-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.goto(base + '/worktree-fixture', { waitUntil: 'domcontentloaded', timeout: 15000 });
  const widget = page.locator('tg-worktree-catalog'), treeRows = widget.locator('.worktree-card'), pinnedTree = treeRows.filter({ hasText: 'длинная-русская-ветка-zeta' }), pin = pinnedTree.locator('.pin-action');
  await pin.click(); assert.equal(await treeRows.first().getAttribute('data-tree'), inventory.worktrees[2].path); assert.equal(await pin.getAttribute('aria-pressed'), 'true');
  await pin.focus(); await page.keyboard.press('Space'); assert.equal(await treeRows.first().getAttribute('data-tree'), inventory.worktrees[0].path); assert(await pin.evaluate(node => node === node.getRootNode().activeElement), 'Worktree focus lost');
  await pin.click(); await widget.getByRole('searchbox').fill('alpha'); assert.equal(await treeRows.count(), 1); await widget.getByRole('searchbox').fill(''); assert.equal(await treeRows.first().getAttribute('data-tree'), inventory.worktrees[2].path);
  await widget.getByRole('combobox', { name: 'Сортировка worktree' }).selectOption('branch-desc'); assert.equal(await treeRows.first().getAttribute('data-tree'), inventory.worktrees[2].path);
  await page.reload(); await pin.waitFor(); assert.equal(await treeRows.first().getAttribute('data-tree'), inventory.worktrees[2].path); checks.push('real Lit worktree buttons: pin/unpin/focus/filter/sort/reload');
  await screenshot('worktrees-wide'); await layout('worktrees-wide', widget);
  await page.goto(base + '/worktree-fixture?project=' + projects[1].id, { waitUntil: 'domcontentloaded', timeout: 15000 }); await pin.waitFor(); assert.equal(await pin.getAttribute('aria-pressed'), 'false');
  await page.goto(base + '/worktree-fixture', { waitUntil: 'domcontentloaded', timeout: 15000 }); await pin.waitFor(); assert.equal(await pin.getAttribute('aria-pressed'), 'true');
  await narrow(); await screenshot('worktrees-narrow'); await layout('worktrees-narrow', widget);
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await cdp.detach();
  if (!normal) {
    await page.goto(base, { waitUntil: 'domcontentloaded', timeout: 15000 });
    const savedPin = page.locator('.project-card').filter({ hasText: projects[1].name }).locator('.pin-action'); await savedPin.waitFor();
    if (await savedPin.getAttribute('aria-pressed') !== 'true') await savedPin.click();
    await context.close();
    context = await chromium.launchPersistentContext(join(output, 'chrome-profile'), chromeOptions); browser = context.browser(); page = context.pages()[0] ?? await context.newPage(); page.setDefaultTimeout(10000);
    await page.goto(base, { waitUntil: 'domcontentloaded', timeout: 15000 }); await page.locator('.project-card').first().waitFor();
    assert.equal(await page.locator('.project-card').first().getAttribute('data-project-id'), projects[1].id); await screenshot('projects-after-restart');
    await page.goto(base + '/worktree-fixture', { waitUntil: 'domcontentloaded', timeout: 15000 }); await page.locator('tg-worktree-catalog .pin-action').first().waitFor();
    assert.equal(await page.locator('tg-worktree-catalog .worktree-card').first().getAttribute('data-tree'), inventory.worktrees[2].path); await screenshot('worktrees-after-restart'); checks.push('real Chrome restart with the same owned disk profile retains both preferences');
  }
  assert.deepEqual(writes, [], 'Pin issued backend mutation'); assert.deepEqual(errors, []); checks.push('no Git/API writes, isolated project scope, wide/narrow');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, fixture: true, installed: false, checks, errors, writes }, null, 2));
  async function screenshot(name) { await page.screenshot({ path: join(output, name + '.png'), timeout: 5000 }); }
  async function layout(name, widget) {
    const result = await page.evaluate(() => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1 })); assert(!result.overflow, name + ': overflow');
    const buttons = widget ? widget.locator('.pin-action') : page.locator('.pin-action'); assert((await buttons.evaluateAll(nodes => nodes.map(node => parseFloat(getComputedStyle(node).fontSize)))).every(size => size >= 14), name + ': small text');
  }
  console.log('PASS visible Chrome pinned project/worktree UI, persistence, keyboard, filters, scope, storage error and wide/narrow.');
} catch (error) {
  for (const page of browser?.contexts().flatMap(context => context.pages()) ?? []) {
    try { await page.screenshot({ path: join(output, 'failure.png'), timeout: 5000 }); } catch { /* No invented screenshot if Chrome cannot capture. */ }
  }
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, error: error.message, errors, writes, requests, checks, pages: browser?.contexts().flatMap(context => context.pages()).map(page => page.url()) }, null, 2)); throw error;
} finally { await browser?.close(); await new Promise(resolve => server.close(resolve)); }
