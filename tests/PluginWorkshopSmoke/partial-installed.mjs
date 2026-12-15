import assert from 'node:assert/strict';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { createHash, randomUUID } from 'node:crypto';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const evidencePath = resolve(process.argv[2] ?? '');
const evidence = JSON.parse(await readFile(evidencePath, 'utf8'));
assert(evidence.passed && evidence.compileOnly && evidence.report.status === 'Blocked');
const base = 'http://127.0.0.1:5207';
const output = resolve('artifacts/plugin-workshop/partial-installed-' + randomUUID());
await mkdir(output, { recursive: true });
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const moduleBytes = await readFile('artifacts/todo-graph/TodoGraph.Module.dll');
assert.equal(hash(moduleBytes), hash(await readFile('src/TodoGraph.Api/bin/Release/net10.0/TodoGraph.Module.dll')), 'Installed module must match the current Release output');
for (const marker of ['pluginVerification', 'runs their runtime/startup/HTTP scenarios', 'Верни outcome Blocked с этой причиной', 'Не ожидаем ответ на неподтверждённое обращение.', 'Сохранённое состояние проверки «']) {
  assert(moduleBytes.includes(Buffer.from(marker, 'utf16le')), 'Published module lacks verified change: ' + marker);
}
assert.equal(hash(await readFile('artifacts/todo-graph/wwwroot/index.html')), hash(await readFile('src/TodoGraph.Api/wwwroot/index.html')), 'Installed UI identity');
async function get(path) {
  const response = await fetch(base + path, { signal: AbortSignal.timeout(15000) });
  assert(response.ok && response.headers.get('content-type')?.includes('application/json'), path);
  return response.json();
}
await get('/api/health');
const before = await get('/api/workshop/chats'); assert(before.items.length);
const selected = before.items[0];
const viewPath = `/api/workshop/projects/${selected.projectId}/chats/${selected.id}`;
const original = await get(viewPath);
const terminal = ['Completed', 'Blocked', 'Cancelled', 'Interrupted', 'AccessRejected', 'Uncertain'];
for (const turn of original.turns) {
  if (terminal.includes(turn.execution?.status)) assert(!(turn.checks ?? []).some(check => ['Queued', 'Running', 'Publishing', 'Waiting'].includes(check.status)), 'A terminal installed executor cannot project an active verifier wait');
}
const playwrightModule = process.argv[3] ?? process.env.PLAYWRIGHT_MODULE;
assert(playwrightModule, 'Pass the existing Playwright index.mjs as the third argument or PLAYWRIGHT_MODULE; the test does not install dependencies.');
const { chromium } = await import(pathToFileURL(resolve(playwrightModule)));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const errors = [], writes = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null }), page = await context.newPage();
  page.setDefaultTimeout(30000); page.on('pageerror', error => errors.push(error.message));
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    return route.continue();
  });
  await page.goto(base + '/workshop');
  const widget = page.locator('app-workshop-page');
  await widget.locator('.chat-item').first().waitFor();
  // Actual installed UI, controlled GET projection of REAL saved compiler output.
  // This does not publish a fake user message or change production history.
  const projection = (report) => ({ chat: { ...selected, title: 'Тест отображения: частичная проверка', status: 'Blocked' }, sendingUnconfirmed: false, turns: [{
    input: { requestId: 'acf65844-30c7-4a52-b78b-56e1be63dbda', text: 'Тестовый отчёт compiler-only fixture. Это не новое рабочее поручение.', model: 'fixture/model', variant: null },
    execution: { id: 1, status: 'Blocked', revision: 1, error: null, result: { outcome: 'Blocked', summary: 'Контролируемая проверка отображения. Данные компилятора взяты из сохранённого изолированного теста.', evidence: '' } },
    checks: [report], integrations: [], rejection: null,
  }] });
  let report = evidence.report;
  await page.route(base + viewPath, route => route.fulfill({ json: projection(report) }));
  await widget.locator('.chat-item').first().click();
  const card = widget.getByRole('region', { name: 'Проверки плагина', exact: true });
  await card.getByText(evidence.report.message, { exact: true }).waitFor();
  assert.equal(await card.getByRole('button', { name: 'Настроено — проверить снова', exact: true }).count(), 0);
  assert.equal(await card.locator('.preloader').count(), 0, 'A finished partial check is not an endless operation');
  await card.getByRole('button', { name: 'Лог проверки', exact: true }).click();
  const inspector = widget.getByRole('region', { name: 'Детали работы', exact: true });
  for (const check of evidence.report.checks) {
    const row = inspector.locator('.check').filter({ hasText: check.name }); await row.waitFor();
    assert.equal(await row.evaluate(node => {
      const content = node.cloneNode(true); content.querySelectorAll('app-icon').forEach(icon => icon.remove());
      return content.textContent.trim();
    }), check.name, 'The exact compiler check name is rendered separately from its decorative icon');
  }
  await inspector.getByRole('button', { name: 'Закрыть детали', exact: true }).click();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  async function capture(label) {
    await card.getByText(report.message, { exact: true }).scrollIntoViewIfNeeded();
    const geometry = await widget.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
      clipped: [...node.querySelectorAll('button')].filter(button => button.getClientRects().length && (button.scrollWidth > button.clientWidth + 3 || button.scrollHeight > button.clientHeight + 3)).map(button => button.textContent) }));
    assert(!geometry.overflow); assert.deepEqual(geometry.clipped, []); checks.push({ label, ...geometry });
    await page.screenshot({ path: join(output, label + '.png'), fullPage: false });
  }
  await capture('partial-fixture-wide');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650); await capture('partial-fixture-narrow');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  report = evidence.timeoutReport;
  await page.reload(); await card.getByText(report.message, { exact: true }).waitFor();
  assert.equal(await card.locator('.preloader').count(), 0);
  assert.equal(await card.getByRole('button', { name: 'Настроено — проверить снова', exact: true }).count(), 0);
  await capture('publication-timeout-fixture-wide');
  await page.unroute(base + viewPath); await page.reload();
  await page.waitForFunction(title => document.querySelector('app-workshop-page .chat-heading h2')?.textContent === title, selected.title);
  if (terminal.includes(original.turns.at(-1)?.execution?.status)) {
    assert.equal(await widget.locator('.execution-bar').filter({ hasText: 'Ожидаем вашего решения по настройке проверки' }).count(), 0, 'No stale composer wait after the executor terminated');
    assert.equal(await widget.getByRole('button', { name: 'Настроено — проверить снова', exact: true }).count(), 0, 'No actionable reply for a terminal executor');
  }
  await page.evaluate(() => document.querySelector('.page-host').scrollTo(0, 0));
  await page.screenshot({ path: join(output, 'installed-current-wide.png'), fullPage: false });
  const actualCheck = original.turns.at(-1)?.checks?.at(-1);
  if (actualCheck?.status === 'Unknown' && actualCheck.message.startsWith('Исполнитель поручения уже завершён')) {
    await widget.getByText(actualCheck.message, { exact: true }).last().scrollIntoViewIfNeeded();
    await page.screenshot({ path: join(output, 'installed-current-stale-check.png'), fullPage: false });
  }
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  const identity = catalog => catalog.items.map(chat => ({ id: chat.id, projectId: chat.projectId, title: chat.title, createdAt: chat.createdAt }));
  assert.deepEqual(identity(await get('/api/workshop/chats')), identity(before), 'Read-only browser must not change production chat catalogue');
  assert.deepEqual((await get(viewPath)).turns.map(turn => turn.input), original.turns.map(turn => turn.input), 'Fixture projection must not create or rewrite actual user messages');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, readOnly: true, moduleSha256: hash(moduleBytes), evidencePath, checks, errors, writes,
    limitation: 'Actual installed UI with GET-only controlled projection of real owned compiler/timeout reports; no production plugin verification, model prompt, permissions or installation.' }, null, 2));
  console.log('PASS installed module/guide identity and visible Chrome partial/timeout presentation; no writes. ' + output);
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png'), fullPage: false }).catch(() => {});
  throw error;
} finally { await browser.close(); }
