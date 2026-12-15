import assert from 'node:assert/strict';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { writeFile } from 'node:fs/promises';
import { verifyWorkshopLayout } from './layout.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, chatPath, output, module] = process.argv.slice(2);
const view = await (await fetch(base + chatPath)).json();
const { chromium } = await import(pathToFileURL(resolve(module)));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
  page.on('pageerror', error => errors.push(error.message));
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  await page.goto(base + '/workshop'); const widget = page.locator('app-workshop-page');
  await widget.locator('.chat-item').filter({ hasText: view.chat.title }).first().click();
  const step = widget.locator('.execution-bar');
  await step.getByText('Ожидает запуска', { exact: true }).waitFor();
  await step.getByText('Ожидает допуска к работе:', { exact: false }).waitFor();
  assert(await widget.getByRole('button', { name: 'Остановить', exact: true }).isEnabled());
  assert.equal(await widget.locator('.execution-bar.needs-decision').count(), 0, 'Maintenance admission is not a fabricated permission request');
  assert.equal(await widget.locator('.message.assistant .error').filter({ hasText: 'Ожидает допуска к работе:' }).count(), 0, 'Queue reason is not duplicated as an agent error');
  assert.equal(await widget.getByRole('link', { name: 'Вопросы и разрешения', exact: true }).count(), 0);
  await verifyWorkshopLayout(page, context, output, checks);
  await page.screenshot({ path: join(output, 'deployment-queued-wide.png'), fullPage: false });
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'deployment-browser-result.json'), JSON.stringify({ passed: true, checks, errors, writes,
    limits: 'Owned HTTP host waiting on a real fixture Exclusive file lease, controlled model/AInbox; no production update or messages.' }, null, 2));
  console.log('PASS visible Chrome deployment queue: reason/Stop/no phantom question, draft, wide/narrow/short/125%, no writes.');
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'deployment-browser-failure.png'), fullPage: false }).catch(() => {});
  throw error;
} finally { await browser.close(); }
