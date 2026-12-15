import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Run through scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/inbox-markdown');
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ??
  resolve(process.env.USERPROFILE, '.config/opencode/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage();
page.setDefaultTimeout(10000);
const errors = [], evidence = [];
page.on('pageerror', error => errors.push(error.message));
// This is a read-only UI check: no replies, read markers, or external requests.
await context.route('**/*', route => {
  const request = route.request(), url = new URL(request.url());
  if (url.protocol.startsWith('http') && url.origin !== base) return route.abort();
  if (url.pathname.startsWith('/api/') && !['GET', 'HEAD'].includes(request.method())) return route.abort();
  return route.continue();
});
const message = '[406556, Святослав](https://example.test/review#note_406556):\n\n> Чет смущает, что тут расположено, а не в шагах\n\nОба helper **создают ожидаемые данные, а не проверяют результат**. Переносим в `ServiceRatePlansSteps.cs`.\n\n- перенести два метода из тестового класса;\n- обновить пять вызовов;\n- сохранить все числа.\n\n**Переносим оба helper в Given-шаги?**';
const fullMessage = message + '\n\n' + 'Длинное русское пояснение без изменения размера текста. '.repeat(18) +
  '\n\n**Конец полного сообщения**\n\n```ts\nconst result = true;\n```\n\n[Опасная ссылка](javascript:alert(1))\n\n<script>window.markdownXss = true</script>\n<img src="/missing-markdown-test-image" onerror="window.markdownXss = true">';
function entry(id, completion) {
  return { id, kind: 'Notification', sessionId: 'markdown-test', sessionTitle: id,
    projectDirectory: 'C:/projects/sm-34759-copy', projectId: null, projectTaskId: null,
    processRunId: null, taskTitle: null, taskNumber: null, permission: null, question: null,
    userPrompt: null, processStatus: null, processError: null,
    notification: { id, sequence: 1, source: 'Markdown test', externalId: id, title: id,
      message, sessionId: 'markdown-test', createdAt: '2026-11-19T14:53:00Z', readAt: null },
    sessionCompletion: completion ? { outcome: 'succeeded', completedAt: '2026-11-19T14:53:00Z',
      fullMessage, replyText: null, replyStatus: 'Available' } : null };
}
const fixture = route => route.fulfill({ json: { items: [entry('Обычное уведомление', false),
  entry('Длинное итоговое сообщение', true)], sourceErrors: [], nextNotificationsBefore: null } });
async function checkLayout(name) {
  const result = await page.locator('app-inbox-card').evaluateAll(cards => ({ width: innerWidth,
    overflow: document.documentElement.scrollWidth > innerWidth + 1,
    sizes: cards.flatMap(card => [...card.querySelectorAll('app-markdown p, app-markdown li')]
      .filter(node => node.getClientRects().length).map(node => getComputedStyle(node).fontSize)),
    clipped: cards.flatMap(card => [...card.querySelectorAll('app-markdown p, app-markdown li, .card-links button, .card-links a')]
      .filter(node => node.getClientRects().length && node.clientWidth > 0 && node.scrollWidth > node.clientWidth + 2)
      .map(node => node.textContent)),
  }));
  assert.equal(result.overflow, false, name);
  assert.deepEqual(result.clipped, [], name);
  assert(result.sizes.length > 0 && result.sizes.every(size => size === '16px'), JSON.stringify(result));
  evidence.push({ name, ...result });
  await page.screenshot({ path: resolve(output, name + '.png'), fullPage: true });
}
try {
  await page.route('**/api/inbox/entries*', fixture);
  await page.goto(base + '/inbox');
  const regular = page.locator('app-inbox-card').filter({ has: page.getByRole('heading', { name: 'Обычное уведомление', exact: true }) });
  const long = page.locator('app-inbox-card').filter({ has: page.getByRole('heading', { name: 'Длинное итоговое сообщение', exact: true }) });
  await regular.waitFor();
  await regular.locator('app-markdown strong').first().waitFor();
  assert.equal(await regular.locator('app-markdown a').getAttribute('href'), 'https://example.test/review#note_406556');
  assert.equal(await regular.locator('blockquote').count(), 1);
  assert.equal(await regular.locator('li').count(), 3);
  assert.equal(await regular.locator('code').innerText(), 'ServiceRatePlansSteps.cs');
  assert.equal(await regular.locator('details.completion-message').count(), 0);
  assert.equal(await long.locator('details.completion-message').getAttribute('open'), null);
  assert((await long.locator('.process-request-content > app-markdown').innerText()).endsWith('…'));
  await long.getByText('Полное итоговое сообщение', { exact: true }).click();
  assert((await long.locator('details.completion-message app-markdown').innerText()).includes('Конец полного сообщения'));
  assert.equal(await long.locator('pre code').innerText(), 'const result = true;\n');
  assert.equal(await long.locator('app-markdown script, app-markdown [onerror], app-markdown a[href^="javascript:"]').count(), 0);
  assert.equal(await page.evaluate(() => window.markdownXss), undefined);
  await checkLayout('fixture-wide');
  const cdp = await context.newCDPSession(page);
  const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 500, height: 900 } });
  await page.waitForFunction(() => innerWidth <= 600);
  await checkLayout('fixture-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.waitForFunction(() => innerWidth > 600);
  await page.unroute('**/api/inbox/entries*', fixture);
  const response = await page.request.get(base + '/api/inbox/entries');
  assert(response.ok());
  const feed = await response.json();
  const actual = feed.items.find(item => item.notification && /\*\*[^*]+\*\*/.test(item.sessionCompletion?.fullMessage || item.notification.message));
  assert(actual, 'Live notification with bold Markdown is required');
  const source = actual.sessionCompletion?.fullMessage || actual.notification.message;
  const bold = /\*\*([^*]+)\*\*/.exec(source)[1].replace(/`/g, '');
  await page.reload();
  await page.getByRole('button', { name: 'Все', exact: true }).click();
  await page.locator('app-inbox-card app-markdown strong').filter({ hasText: bold }).first().waitFor();
  evidence.push({ name: 'live-real-notification', notificationId: actual.notification.id, renderedBold: bold });
  await page.screenshot({ path: resolve(output, 'live-wide.png'), fullPage: true });
  assert.deepEqual(errors, []);
  await writeFile(resolve(output, 'result.json'), JSON.stringify({ passed: true, evidence }, null, 2));
  console.log(JSON.stringify({ passed: true, evidence }, null, 2));
} finally {
  await browser.close();
}
