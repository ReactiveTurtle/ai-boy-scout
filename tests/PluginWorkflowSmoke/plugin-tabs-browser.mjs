import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, directory, folder] = process.argv.slice(2), output = resolve(folder);
assert(resolve(directory).startsWith(output + sep), 'Only isolated fixture directories'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [], checks = []; page.on('pageerror', error => errors.push(error.message));
let release; const delayed = new Promise(resolve => release = resolve);
page.on('request', request => { if (request.method() !== 'GET' && new URL(request.url()).pathname.startsWith('/api/')) writes.push(new URL(request.url()).pathname); });
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
const route = `/projects/${projectId}/worktree?${new URLSearchParams({ directory })}`;
const tab = title => page.getByRole('button', { name: title, exact: true });
const first = page.locator('tg-fixture-tab-first'), second = page.locator('tg-fixture-tab-second');
const selected = node => node.getByRole('textbox', { name: 'Черновик вкладки', exact: true });
async function geometry(name) {
  const result = await page.evaluate(() => {
    const buttons = [...document.querySelectorAll('.workspace-tabs button')].filter(node => node.getClientRects().length);
    return { width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      sizes: buttons.map(node => getComputedStyle(node).fontSize), clipped: buttons.filter(node => node.scrollWidth > node.clientWidth + 2).map(node => node.textContent) };
  });
  assert.equal(result.overflow, false); assert.deepEqual(result.clipped, []); assert(result.sizes.every(size => parseFloat(size) >= 14));
  checks.push({ name, ...result }); await page.screenshot({ path: join(output, name + '.png') });
}
try {
  await page.goto(base + route); await tab('Данные плагина').waitFor();
  assert.equal(await page.locator('tg-fixture-tab-foreign').count(), 0); assert.equal(await tab('Чужая вкладка').count(), 0, 'Foreign project tab leaked');
  assert.equal(await first.count(), 0, 'Tab code should mount only after explicit opening'); assert.equal(await second.count(), 0);
  let held = false;
  await context.route('**/fixture-tabs/assets/ui/main.js*', async route => { if (!held) { held = true; await delayed; } return route.continue(); });
  await tab('Данные плагина').click();
  await page.locator('app-plugin-slot[slot="worktree.tab"]').getByRole('status', { name: 'Загрузка интерфейса плагина', exact: true }).waitFor();
  await page.screenshot({ path: join(output, 'plugin-tabs-loading.png') }); release();
  await selected(first).fill('Не терять введённый текст при переходе');
  assert.equal(await tab('Данные плагина').getAttribute('aria-pressed'), 'true');
  assert.equal(new URL(page.url()).searchParams.get('tab'), 'plugin:fixture-tabs:tg-fixture-tab-first');
  assert.equal(await first.locator('.address').textContent(), projectId + ' · ' + directory);
  await first.evaluate(node => node.dispatchEvent(new CustomEvent('plugintabstatus', { detail: { busy: true, attention: true, count: 2 }, bubbles: true, composed: true })));
  await tab('Данные плагина').getByRole('status', { name: 'Выполняется действие плагина', exact: true }).waitFor();
  await tab('Длинная вкладка плагина с русским названием').click(); await selected(second).fill('Свой черновик второй вкладки');
  assert.equal(await first.isVisible(), false); assert.equal(await second.isVisible(), true);
  await tab('Данные плагина').getByLabel('Требует внимания', { exact: true }).waitFor();
  await first.evaluate(node => node.dispatchEvent(new CustomEvent('plugintabstatus', { detail: { busy: false, attention: false, count: 0 }, bubbles: true, composed: true })));
  await tab('Изменения').click(); await second.waitFor({ state: 'hidden' });
  await tab('Данные плагина').click(); assert.equal(await selected(first).inputValue(), 'Не терять введённый текст при переходе');
  assert.equal(await page.evaluate(() => globalThis.fixtureTabMounts['tg-fixture-tab-first']), 1, 'Switching tabs remounted the first contribution');
  await geometry('plugin-tabs-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); await geometry('plugin-tabs-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.reload(); await selected(first).waitFor(); assert.equal(await tab('Данные плагина').getAttribute('aria-pressed'), 'true', 'URL did not restore selected plugin tab');
  // Toggle only the isolated fixture package. Host must remove its code/content,
  // not keep an active legacy panel or quietly select another built-in section.
  const setEnabled = async enabled => {
    const response = await page.request.post(base + `/api/plugins/projects/${projectId}/fixture-tabs/enabled`, { data: { enabled } }); assert(response.ok());
    await page.evaluate(projectId => { const channel = new BroadcastChannel('todograph-project-plugins'); channel.postMessage(projectId); channel.close(); }, projectId);
  };
  await setEnabled(false);
  await page.getByText('Плагин отключён для этого проекта.', { exact: false }).waitFor(); assert.equal(await first.count(), 0, 'Disabled tab code remained mounted');
  assert.equal(await tab('Изменения').getAttribute('aria-pressed'), 'false', 'Disable silently substituted another section');
  await setEnabled(true); await selected(first).waitFor();
  let dropped = false;
  await context.route('**/fixture-tabs/assets/ui/main.js*', route => { if (!dropped) { dropped = true; return route.abort(); } return route.continue(); });
  await page.reload(); await page.getByRole('alert').filter({ hasText: 'не загрузился' }).waitFor();
  await page.getByRole('button', { name: 'Повторить загрузку интерфейса', exact: true }).click(); await selected(first).waitFor();
  assert.deepEqual(errors, []); assert.deepEqual(writes, [], 'Selecting tabs must not cause API writes');
  await writeFile(join(output, 'plugin-tabs-result.json'), JSON.stringify({ passed: true, checks, errors, writes,
    multipleTabs: true, lazyMount: true, draftPreserved: true, urlRestore: true, foreignScope: true, disabled: true, failedImportRetry: true }, null, 2));
  console.log('PASS visible Chrome generic plugin tabs: multiple tabs, scope/disable/retry, retained drafts, URL restore, wide/narrow. ' + output);
} catch (error) { await page.screenshot({ path: join(output, 'plugin-tabs-failure.png') }); await writeFile(join(output, 'plugin-tabs-failure.json'), JSON.stringify({ error: error.message, errors, writes, checks }, null, 2)); throw error; }
finally { release(); await browser.close(); }
