import assert from 'node:assert/strict';
import { writeFile, appendFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, output, playwright] = process.argv.slice(2);
const { chromium } = await import(pathToFileURL(playwright));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const png = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a0c0AAAAASUVORK5CYII=';
const checks = [], errors = [], sends = [];
const step = name => appendFile(join(output, 'images-browser-steps.log'), new Date().toISOString() + ' ' + name + '\n');
try {
  const context = await browser.newContext({ viewport: null }), page = await context.newPage();
  await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  page.setDefaultTimeout(30000); page.on('pageerror', error => errors.push(error.message));
  await context.route('**/*', route => {
    const url = new URL(route.request().url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && route.request().method() === 'POST') assert(url.pathname.startsWith('/api/workshop/'), 'Owned workshop writes only');
    return route.continue();
  });
  await page.goto(base + '/workshop');
  await step('Workshop opened');
  const widget = page.locator('app-workshop-page');
  await widget.getByRole('button', { name: 'Новый чат', exact: true }).click();
  const textbox = widget.getByRole('textbox', { name: 'Сообщение мастерской', exact: true });
  await textbox.waitFor();
  const model = widget.getByRole('combobox', { name: 'Модель мастерской', exact: true });
  await model.selectOption('fixture/model');
  await widget.getByRole('combobox', { name: 'Режим модели мастерской', exact: true }).selectOption('careful');
  const draft = 'Посмотри на приложенный скриншот. Не изменяй исходники и не устанавливай плагины.';
  await textbox.fill(draft);
  await step('Chat/profile/text ready');
  async function paste(name) {
    await textbox.evaluate((node, { png, name }) => {
      const bytes = Uint8Array.from(atob(png), value => value.charCodeAt(0)), clipboardData = new DataTransfer();
      clipboardData.items.add(new File([bytes], name, { type: 'image/png' }));
      node.dispatchEvent(new ClipboardEvent('paste', { clipboardData, bubbles: true, cancelable: true }));
    }, { png, name });
    await widget.getByRole('button', { name: 'Удалить изображение ' + name, exact: true }).waitFor();
    await page.waitForFunction(() => !document.querySelector('[aria-label="Сохранение и восстановление изображений"]'));
  }
  // Use the real OS clipboard/keyboard path with a decodable owned raster fixture.
  await page.bringToFront();
  await page.waitForFunction(() => document.hasFocus(), undefined, { timeout: 10000 });
  await step('Chrome tab focused; starting clipboard write');
  await page.evaluate(async () => {
    const canvas = document.createElement('canvas'); canvas.width = 480; canvas.height = 240;
    const ctx = canvas.getContext('2d'); ctx.fillStyle = '#e5f5ee'; ctx.fillRect(0, 0, 480, 240);
    ctx.fillStyle = '#176f51'; ctx.fillRect(24, 24, 432, 12); ctx.font = '24px sans-serif';
    ctx.fillText('Тестовое изображение', 24, 88); ctx.fillStyle = '#3d5750'; ctx.font = '18px sans-serif';
    ctx.fillText('Буфер обмена → мастерская', 24, 130); ctx.fillText('Это вложение, не интерфейс приложения', 24, 170);
    const blob = await new Promise(resolve => canvas.toBlob(resolve, 'image/png'));
    await Promise.race([
      navigator.clipboard.write([new ClipboardItem({ 'image/png': blob })]),
      new Promise((_, reject) => setTimeout(() => reject(new Error('Chrome clipboard write did not complete in 10 seconds')), 10000)),
    ]);
  });
  await step('OS clipboard write completed');
  await textbox.focus(); await textbox.press('Control+V');
  await widget.getByRole('button', { name: 'Удалить изображение image.png', exact: true }).waitFor();
  await page.waitForFunction(() => !document.querySelector('[aria-label="Сохранение и восстановление изображений"]'));
  await paste('лишнее.png');
  await step('Ctrl+V and second clipboard attachment completed');
  await widget.getByRole('button', { name: 'Удалить изображение лишнее.png', exact: true }).click();
  await page.waitForFunction(() => !document.querySelector('[aria-label="Сохранение и восстановление изображений"]'));
  await page.reload();
  await step('Draft reload');
  await widget.getByRole('button', { name: 'Удалить изображение image.png', exact: true }).waitFor();
  assert.equal(await textbox.inputValue(), draft, 'Text and Blob draft survive reload');
  assert.equal(await model.inputValue(), 'fixture/model');
  assert.equal(await widget.getByRole('combobox', { name: 'Режим модели мастерской', exact: true }).inputValue(), 'careful');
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
  await capture('images-draft-wide');
  await step('Draft/profile restored; wide layout captured');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
  await page.waitForFunction(() => innerWidth < 650);
  await model.scrollIntoViewIfNeeded(); await capture('images-toolbar-narrow');
  await textbox.scrollIntoViewIfNeeded(); await capture('images-draft-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  const send = widget.getByRole('button', { name: 'Отправить', exact: true });
  // Image-only send remains available, without manufacturing a user text.
  await textbox.fill(''); assert(await send.isEnabled()); await textbox.fill(draft);
  let originalRequest, originalAssignment, originalChat, lose = true;
  await page.route('**/api/workshop/projects/*/chats/*/messages', async route => {
    const request = route.request(); sends.push(request.postDataBuffer().toString('base64'));
    assert(request.headers()['content-type'].startsWith('multipart/form-data;'));
    if (lose) {
      lose = false;
      const response = await route.fetch(); assert(response.ok()); const value = await response.json();
      originalRequest = value.turns.at(-1).input.requestId; originalAssignment = value.turns.at(-1).execution.id; originalChat = value.chat;
      return route.abort('failed'); // Accepted by the real host, transport reply lost.
    }
    return route.continue();
  });
  await send.click();
  await step('Original multipart submitted; response intentionally lost');
  await widget.getByRole('button', { name: 'Сверить исходный запрос', exact: true }).waitFor();
  assert.equal(await textbox.inputValue(), draft, 'Unknown result keeps original text');
  await page.reload();
  await widget.getByRole('button', { name: 'Удалить изображение image.png', exact: true }).waitFor();
  assert(await widget.getByRole('button', { name: 'Удалить изображение image.png', exact: true }).isDisabled(), 'Uncertain request locks attachment identity');
  await capture('images-unknown-restored');
  await step('Unknown delivery restored after reload');
  const nextDraft = 'Следующий черновик не должен исчезнуть.'; await textbox.fill(nextDraft);
  await widget.getByRole('button', { name: 'Сверить исходный запрос', exact: true }).click();
  await widget.getByText('Картинка получена.', { exact: true }).waitFor();
  await step('Original request reconciled; executor answer received');
  await page.waitForFunction(() => !document.querySelector('app-reply-image-attachments figure'));
  assert.equal(await textbox.inputValue(), nextDraft, 'Addressed replay preserves the next text draft');
  const stored = widget.locator('.message.user app-task-image-list img'); await stored.waitFor();
  await stored.scrollIntoViewIfNeeded();
  assert(await stored.evaluate(image => image.complete && image.naturalWidth > 0), 'Actual persisted image renders in conversation');
  await widget.locator('.message.user').getByRole('button', { name: 'Открыть изображение «image.png»', exact: true }).click();
  const viewer = page.getByRole('dialog', { name: 'Просмотр изображений', exact: true }); await viewer.waitFor();
  await viewer.locator('img').evaluate(async image => { await image.decode(); if (!image.naturalWidth || !image.naturalHeight) throw new Error('Full-size image is not decoded'); });
  await step('Full-size image decoded');
  await page.screenshot({ path: join(output, 'images-full-view.png'), fullPage: false });
  await viewer.getByRole('button', { name: 'Закрыть', exact: true }).click();
  const chat = originalChat;
  const view = await (await fetch(`${base}/api/workshop/projects/${chat.projectId}/chats/${chat.id}`)).json();
  assert.equal(view.turns.length, 1); assert.equal(view.turns[0].input.requestId, originalRequest); assert.equal(view.turns[0].execution.id, originalAssignment);
  assert.equal(view.turns[0].input.images.length, 1); assert.equal(view.turns[0].input.images[0].name, 'image.png');
  assert.equal(sends.length, 2, 'Only original and addressed reconciliation'); assert.deepEqual(errors, []);
  await textbox.fill(''); await page.evaluate(() => document.querySelector('.page-host').scrollTo(0, 0));
  await page.evaluate(() => { const chat = document.querySelector('.chat-body'); chat.scrollTop = chat.scrollHeight; });
  await capture('images-final-wide');
  await writeFile(join(output, 'images-browser-result.json'), JSON.stringify({ passed: true, checks, sends: sends.length, clipboard: 'Real navigator.clipboard.write image + Ctrl+V in visible Chrome; second file via ClipboardEvent/DataTransfer', recovery: 'Lost real HTTP response, browser reload, exact request replay', errors }, null, 2));
  console.log('PASS visible Chrome: top model/mode, clipboard event, remove, IndexedDB draft reload, image-only availability, actual accepted HTTP reply loss, reload/replay without duplicate assignment, rendered stored image.');
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'images-browser-failure.png'), fullPage: false }).catch(() => {});
  throw error;
} finally { await browser.close(); }
