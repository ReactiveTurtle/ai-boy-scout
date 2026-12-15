import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { randomUUID, createHash } from 'node:crypto';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const { chromium } = await import(pathToFileURL(resolve(process.argv[2])));
const base = 'http://127.0.0.1:5207';
const path = '/api/workshop/projects/58fdc758-a4ff-41f7-b9c0-dae4ed019fc1/chats/51355e5b-8376-46ad-ab3e-2f64b03b65aa';
const checkId = '3ec8c08a-15c7-488a-a138-0725b9b01ea8', assignmentId = 39, inboxId = 110260;
const output = resolve('artifacts/plugin-workshop/stale-closed-installed-' + randomUUID()); await mkdir(output, { recursive: true });
const hash = buffer => createHash('sha256').update(buffer).digest('hex');
assert.equal(hash(await readFile('artifacts/todo-graph/TodoGraph.Module.dll')), hash(await readFile('src/TodoGraph.Api/bin/Release/net10.0/TodoGraph.Module.dll')), 'Installed host identity');
async function get(endpoint) { const r = await fetch(base + endpoint, { signal: AbortSignal.timeout(15000) }); assert(r.ok); return r.json(); }
const before = await get(path);
const source = before.turns.find(turn => turn.execution?.id === assignmentId);
assert(source && ['Blocked', 'Completed', 'Cancelled', 'Interrupted', 'AccessRejected'].includes(source.execution.status), 'Original executor must be confirmed terminal');
const original = source.checks.find(check => check.requestId === checkId); assert.equal(original.inboxRequestId, inboxId);
assert(original.canCloseSetup || original.message.startsWith('Сверка завершена:'), 'No unknown replay or unrelated action is permitted');
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const writes = [], errors = [];
try {
  const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(30000);
  page.on('pageerror', error => errors.push(error.message));
  await context.route('**/*', route => {
    const req = route.request(), url = new URL(req.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(req.method())) {
      const body = req.postDataJSON();
      assert.equal(url.pathname, path + '/setup/' + checkId); assert.deepEqual(body, { assignmentId, decision: 'close-stale' });
      writes.push({ path: url.pathname, body }); assert(writes.length <= 1, 'Never auto-repeat an uncertain close');
    }
    return route.continue();
  });
  await page.goto(base + '/workshop');
  const widget = page.locator('app-workshop-page');
  await widget.locator('.chat-item').filter({ hasText: before.chat.title }).first().click();
  const card = widget.locator('.verification').filter({ hasText: 'Исходное обращение AInbox №' + inboxId });
  if (original.canCloseSetup) {
    const button = card.getByRole('button', { name: 'Закрыть устаревший запрос', exact: true });
    await button.scrollIntoViewIfNeeded();
    await page.screenshot({ path: join(output, 'before-close-wide.png'), fullPage: false });
    await button.click();
  }
  const message = card.getByText('Сверка завершена:', { exact: false }); await message.waitFor(); await message.scrollIntoViewIfNeeded();
  await page.screenshot({ path: join(output, 'closed-actual-wide.png'), fullPage: false });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650); await page.reload(); await message.waitFor(); await message.scrollIntoViewIfNeeded();
  assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
  await page.screenshot({ path: join(output, 'closed-actual-narrow.png'), fullPage: false });
  assert.equal(await card.getByRole('button', { name: 'Настроено — проверить снова', exact: true }).count(), 0);
  assert.equal(await card.getByRole('button', { name: 'Закрыть устаревший запрос', exact: true }).count(), 0);
  const after = await get(path), request = await get(path + '/setup/' + checkId);
  assert.equal(request.status, 'cancelled');
  assert.deepEqual(after.turns.map(turn => ({ input: turn.input, execution: turn.execution })), before.turns.map(turn => ({ input: turn.input, execution: turn.execution })), 'No new/rewritten user turn or execution');
  const closed = after.turns.find(turn => turn.execution?.id === assignmentId).checks.find(check => check.requestId === checkId);
  assert.equal(closed.status, 'Blocked'); assert.equal(closed.inboxRequestId, inboxId); assert(!closed.canCloseSetup); assert.equal(closed.revision, original.revision);
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, actualView: true, checkId, assignmentId, inboxId, request, closed, writes, errors, newAssignment: false, pluginExecution: false }, null, 2));
  console.log('PASS actual stale request110260 cancelled and reconciled in visible Chrome wide/narrow; no prompt or verification replay. ' + output);
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png'), fullPage: false }).catch(() => {});
  throw error;
} finally { await browser.close(); }
