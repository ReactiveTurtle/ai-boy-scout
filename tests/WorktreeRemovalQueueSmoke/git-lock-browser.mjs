import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Own browser fixture; no real mutations.');
const [packagePath, destination] = process.argv.slice(2), output = resolve(destination);
await mkdir(output, { recursive: false });
const projectId = 'c0d8136a-1111-4444-8888-09c00efde302', removalId = 'c0d8136a-1111-4444-8888-09c00efde303';
const directory = 'C:/owned-browser-fixture/work', prefix = `/api/plugins/git-worktrees/projects/${projectId}`;
const lockPath = `${prefix}/removal-queue/${removalId}/git-lock`;
const job = { requestId: removalId, directory, branch: 'fixture/lock-repair', head: 'a'.repeat(40), state: 'Deferred', permanent: true,
  message: 'Удаление не выполнялось. Обнаружен Git-lock: git-metadata/index.lock. Дождитесь завершения Git и нажмите «Повторить».',
  archive: { archives: [], deletionStarted: false, mutationId: null, decisionKind: 'repair', canRetry: true, localRetry: true } };
const model = { projectId, tree: { path: directory, exists: true, available: true, main: false, branch: job.branch, head: job.head } };
const document = `<!doctype html><html lang="ru"><meta charset="utf-8"><title>Git-lock · изолированная проверка</title>
<style>@font-face{font-family:'Material Symbols Rounded';font-weight:100 700;src:url('/symbols.woff2')}html{font-size:100%}body{margin:24px;font-family:'Segoe UI',sans-serif;color:#173c2c;background:#f4f8f5}main{max-width:70rem}</style>
<main><h1>Удаление worktree · тестовый репозиторий</h1><p>Браузерный fixture. Настоящие worktree, Git и AInbox не изменяются.</p><tg-worktree-remove></tg-worktree-remove></main>
<script type="module">import '/main.js';document.querySelector('tg-worktree-remove').context=${JSON.stringify(model)};</script></html>`;
const server = createServer(async (req, res) => {
  try {
    if (req.url === '/') { res.setHeader('content-type', 'text/html; charset=utf-8'); res.end(document); }
    else if (req.url === '/main.js') { res.setHeader('content-type', 'text/javascript'); res.end(await readFile(join(resolve(packagePath), 'ui/main.js'))); }
    else if (req.url === '/symbols.woff2') { res.setHeader('content-type', 'font/woff2'); res.end(await readFile('src/TodoGraph.WebApp/public/fonts/material-symbols-rounded-10ecc147.woff2')); }
    else { res.statusCode = 404; res.end(); }
  } catch (error) { res.statusCode = 500; res.end(error.message); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
let context, page, state = 'Unconfirmed', loseAck = false, holdRead = null;
const errors = [], posts = [], receiptReads = [], checks = [], commands = new Map();
const snapshot = 'a'.repeat(64), nativePath = 'C:/owned-browser-fixture/repo/.git/worktrees/work/index.lock';
const views = {
  Unconfirmed: { state: 'Unconfirmed', path: nativePath, snapshot, checkedAt: '2026-12-17T12:00:00Z', message: 'Файл доступен на момент проверки. Это не доказывает, что Git завершён. Очистка допустима только после вашей проверки завершения Git.' },
  Busy: { state: 'Busy', path: nativePath, message: 'Файл занят другим процессом. Дождитесь окончания Git, затем повторите проверку. Очистка не разрешена.' },
  Unsafe: { state: 'Unsafe', path: nativePath, message: 'index.lock — недопустимая ссылка. Восстановите Git metadata вручную. Цель ссылки не затрагивается.' },
  Missing: { state: 'Missing', path: nativePath, message: 'index.lock отсутствует. Для продолжения нажмите «Повторить».' }
};
try {
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs'));
  context = await chromium.launchPersistentContext(join(output, 'owned-profile'), { channel: 'chrome', headless: false, viewport: null, args: ['--start-maximized'] });
  await context.route('**/api/**', async route => {
    const request = route.request(), path = new URL(request.url()).pathname, method = request.method();
    if (method === 'GET' && path === prefix + '/removal-queue') return route.fulfill({ json: { items: [job] } });
    if (method === 'GET' && path === lockPath) {
      if (holdRead) await holdRead.promise;
      return route.fulfill({ json: views[state] });
    }
    if (method === 'POST' && path === lockPath + '/clear') {
      const body = request.postDataJSON(); posts.push({ path, body });
      assert.equal(body.snapshot, snapshot); assert.equal(body.confirmGitStopped, true);
      commands.set(body.requestId, { requestId: body.requestId, state: 'Completed', result: { removed: true, path: nativePath, message: 'Подтверждённый index.lock удалён. Worktree не удалялся; для продолжения нажмите «Повторить».' } });
      state = 'Missing';
      if (loseAck) { loseAck = false; return route.abort('failed'); }
      return route.fulfill({ json: commands.get(body.requestId) });
    }
    if (method === 'GET' && path.startsWith(lockPath + '/receipts/')) {
      const id = path.split('/').at(-1); receiptReads.push(id); return route.fulfill({ json: commands.get(id) });
    }
    errors.push(`Unexpected fixture request ${method} ${path}`); return route.abort();
  });
  page = context.pages()[0]; page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(`http://127.0.0.1:${server.address().port}`, { waitUntil: 'domcontentloaded' });
  const parent = page.locator('tg-worktree-remove'), decision = parent.locator('.row-decision'), widget = decision.locator('tg-worktree-git-lock');
  await decision.getByRole('button', { name: 'Повторить', exact: true }).waitFor();
  assert(!(await decision.innerText()).includes('AInbox'));
  await page.screenshot({ path: join(output, 'fixture-local-retry.png') });
  const inspect = widget.getByRole('button', { name: 'Проверить Git-lock', exact: true });
  holdRead = Promise.withResolvers(); await inspect.focus(); await page.keyboard.press('Enter');
  await widget.getByRole('button', { name: 'Проверяем Git-lock…', exact: true }).waitFor();
  assert(await parent.getByRole('button', { name: 'Текущая операция', exact: true }).isEnabled());
  holdRead.resolve(); holdRead = null;
  const clear = widget.getByRole('button', { name: 'Удалить подтверждённый lock…', exact: true });
  await clear.waitFor(); assert(await clear.isDisabled());
  await page.screenshot({ path: join(output, 'fixture-lock-confirmation.png') });
  await widget.getByRole('checkbox').check(); assert(await clear.isEnabled());
  page.once('dialog', dialog => dialog.dismiss()); await clear.click(); assert.equal(posts.length, 0);
  checks.push('Local repair/retry without AInbox; independent navigation while GET delayed; Enter/busy; explicit checkbox and cancel confirmation do not mutate');
  for (const next of ['Busy', 'Unsafe']) {
    state = next; await inspect.click(); await widget.getByText(views[next].message, { exact: true }).waitFor();
    assert.equal(await clear.count(), 0); await page.screenshot({ path: join(output, `fixture-lock-${next.toLowerCase()}.png`) });
  }
  state = 'Unconfirmed'; await inspect.click(); await clear.waitFor(); await widget.getByRole('checkbox').check();
  loseAck = true; page.once('dialog', dialog => dialog.accept()); await clear.click();
  const status = widget.getByRole('button', { name: 'Узнать статус очистки lock', exact: true }); await status.waitFor();
  assert.equal(posts.length, 1); const id = posts[0].body.requestId;
  await page.screenshot({ path: join(output, 'fixture-lost-response.png') });
  await page.reload({ waitUntil: 'domcontentloaded' });
  await status.waitFor(); await status.focus(); await page.keyboard.press('Space');
  await widget.getByRole('status').filter({ hasText: 'Подтверждённый index.lock удалён' }).waitFor();
  assert.deepEqual(receiptReads, [id]); assert.equal(posts.length, 1);
  assert(await decision.getByRole('button', { name: 'Повторить', exact: true }).isVisible());
  checks.push('Busy/link have explicit recovery and no clear; lost POST response survives reload; original receipt GET only, no second POST or automatic worktree retry');
  await inspect.click(); await widget.getByText(views.Missing.message, { exact: true }).waitFor();
  assert.equal(await clear.count(), 0);
  await page.screenshot({ path: join(output, 'fixture-cleared-no-removal.png') });
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, fixture: true, realMutations: false, numericViewport: false, checks, posts, receiptReads, errors }, null, 2));
  console.log('PASS visible maximized Chrome Git-lock fixture: ' + output);
} catch (error) {
  try { await page?.screenshot({ path: join(output, 'fixture-failure.png'), timeout: 5000 }); } catch {}
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, error: error.message, checks, posts, receiptReads, errors }, null, 2)); throw error;
} finally { await context?.close(); await new Promise(resolve => server.close(resolve)); }
