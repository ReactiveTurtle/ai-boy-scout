import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile, readdir, access } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { verifyWorkshopLayout } from './layout.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/plugin-workshop/installed-native-' + Date.now()); await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); assert(response.headers.get('content-type')?.includes('application/json'), `${path}: expected JSON, not SPA fallback`); return response.json(); }
const catalog = await get('/api/plugins'); assert(!catalog.plugins.some(item => item.id === 'plugin-workshop'), 'Retired plugin must not remain active');
await assert.rejects(access(resolve('artifacts/todo-graph/plugins/plugin-workshop')), 'Retired package remains in active plugin directory');
const hash = data => createHash('sha256').update(data).digest('hex'), identity = {};
for (const [name, source] of [['TodoGraph.Module.dll', 'src/TodoGraph.Api/bin/Release/net10.0/TodoGraph.Module.dll'], ['wwwroot/index.html', 'src/TodoGraph.Api/wwwroot/index.html']]) {
  const expected = hash(await readFile(resolve(source))), actual = hash(await readFile(resolve('artifacts/todo-graph', name)));
  assert.equal(actual, expected, 'Installed native module/UI mismatch: ' + name); identity[name] = actual;
}
const backups = [];
if (process.argv.includes('--expect-migration')) {
  for (const folder of await readdir(resolve('artifacts/workshop-migration'))) {
    const path = resolve('artifacts/workshop-migration', folder, 'plugin-workshop');
    const manifest = JSON.parse(await readFile(join(path, 'plugin.json'), 'utf8'));
    if (manifest.id !== 'plugin-workshop') continue;
    const source = resolve('artifacts/plugin-workshop-packages/plugin-workshop');
    for (const file of ['plugin.json', 'PluginWorkshop.Plugin.dll', 'ui/main.js']) assert.equal(hash(await readFile(join(path, file))), hash(await readFile(join(source, file))), 'Retired backup differs from the explicitly installed package');
    backups.push(path);
  }
  assert(backups.length, 'No retained workshop package backup');
}
const projects = await get('/api/projects'); assert(projects.length);
const selected = projects[0], settings = await get(`/api/plugins/projects/${selected.id}`);
const api = '/api/workshop/chats', started = performance.now(), before = await get(api), listMilliseconds = Math.round(performance.now() - started);
assert(Array.isArray(before.items));
assert(before.owners.some(owner => owner.id === 'todograph' && owner.directory && !owner.error), 'Explicit TodoGraph source context must be configured by the standard runner');
const attention = await get('/api/workshop/attention');
assert(Array.isArray(attention.items) && Array.isArray(attention.errors), 'Installed host must publish the same attention contract as UI');
assert.deepEqual(attention.errors, [], 'Installed attention sources must be available');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const writes = [], errors = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(45000);
  page.on('pageerror', error => errors.push(error.message));
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url()); if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  await page.goto(base + '/extensions/plugin-workshop'); await page.waitForURL(base + '/workshop');
  await page.getByRole('link', { name: 'Мастерская', exact: true }).waitFor();
  await page.locator('.workshop-link.active').waitFor();
  const widget = page.locator('app-workshop-page');
  await widget.locator('.chat-list').waitFor();
  await page.waitForFunction(() => document.querySelector('app-workshop-page .workspace')?.getAttribute('aria-busy') === 'false');
  await page.waitForFunction(() => document.querySelector('#workshop-attention-description')?.textContent.includes('Чатов, требующих внимания:'));
  assert.equal(await widget.locator('.attention-error').count(), 0, 'Installed API/UI do not show a compatibility error');
  assert.equal(await widget.getByRole('alert').count(), 0);
  assert.equal(await widget.locator('.chat-item').count(), before.items.length);
  assert.equal(await widget.getByRole('button', { name: 'Новый чат', exact: true }).isEnabled(), true);
  assert.equal(await widget.getByRole('button', { name: 'Начать новый чат', exact: true }).isEnabled(), true);
  assert.equal(await widget.getByText('Технический ID', { exact: true }).count(), 0);
  assert.equal(await widget.locator('.filters,.owner-label,.directory').count(), 0, 'Chats are always common');
  assert.equal(await widget.getByRole('checkbox').count(), 0);
  async function capture(name) {
    const geometry = await widget.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
      fields: [...node.querySelectorAll('select,input,textarea')].map(item => getComputedStyle(item).fontSize),
      clipped: [...node.querySelectorAll('button')].filter(item => item.getClientRects().length && (item.scrollWidth > item.clientWidth + 3 || item.scrollHeight > item.clientHeight + 3)).map(item => item.textContent) }));
    assert.equal(geometry.overflow, false); assert.deepEqual(geometry.clipped, []); assert(geometry.fields.every(size => size === '16px'));
    // App shell owns scrolling; capture the actual visible window, not a synthetic
    // full-document canvas extending below the fixed shell on narrow screens.
    checks.push({ name, ...geometry }); await page.screenshot({ path: join(output, name + '.png'), fullPage: false });
  }
  await capture('installed-native-workshop-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650); await capture('installed-native-workshop-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  if (before.items.length) {
    await widget.locator('.chat-item').first().click();
    await widget.getByRole('region', { name: 'Чат мастерской', exact: true }).waitFor();
    await widget.getByRole('textbox', { name: 'Сообщение мастерской', exact: true }).waitFor();
    assert.equal(await widget.getByRole('combobox', { name: 'Принадлежность нового чата', exact: true }).count(), 0);
    assert.equal(await widget.getByText('Контекст определяет агент', { exact: false }).count(), 0);
    await capture('installed-native-chat-wide');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 900 } });
    await page.waitForFunction(() => innerWidth < 650); await capture('installed-native-chat-narrow');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    if (process.argv.includes('--layout')) await verifyWorkshopLayout(page, context, output, checks);
  }
  const immutable = catalog => catalog.items.map(chat => ({ id: chat.id, projectId: chat.projectId, directory: chat.directory, title: chat.title, createdAt: chat.createdAt }));
  assert.deepEqual(writes, []); assert.deepEqual(errors, []); assert.deepEqual(immutable(await get(api)), immutable(before)); assert.deepEqual(await get(`/api/plugins/projects/${selected.id}`), settings);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, native: true, retiredPluginAbsent: true, backups, identity, attention, projectId: selected.id, historyCount: before.items.length, listMilliseconds, owners: before.owners, readOnly: true, writes, errors, checks }, null, 2));
  console.log('PASS installed NATIVE workshop: platform module/UI identity, native navigation/chat list, no workshop plugin, retained migration backup, visible Chrome wide/narrow; no mutations/history/settings changes. ' + output);
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png'), fullPage: true }).catch(() => {});
  throw error;
} finally { await browser.close(); }
