import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.argv[2] ?? 'http://127.0.0.1:5207';
const output = resolve(process.argv[3] ?? 'artifacts/session-manager-installed'); await mkdir(output, { recursive: true });
const expectedVersion = process.argv[4] ?? '0.2.2';
const catalogResponse = await fetch(base + '/api/plugins'); assert(catalogResponse.ok);
const catalog = await catalogResponse.json(); assert(catalog.plugins.some(item => item.id === 'session-manager' && item.version === expectedVersion && item.runtimeMode === 'isolated-v1' && !item.ownerProjectId));
const listResponse = await fetch(base + '/api/plugins/session-manager/chats?limit=20'); assert(listResponse.ok);
const listing = await listResponse.json(); assert(Array.isArray(listing.items));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const writes = [], errors = [];
try {
  const context = await browser.newContext({ viewport: null });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/session-manager');
  const panel = page.locator('tg-session-manager');
  await page.waitForFunction(() => { const panel = document.querySelector('tg-session-manager'); return panel?.items !== null && !panel?.listLoading; });
  assert.equal(await panel.evaluate(node => node.listError), '');
  await page.screenshot({ path: join(output, 'installed-list-wide.png') });
  const actual = await panel.evaluate(node => node.items.map(item => ({ chatId: item.chatId, state: item.state })));
  const available = actual.find(item => !['Unavailable', 'Missing'].includes(item.state)); let messagesChecked = false;
  if (available) {
    await panel.locator(`[data-chat-id="${available.chatId}"]`).click();
    await page.waitForFunction(() => { const panel = document.querySelector('tg-session-manager'); return !panel.messagesLoading && (panel.transcript !== null || panel.messagesError); });
    assert.equal(await panel.evaluate(node => node.messagesError), ''); messagesChecked = true;
    await page.screenshot({ path: join(output, 'installed-history-wide.png') });
  } else if (actual.length === 0) await panel.getByText('Зарегистрированных сессий пока нет', { exact: true }).waitFor();
  const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
  await page.waitForFunction(() => innerWidth < 600);
  assert(await panel.evaluate(node => parseFloat(getComputedStyle(node.shadowRoot.querySelector('input')).fontSize) === 16));
  assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
  await page.screenshot({ path: join(output, 'installed-narrow.png') });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await cdp.detach();
  await page.waitForFunction(() => innerWidth > 900); await page.screenshot({ path: join(output, 'installed-final.png') });
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  // No prompts or new sessions are created even when the actual catalog is empty.
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installedReadOnly: true, rows: actual.length, messagesChecked, writes, errors }, null, 2));
  console.log('PASS installed actual DLL/UI, registry list and ' + (messagesChecked ? 'sampled native history' : 'empty/unavailable catalog (history not checked)') + ', visible Chrome wide/narrow, no API writes. ' + output);
} finally { await browser.close(); }
