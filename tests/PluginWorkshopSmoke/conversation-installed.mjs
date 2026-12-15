import assert from 'node:assert/strict';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { randomUUID, createHash } from 'node:crypto';
import { verifyWorkshopLayout } from './layout.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const { chromium } = await import(pathToFileURL(resolve(process.argv[2])));
const base = 'http://127.0.0.1:5207', output = resolve('artifacts/plugin-workshop/conversation-installed-' + randomUUID());
await mkdir(output, { recursive: true });
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const published = await readFile('artifacts/todo-graph/wwwroot/index.html');
assert.equal(hash(published), hash(await readFile('src/TodoGraph.Api/wwwroot/index.html')), 'Published UI must match the tested build');
const runtimeIdentity = {};
for (const [name, source] of [
  ['TodoGraph.Api.dll', 'src/AppHost/bin/Release/net10.0/TodoGraph.Api.dll'],
  ['TodoGraph.Module.dll', 'src/TodoGraph.Api/bin/Release/net10.0/TodoGraph.Module.dll'],
  ['TodoGraph.Plugins.Host.dll', 'src/Plugins/Host/bin/Release/net10.0/TodoGraph.Plugins.Host.dll'],
]) {
  const installed = await readFile(resolve('artifacts/todo-graph', name));
  assert.equal(hash(installed), hash(await readFile(source)), 'Installed runtime must match the final host publish: ' + name);
  runtimeIdentity[name] = hash(installed);
}
async function get(path) { const r = await fetch(base + path, { signal: AbortSignal.timeout(15000) }); assert(r.ok); return r.json(); }
const catalog = await get('/api/workshop/chats'), selected = catalog.items[0]; assert(selected);
const path = `/api/workshop/projects/${selected.projectId}/chats/${selected.id}`, original = await get(path);
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const checks = [], errors = [], writes = [];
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
  await widget.locator('.chat-item').filter({ hasText: selected.title }).first().click();
  await widget.locator('.execution-bar').waitFor();
  assert.equal(await widget.getByRole('link', { name: 'Вопросы и разрешения', exact: true }).count(), 0);
  assert.equal(await widget.locator('details,summary').count(), 0, 'No technical accordions in the actual installed workshop');
  await verifyWorkshopLayout(page, context, output, checks);
  // Browser-only projections exercise rendering, not production workflow.
  // Keep the original user messages exactly; only a fixture title/status is shown.
  const fixture = structuredClone(original); fixture.chat.title = 'Проверка отображения: очередь';
  const turn = fixture.turns.at(-1); assert(turn?.execution);
  const admissionReason = 'Ожидает допуска к работе: полное обновление TodoGraph имеет приоритет своей очереди. Поручение сохранено; можно остановить ожидание.';
  turn.execution = { ...turn.execution, status: 'Queued', result: null, error: admissionReason };
  turn.checks = []; turn.integrations = []; fixture.chat.status = 'Queued';
  await page.route(base + path, route => route.fulfill({ json: fixture }));
  await page.reload(); await widget.locator('.execution-bar').getByText('Ожидает запуска', { exact: true }).waitFor();
  await widget.locator('.execution-bar').getByText(admissionReason, { exact: true }).waitFor();
  assert(await widget.getByRole('button', { name: 'Остановить', exact: true }).isEnabled());
  assert.equal(await widget.locator('.message.assistant .error').filter({ hasText: admissionReason }).count(), 0, 'Admission wait is not duplicated as an agent error');
  assert.equal(await widget.getByText('Ожидает свободного репозитория', { exact: true }).count(), 0);
  await page.screenshot({ path: join(output, 'launch-queue-fixture-wide.png'), fullPage: false });
  turn.execution.status = 'Running'; turn.execution.error = null; fixture.chat.status = 'Running';
  turn.checks = [{ requestId: 'd64f56a0-ff35-4469-bc59-9c178911f2a9', plugin: 'Тест отображения проверки', revision: 'ABC123', status: 'Queued', message: 'Ожидает очереди проверок.', checks: [], limits: [], diagnostics: '', inboxRequestId: null }];
  await page.route(base + path + '/access', route => route.fulfill({ json: { assignmentId: turn.execution.id, items: [] } }));
  await page.reload(); await widget.locator('.execution-bar').getByText('Проверка ждёт очереди', { exact: true }).waitFor();
  assert.equal(await widget.locator('.verification').count(), fixture.turns.slice(0, -1).flatMap(turn => turn.checks ?? []).filter(check => !['Queued', 'Running'].includes(check.status)).length, 'No duplicate active card');
  await page.screenshot({ path: join(output, 'verification-queue-fixture-wide.png'), fullPage: false });
  await page.unroute(base + path); await page.unroute(base + path + '/access'); await page.reload();
  await widget.getByRole('heading', { name: selected.title, exact: true }).waitFor();
  const log = widget.getByRole('button', { name: 'Лог проверки', exact: true }).last();
  if (await log.count()) {
    await log.click(); const inspector = widget.getByRole('region', { name: 'Детали работы', exact: true }); await inspector.waitFor();
    await page.waitForFunction(() => document.activeElement?.matches('app-workshop-inspector'));
    assert(await inspector.evaluate(node => node === document.activeElement));
    await inspector.getByRole('heading', { name: 'Лог проверки', exact: true }).waitFor();
    await page.screenshot({ path: join(output, 'actual-log-wide.png'), fullPage: false });
    await inspector.press('Escape'); await inspector.waitFor({ state: 'detached' });
    assert(await log.evaluate(node => node === document.activeElement));
  }
  await page.evaluate(() => document.querySelector('.page-host').scrollTo(0, 0));
  await page.screenshot({ path: join(output, 'actual-current-wide.png'), fullPage: false });
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  const after = await get(path);
  for (const turn of original.turns) assert.deepEqual(after.turns.find(item => item.input.requestId === turn.input.requestId)?.input, turn.input, 'Original user messages stay unchanged; a concurrent real user may add another turn');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, readOnly: true, uiSha256: hash(published), runtimeIdentity, checks, errors, writes,
    limits: 'Launch/check queue screenshots are explicit browser-only rendering fixtures. Actual-current/log screenshots restore the real API. Live approvals and execution are covered separately by owned host tests, never by writing to production.' }, null, 2));
  console.log('PASS installed conversation UI: honest queues/no phantom questions, actual log/focus, wide/narrow/short/125%, no production writes. ' + output);
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png'), fullPage: false }).catch(() => {});
  throw error;
} finally { await browser.close(); }
