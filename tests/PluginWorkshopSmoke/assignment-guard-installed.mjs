import assert from 'node:assert/strict';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { createHash, randomUUID } from 'node:crypto';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const evidencePath = resolve(process.argv[2] ?? '');
const evidence = JSON.parse(await readFile(evidencePath, 'utf8'));
assert(evidence.passed && evidence.actualHostProxy && evidence.actualOfflineDocker && evidence.report.status === 'Passed');
assert(evidence.report.checks.some(check => check.passed && check.name.includes('assignment-guard-v1')));
const base = 'http://127.0.0.1:5207';
const output = resolve('artifacts/plugin-workshop/guard-installed-' + randomUUID());
await mkdir(output, { recursive: true });
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const moduleBytes = await readFile('artifacts/todo-graph/TodoGraph.Module.dll');
assert.equal(hash(moduleBytes), hash(await readFile('src/TodoGraph.Api/bin/Release/net10.0/TodoGraph.Module.dll')), 'Installed module identity');
for (const marker of ['assignmentGuardVerification', 'assignment-guard-v1', 'retaining host proxy/tasks/errors', 'не реальный workflow'])
  assert(moduleBytes.includes(Buffer.from(marker, 'utf16le')), 'Installed module lacks guide/report mapping: ' + marker);
assert.equal(hash(await readFile('artifacts/todo-graph/wwwroot/index.html')), hash(await readFile('src/TodoGraph.Api/wwwroot/index.html')), 'Installed UI identity');
async function get(path) {
  const response = await fetch(base + path, { signal: AbortSignal.timeout(20000) });
  assert(response.ok && response.headers.get('content-type')?.includes('application/json'), path);
  return response.json();
}
await get('/api/health');
const before = await get('/api/workshop/chats'); assert(before.items.length, 'Existing chat required; this test never creates production chats');
const selected = before.items[0], viewPath = `/api/workshop/projects/${selected.projectId}/chats/${selected.id}`;
const original = await get(viewPath);
const playwrightModule = process.argv[3] ?? process.env.PLAYWRIGHT_MODULE;
assert(playwrightModule, 'Pass an existing Playwright index.mjs; no dependency installation.');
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
  const projection = {
    chat: { ...selected, title: 'Изолированный тест: assignment-guard', status: 'Completed' }, sendingUnconfirmed: false,
    turns: [{ input: { requestId: '4afee23f-795d-4c0a-b006-1d3cb795d538', text: 'Тест отображения настоящего отчёта offline verifier. Это не рабочее поручение и не запуск rebase.', model: 'fixture/model', variant: null },
      execution: { id: 1, status: 'Completed', revision: 1, error: null, result: { outcome: 'Completed', summary: 'Изолированный guard-профиль проверен через host proxy. Реальный workflow, UI плагина и установка не проверялись.', evidence: '' } },
      checks: [evidence.report], integrations: [], rejection: null }],
  };
  await page.route(base + viewPath, route => route.fulfill({ json: projection }));
  await widget.locator('.chat-item').first().click();
  const card = widget.getByRole('region', { name: 'Проверки плагина', exact: true });
  await card.getByText('Сборка и заявленные проверки пройдены. Это не установка и не полная проверка пользовательского сценария.', { exact: true }).waitFor();
  assert.equal(await card.locator('.preloader').count(), 0);
  assert.equal(await card.getByRole('button', { name: 'Настроено — проверить снова', exact: true }).count(), 0);
  const log = card.getByRole('button', { name: 'Лог проверки', exact: true }); await log.click();
  const inspector = widget.getByRole('region', { name: 'Детали работы', exact: true });
  for (const check of evidence.report.checks) await inspector.locator('.check').filter({ hasText: check.name }).waitFor();
  for (const limit of evidence.report.limits) await inspector.getByText(limit, { exact: true }).waitFor();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  async function capture(label) {
    const geometry = await widget.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
      font: getComputedStyle(node.querySelector('textarea')).fontSize,
      clipped: [...node.querySelectorAll('button')].filter(button => button.getClientRects().length && (button.scrollWidth > button.clientWidth + 3 || button.scrollHeight > button.clientHeight + 3)).map(button => button.textContent) }));
    assert(!geometry.overflow); assert.deepEqual(geometry.clipped, []); assert(parseFloat(geometry.font) >= 16); checks.push({ label, ...geometry });
    await page.screenshot({ path: join(output, label + '.png'), fullPage: false });
  }
  await capture('guard-report-wide');
  await inspector.getByRole('button', { name: 'Закрыть детали', exact: true }).click();
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 900 } });
  await page.waitForFunction(() => innerWidth < 650);
  await card.scrollIntoViewIfNeeded(); await capture('guard-report-narrow');
  await log.click();
  const guardCheck = inspector.locator('.check').filter({ hasText: 'assignment-guard-v1' });
  await guardCheck.scrollIntoViewIfNeeded(); await capture('guard-log-narrow');
  await inspector.getByRole('button', { name: 'Закрыть детали', exact: true }).click();
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.unroute(base + viewPath); await page.reload();
  await page.waitForFunction(title => document.querySelector('app-workshop-page .chat-heading h2')?.textContent === title, selected.title);
  await page.screenshot({ path: join(output, 'actual-current-wide.png'), fullPage: false });
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  assert.deepEqual((await get('/api/workshop/chats')).items.map(chat => chat.id), before.items.map(chat => chat.id));
  assert.deepEqual((await get(viewPath)).turns.map(turn => turn.input), original.turns.map(turn => turn.input), 'No production history mutation');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, readOnly: true, moduleSha256: hash(moduleBytes), evidencePath, checks, errors, writes,
    limitation: 'Actual installed UI, GET-only browser projection of a REAL owned offline guard verification report. No production prompt, verification, permission reply, rebase or installation.' }, null, 2));
  console.log('PASS installed guard guide/mapping identity and Chrome wide/narrow report; no production writes. ' + output);
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png'), fullPage: false }).catch(() => {});
  throw error;
} finally { await browser.close(); }
