import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { execFileSync } from 'node:child_process';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Owned browser fixture; no real API mutations.');
const [packagePath, destination] = process.argv.slice(2), output = resolve(destination);
await mkdir(output, { recursive: false });
execFileSync('powershell.exe', ['-NoProfile', '-File', 'tests/ProjectScreenChromeProbe/desktop.ps1', '-Output', join(output, 'desktop.json')]);
const desktop = JSON.parse((await readFile(join(output, 'desktop.json'), 'utf8')).replace(/^\uFEFF/, ''));
if (desktop.inputDesktop !== 'Default') throw new Error('Visible UI blocked: input desktop is not Default. Unlock Windows, then rerun with a fresh output.');
const projectId = 'c0d8136a-1111-4444-8888-09c00efde317', removalId = 'c0d8136a-1111-4444-8888-09c00efde318';
const decisionId = 'c0d8136a-1111-4444-8888-09c00efde319', directory = 'C:/owned-browser-fixture/failed-worktree';
const prefix = `/api/plugins/git-worktrees/projects/${projectId}/removal-queue`;
const job = { requestId: removalId, directory, branch: 'fixture/local-failed-removal', head: 'a'.repeat(40), state: 'Deferred',
  message: 'Не удалось завершить удаление.\nfiles/длинное имя файла.txt: файл используется другой программой.',
  archive: { archives: [], deletionStarted: true, mutationId: decisionId, decisionKind: 'partial', canRetry: true, localRetry: true, localDecision: true } };
const document = `<!doctype html><html lang="ru"><meta charset="utf-8"><title>Ошибка удаления · owned fixture</title>
<style>@font-face{font-family:'Material Symbols Rounded';font-weight:100 700;src:url('/symbols.woff2')}html{font-size:100%}body{margin:24px;font-family:'Segoe UI',sans-serif;color:#173c2c;background:#f4f8f5}</style>
<h1>Ошибка удаления · изолированная проверка</h1><p>Браузерный fixture. Настоящие worktree и AInbox не изменяются.</p><tg-worktree-removal-queue></tg-worktree-removal-queue>
<script type="module">import '/main.js';document.querySelector('tg-worktree-removal-queue').context=${JSON.stringify({ projectId })};</script></html>`;
const server = createServer(async (req, res) => {
  try {
    if (req.url === '/') { res.setHeader('content-type', 'text/html; charset=utf-8'); res.end(document); }
    else if (req.url === '/main.js') { res.setHeader('content-type', 'text/javascript'); res.end(await readFile(join(resolve(packagePath), 'ui/main.js'))); }
    else if (req.url === '/symbols.woff2') { res.setHeader('content-type', 'font/woff2'); res.end(await readFile('src/TodoGraph.WebApp/public/fonts/material-symbols-rounded-10ecc147.woff2')); }
    else if (req.url === '/favicon.ico') { res.statusCode = 204; res.end(); }
    else { res.statusCode = 404; res.end(); }
  } catch (error) { res.statusCode = 500; res.end(error.message); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
let context, page, held = null;
const errors = [], posts = [], checks = [];
try {
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs'));
  context = await chromium.launchPersistentContext(join(output, 'owned-profile'), { channel: 'chrome', headless: false, viewport: null, args: ['--start-maximized'] });
  await context.route('**/api/**', async route => {
    const request = route.request(), path = new URL(request.url()).pathname;
    if (request.method() === 'GET' && path === prefix) return route.fulfill({ json: { items: [job] } });
    if (request.method() === 'POST' && [prefix + '/' + removalId + '/retry', prefix + '/' + removalId + '/recovery'].includes(path)) {
      const body = request.postDataJSON(); posts.push({ path, body });
      if (held) await held.promise;
      if (path.endsWith('/retry')) job.state = 'Waiting';
      else job.recovery = { state: 'AwaitingDecision', localDecision: true, decisionId, canContinue: false,
        message: 'Проверка не подтверждена: регистрация Git заблокирована. Снимите свою блокировку после завершения Git и проверьте результат.' };
      return route.fulfill({ json: { requestId: body.requestId, state: 'Completed', result: { requestId: removalId, state: job.state } } });
    }
    errors.push(`Unexpected fixture API ${request.method()} ${path}`); return route.abort();
  });
  page = context.pages()[0]; page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  const parent = page.locator('tg-worktree-removal-queue'), panel = parent.getByRole('dialog', { name: 'Очередь удаления worktree', exact: true });
  async function open() {
    await page.goto(`http://127.0.0.1:${server.address().port}`, { waitUntil: 'domcontentloaded' });
    await parent.getByRole('button', { name: 'Очередь удаления', exact: true }).click();
    await panel.locator('[data-request-id]').waitFor();
  }
  async function shot(name) { await page.screenshot({ path: join(output, name + '.png') }); }
  await open(); const retry = panel.getByRole('button', { name: 'Повторить', exact: true }); await retry.waitFor();
  assert(!(await panel.innerText()).includes('AInbox')); await shot('fixture-confirmed-partial');
  held = Promise.withResolvers(); await retry.focus(); await page.keyboard.press('Enter');
  await panel.getByRole('button', { name: 'Добавляем в очередь…', exact: true }).waitFor();
  await page.keyboard.press('Enter'); assert.equal(posts.length, 1);
  await shot('fixture-retry-pending'); held.resolve(); held = null;
  await panel.getByRole('button', { name: 'Убрать из очереди', exact: true }).waitFor();
  checks.push('Known partial exposes local retry and concrete cause; Enter/busy blocks duplicates; one original retry UUID, no AInbox');
  job.state = 'Deferred'; job.archive.inboxCleanupError = 'Историческая ошибка закрытия обращения.';
  await open(); await panel.getByText('Прежнее обращение сохранено без нового ответа и отмены;', { exact: false }).waitFor();
  assert(!(await panel.innerText()).includes('будет проверено в фоне')); assert.equal(posts.length, 1);
  await shot('fixture-preserved-external-history');
  checks.push('Historical cleanup error is retained without claiming automatic cancellation or blocking local retry');
  job.state = 'Unknown'; job.archive = null; job.message = 'Исход удаления не подтверждён. Сначала проверьте результат.';
  await open(); const check = panel.getByRole('button', { name: 'Проверить результат', exact: true }); await check.waitFor(); await shot('fixture-unknown');
  await check.focus(); await page.keyboard.press('Space');
  await panel.getByText('Проверка не подтверждена: регистрация Git заблокирована.', { exact: false }).waitFor();
  assert(!(await panel.innerText()).includes('AInbox')); assert.equal(posts.length, 2);
  await shot('fixture-reconciliation-repair');
  checks.push('Unknown offers check, not destructive replay; failed reconciliation has concrete reason and enabled local recheck without AInbox');
  job.recovery = { state: 'AwaitingDecision', localDecision: false, decisionId, inboxId: 170017, message: 'Старый запрос сохранён.' };
  await open(); await panel.getByText('Прежнее обращение AInbox № 170017', { exact: false }).waitFor();
  assert(await check.isEnabled()); await shot('fixture-legacy-history');
  assert.equal(posts.length, 2); checks.push('Legacy external history visible; local check available; no answer, cancel, publication or implicit continuation');
  job.recovery = { state: 'AwaitingDecision', localDecision: true, decisionId, canContinue: true, canArchiveOnly: true, choiceVersion: 2,
    message: 'Проверка подтверждена. Сохраним оставшиеся файлы в ZIP без удаления worktree.', previousDecisions: [{ decisionId, inboxId: 170017, message: 'Старый запрос сохранён.' }] };
  await open(); await panel.getByRole('button', { name: 'Продолжить архивирование', exact: true }).waitFor();
  assert(await check.isEnabled()); await shot('fixture-local-choice');
  const size = await panel.getByRole('button', { name: 'Продолжить архивирование', exact: true }).evaluate(button => getComputedStyle(button).fontSize);
  assert.equal(size, '14px');
  assert.deepEqual(errors, []); await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, fixture: true, realMutations: false, viewport: null, checks, posts, errors }, null, 2));
  console.log('PASS visible maximized Chrome failed-deletion fixture: ' + output);
} catch (error) {
  try { await page?.screenshot({ path: join(output, 'fixture-failure.png'), timeout: 5000 }); } catch {}
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, error: error.message, checks, posts, errors }, null, 2)); throw error;
} finally { await context?.close(); await new Promise(resolve => server.close(resolve)); }
