import assert from 'node:assert/strict';
import { readFile, writeFile, appendFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [playwright, directory, base = 'http://127.0.0.1:5207'] = process.argv.slice(2);
const output = resolve(directory), before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
const step = name => appendFile(join(output, 'installed-browser-steps.log'), new Date().toISOString() + ' ' + name + '\n');
const catalogResponse = await fetch(base + '/api/workshop/chats', { signal: AbortSignal.timeout(45000) }); assert(catalogResponse.ok);
const catalog = await catalogResponse.json();
const chat = catalog.items.find(chat => before.snapshots.some(old => old.id === chat.id && old.projectId === chat.projectId && old.turns.length) && !['Queued', 'CreatingChat', 'Running', 'Uncertain', 'Unconfirmed'].includes(chat.status));
assert(chat, 'Requires an original inactive conversation; never creates one.');
const old = before.snapshots.find(item => item.id === chat.id && item.projectId === chat.projectId);
const { chromium } = await import(pathToFileURL(playwright)); await step('Launching visible Chrome');
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
await step('Chrome launched');
const writes = [], errors = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null }); await step('Context created');
  await context.addInitScript(chat => { sessionStorage.setItem('todograph:workshop:owner', chat.projectId); sessionStorage.setItem(`todograph:plugin-workshop:v1:${chat.projectId}:selected`, chat.id); }, chat);
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(45000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/workshop'); await step('Workshop opened');
  const panel = page.getByRole('region', { name: 'Чат мастерской', exact: true });
  // section[aria-label] is a named region; selectors remain scoped to the real installed chat.
  await panel.waitFor();
  const expected = old.turns.map(turn => turn.input.text).filter(Boolean);
  await page.waitForFunction(count => document.querySelectorAll('.chat-panel .message.user').length >= count, old.turns.length);
  assert.deepEqual((await panel.locator('.message.user > p').allTextContents()).slice(0, expected.length), expected);
  async function capture(label) {
    await panel.locator('.transcript').scrollIntoViewIfNeeded();
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1);
    assert(!overflow); checks.push({ label, overflow, originalTurns: old.turns.length });
    await page.screenshot({ path: join(output, label + '.png') }); await step(label + ' captured');
  }
  await capture('installed-history-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } }); await page.waitForFunction(() => innerWidth < 650);
  await capture('installed-history-narrow');
  await page.reload(); await panel.waitFor();
  await page.waitForFunction(count => document.querySelectorAll('.chat-panel .message.user').length >= count, old.turns.length);
  assert.deepEqual((await panel.locator('.message.user > p').allTextContents()).slice(0, expected.length), expected);
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'installed-browser-result.json'), JSON.stringify({ passed: true, target: 'installed', checks, writes, errors, chatId: chat.id }, null, 2));
  console.log('PASS installed visible Chrome: original history, wide/narrow/reload, no production API writes. ' + output);
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'installed-browser-failure.png') }).catch(() => {});
  throw error;
} finally { await browser.close(); }
