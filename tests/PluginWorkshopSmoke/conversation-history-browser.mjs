import assert from 'node:assert/strict';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { writeFile } from 'node:fs/promises';
import { verifyWorkshopLayout } from './layout.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, chatPath, output, module, text] = process.argv.slice(2);
const before = await (await fetch(base + chatPath)).json();
assert.equal(before.turns.length, 23);
const { chromium } = await import(pathToFileURL(resolve(module)));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null }), page = await context.newPage();
  page.setDefaultTimeout(90000); page.on('pageerror', error => errors.push(error.message));
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      writes.push(url.pathname);
      if (url.pathname !== chatPath + '/messages' || writes.length !== 1) return route.abort();
    }
    return route.continue();
  });
  await page.goto(base + '/workshop'); const widget = page.locator('app-workshop-page');
  await widget.locator('.chat-item').filter({ hasText: before.chat.title }).first().click();
  await widget.getByRole('combobox', { name: 'Модель мастерской', exact: true }).selectOption('fixture/model');
  await widget.getByRole('textbox', { name: 'Сообщение мастерской', exact: true }).fill(text);
  await widget.getByRole('button', { name: 'Отправить', exact: true }).click();
  await widget.locator('.message.user').getByText(text, { exact: true }).waitFor();
  await widget.locator('.execution-bar').getByText('Ответ готов', { exact: true }).waitFor();
  assert.equal(await widget.locator('.message.user').count(), 24, 'The same chat still displays every original message');
  assert.equal(await widget.getByRole('textbox', { name: 'Сообщение мастерской', exact: true }).inputValue(), '');
  assert.equal(await widget.getByRole('alert').filter({ hasText: 'Создайте новую работу' }).count(), 0);
  await verifyWorkshopLayout(page, context, output, checks);
  await page.screenshot({ path: join(output, 'history-sent-desktop.png'), fullPage: false });
  assert.deepEqual(errors, []); assert.deepEqual(writes, [chatPath + '/messages']);
  await writeFile(join(output, 'conversation-history-browser-result.json'), JSON.stringify({ passed: true, checks, errors, writes,
    limits: 'One actual UI send in an owned >64KiB/23-turn HTTP conversation. Controlled executor/AInbox, no production writes or scripts.' }, null, 2));
  console.log('PASS visible Chrome: send turn24 in the SAME long conversation, result shown, full original messages/draft/wide/narrow/short/125%.');
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'conversation-history-browser-failure.png'), fullPage: false }).catch(() => {});
  throw error;
} finally { await browser.close(); }
