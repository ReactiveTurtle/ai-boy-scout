import assert from 'node:assert/strict';
import { mkdir, writeFile, readFile, appendFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { inspectImageCards, addLongImageCards, removeLongImageCards } from './image-card-layout.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [playwright, base = 'http://127.0.0.1:5207'] = process.argv.slice(2).filter(value => value !== '--candidate-ui');
const candidate = process.argv.includes('--candidate-ui');
if (!playwright) throw new Error('Pass the existing Playwright module path explicitly.');
const output = resolve('artifacts/plugin-workshop/' + (candidate ? 'image-card-candidate-' : 'images-installed-') + Date.now()); await mkdir(output, { recursive: true });
const step = name => appendFile(join(output, 'steps.log'), new Date().toISOString() + ' ' + name + '\n');
await step('Requesting workshop catalogue');
const response = await fetch(base + '/api/workshop/chats', { signal: AbortSignal.timeout(15000) }); assert(response.ok);
const catalog = await response.json();
await step('Catalogue received');
const inactive = chat => !['Queued', 'CreatingChat', 'Running', 'Uncertain', 'Unconfirmed'].includes(chat.status);
const chat = catalog.items.find(chat => chat.title === 'Новый чат' && inactive(chat)) ?? catalog.items.find(inactive);
assert(chat, 'An existing inactive conversation is required; this read-only check never creates one.');
const path = `/api/workshop/projects/${chat.projectId}/chats/${chat.id}`;
const before = await (await fetch(base + path, { signal: AbortSignal.timeout(15000) })).json();
await step('Existing inactive chat received');
const identity = {}, fingerprint = async file => createHash('sha256').update(await readFile(file)).digest('hex');
for (const file of ['TodoGraph.Module.dll', 'wwwroot/index.html']) identity[file] = await fingerprint(resolve('artifacts/todo-graph', file));
const { chromium } = await import(pathToFileURL(playwright));
await step('Launching visible Chrome');
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
await step('Chrome launched');
const writes = [], errors = [], checks = [], cardChecks = [];
try {
  const context = await browser.newContext({ viewport: null }); await step('Browser context created');
  await context.grantPermissions(['clipboard-read', 'clipboard-write']); await step('Clipboard permission granted');
  await context.addInitScript(({ projectId, id }) => {
    sessionStorage.setItem('todograph:workshop:owner', projectId);
    sessionStorage.setItem(`todograph:plugin-workshop:v1:${projectId}:selected`, id);
  }, chat);
  const page = await context.newPage(); page.setDefaultTimeout(30000); page.on('pageerror', error => errors.push(error.message));
  await step('Page created');
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    if (candidate && url.pathname === '/workshop') return route.fulfill({ path: resolve('src/TodoGraph.Api/wwwroot/index.html'), contentType: 'text/html' });
    if (candidate && /\.(js|css)$/.test(url.pathname)) {
      const root = resolve('src/TodoGraph.Api/wwwroot'), file = resolve(root, '.' + url.pathname);
      assert(file.startsWith(root + '/') || file.startsWith(root + '\\'), 'Owned candidate UI files only');
      return route.fulfill({ path: file, contentType: url.pathname.endsWith('.js') ? 'text/javascript' : 'text/css' });
    }
    return route.continue();
  });
  await page.goto(base + '/workshop');
  await step('Workshop page opened');
  const widget = page.locator('app-workshop-page'), text = widget.getByRole('textbox', { name: 'Сообщение мастерской', exact: true }); await text.waitFor();
  await page.waitForFunction(() => !document.querySelector('[aria-label="Сохранение и восстановление изображений"]'));
  const model = widget.getByRole('combobox', { name: 'Модель мастерской', exact: true });
  if (!(await model.inputValue())) {
    const value = await model.locator('option').nth(1).getAttribute('value'); assert(value); await model.selectOption(value);
  }
  await text.fill('Проверка вставки картинки — черновик, не отправлять.');
  await page.bringToFront();
  await page.waitForFunction(() => document.hasFocus(), undefined, { timeout: 10000 });
  await page.evaluate(async () => {
    const canvas = document.createElement('canvas'); canvas.width = 480; canvas.height = 240;
    const ctx = canvas.getContext('2d'); ctx.fillStyle = '#e5f5ee'; ctx.fillRect(0, 0, 480, 240); ctx.fillStyle = '#176f51';
    ctx.fillRect(24, 24, 432, 12); ctx.font = '26px sans-serif'; ctx.fillText('Изображение из буфера', 24, 92);
    ctx.fillStyle = '#3d5750'; ctx.font = '18px sans-serif'; ctx.fillText('Проверочный файл · без отправки', 24, 138);
    const blob = await new Promise(resolve => canvas.toBlob(resolve, 'image/png'));
    await Promise.race([
      navigator.clipboard.write([new ClipboardItem({ 'image/png': blob })]),
      new Promise((_, reject) => setTimeout(() => reject(new Error('Chrome clipboard write did not complete in 10 seconds')), 10000)),
    ]);
  });
  await text.focus(); await text.press('Control+V');
  const remove = widget.getByRole('button', { name: 'Удалить изображение image.png', exact: true }); await remove.waitFor();
  await page.waitForFunction(() => !document.querySelector('[aria-label="Сохранение и восстановление изображений"]'));
  cardChecks.push({ label: 'clipboard', cards: await inspectImageCards(widget) });
  await step('Clipboard image card and real size verified');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  async function capture(label) {
    const geometry = await widget.evaluate(node => ({
      overflow: document.documentElement.scrollWidth > innerWidth + 1,
      modelAboveChat: node.querySelector('.model-toolbar').getBoundingClientRect().bottom <= node.querySelector('.chat-body').getBoundingClientRect().top + 2,
      fields: [...node.querySelectorAll('textarea,select')].map(field => getComputedStyle(field).fontSize),
      clipped: [...node.querySelectorAll('button')].filter(button => button.getClientRects().length && button.scrollWidth > button.clientWidth + 3).map(button => button.textContent),
    }));
    assert(!geometry.overflow); assert(geometry.modelAboveChat); assert(geometry.fields.every(size => size === '16px')); assert.deepEqual(geometry.clipped, []);
    checks.push({ label, ...geometry }); await page.screenshot({ path: join(output, label + '.png'), fullPage: false });
  }
  await page.evaluate(() => document.querySelector('.page-host').scrollTo(0, 0)); await capture('installed-images-wide');
  await page.reload(); await remove.waitFor(); assert.equal(await text.inputValue(), 'Проверка вставки картинки — черновик, не отправлять.');
  cardChecks.push({ label: 'reload', cards: await inspectImageCards(widget) });
  const longName = await addLongImageCards(widget, page);
  await step('Multiple cards and known byte sizes verified');
  await capture('image-cards-multiple-wide');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } }); await page.waitForFunction(() => innerWidth < 650);
  await model.scrollIntoViewIfNeeded(); await capture('installed-images-toolbar-narrow');
  const longRemove = widget.getByRole('button', { name: 'Удалить изображение ' + longName, exact: true });
  await longRemove.scrollIntoViewIfNeeded(); cardChecks.push({ label: 'long-narrow', cards: await inspectImageCards(widget) });
  await capture('image-cards-long-narrow');
  await removeLongImageCards(widget, page, longName);
  await step('Narrow long-name layout and keyboard removal verified');
  await text.scrollIntoViewIfNeeded(); await capture('installed-images-draft-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.evaluate(() => document.querySelector('.page-host').scrollTo(0, 0)); await capture('installed-images-final');
  await remove.click(); await text.fill('');
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  const after = await (await fetch(base + path, { signal: AbortSignal.timeout(15000) })).json(); assert.deepEqual(after.turns, before.turns, 'Installed history is never modified');
  for (const [file, hash] of Object.entries(identity)) assert.equal(await fingerprint(resolve('artifacts/todo-graph', file)), hash, 'Installed package stayed unchanged throughout this check');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, target: candidate ? 'candidate-ui + installed read-only API' : 'installed', readOnly: true, writes, errors, checks, cardChecks, identity, chatId: chat.id }, null, 2));
  console.log('PASS ' + (candidate ? 'candidate UI' : 'installed') + ' visible Chrome: horizontal image cards, actual sizes, long names/multiple/narrow/keyboard remove, Ctrl+V/reload; no production writes. ' + output);
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png'), fullPage: false }).catch(() => {});
  throw error;
} finally { await browser.close(); }
