import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Browser transport fixture; no real mutations.');
const [packagePath, destination] = process.argv.slice(2), output = resolve(destination);
await mkdir(output, { recursive: false });
const projectId = 'c0d8136a-1111-4444-8888-09c00efde302', directory = 'C:/owned-browser-fixture/work';
const prefix = `/api/plugins/git-worktrees/projects/${projectId}`, head = 'a'.repeat(40), branch = 'fixture/retry';
const model = { projectId, tree: { path: directory, exists: true, available: true, main: false, branch, head } };
const pageHtml = `<!doctype html><html lang="ru"><meta charset="utf-8"><title>Проверка очереди — браузерный fixture</title>
<style>@font-face{font-family:'Material Symbols Rounded';font-weight:100 700;src:url('/symbols.woff2')}html{font-size:100%}body{margin:24px;font-family:'Segoe UI',sans-serif;color:#173c2c;background:#f4f8f5}main{max-width:70rem}h1{font-size:1.5rem}</style>
<main><h1>Проверка повтора удаления</h1><p>Браузерный fixture: ответы API контролируются сценарием. Настоящие worktree, Git, ZIP и AInbox не изменяются.</p><tg-worktree-remove></tg-worktree-remove></main>
<script type="module">import '/main.js';document.querySelector('tg-worktree-remove').context=${JSON.stringify(model)};</script></html>`;
const server = createServer(async (req, res) => {
  try {
    if (req.url === '/') { res.setHeader('content-type', 'text/html; charset=utf-8'); res.end(pageHtml); }
    else if (req.url === '/main.js') { res.setHeader('content-type', 'text/javascript'); res.end(await readFile(join(resolve(packagePath), 'ui/main.js'))); }
    else if (req.url === '/symbols.woff2') { res.setHeader('content-type', 'font/woff2'); res.end(await readFile('src/TodoGraph.WebApp/public/fonts/material-symbols-rounded-10ecc147.woff2')); }
    else { res.statusCode = 404; res.end(); }
  } catch (error) { res.statusCode = 500; res.end(error.message); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
let context, page, jobs = [], holdAck = false, holdReads = false, loseAck = false;
let admission = Promise.withResolvers();
const pendingReads = [], pendingAcks = [], posts = [], errors = [], checks = [], commands = new Map();
const reply = (route, value) => route.fulfill({ json: value });
const releaseReads = async () => { holdReads = false; for (const route of pendingReads.splice(0)) await reply(route, { items: jobs }); };
try {
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs'));
  context = await chromium.launchPersistentContext(join(output, 'owned-profile'), { channel: 'chrome', headless: false, viewport: null, args: ['--start-maximized'] });
  await context.route('**/api/**', async route => {
    const request = route.request(), path = new URL(request.url()).pathname;
    if (request.method() === 'GET' && path === prefix + '/removal-queue') {
      if (holdReads) { pendingReads.push(route); return; }
      return reply(route, { items: jobs });
    }
    if (request.method() === 'GET' && path === '/api/plugins/git-worktrees/settings') return reply(route, { archiveRetentionDays: 30, revision: 'fixture' });
    if (request.method() === 'POST' && (path === prefix + '/removal-queue' || path.endsWith('/retry') && path.startsWith(prefix))) {
      const body = request.postDataJSON(); posts.push({ path, body });
      if (!commands.has(body.requestId)) {
        const jobId = path.endsWith('/retry') ? path.split('/').at(-2) : body.requestId;
        commands.set(body.requestId, { requestId: body.requestId, state: 'Completed', result: { requestId: jobId, state: 'Waiting' } });
      }
      admission.resolve();
      if (loseAck) { loseAck = false; return route.abort('failed'); }
      if (holdAck) { pendingAcks.push({ route, value: commands.get(body.requestId) }); return; }
      return reply(route, commands.get(body.requestId));
    }
    errors.push(`Unexpected fixture request ${request.method()} ${path}`); return route.abort();
  });
  page = context.pages()[0]; page.setDefaultTimeout(15000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(`http://127.0.0.1:${server.address().port}`, { waitUntil: 'domcontentloaded' });
  const widget = page.locator('tg-worktree-remove'), dialog = widget.locator('dialog.removal-dialog');
  const shot = name => page.screenshot({ path: join(output, name + '.png') });
  await widget.getByRole('button', { name: 'Удалить worktree…', exact: true }).click();
  holdAck = true;
  await dialog.locator('.removal-submit').click(); await admission.promise;
  await dialog.getByRole('button', { name: 'Добавляем в очередь…', exact: true }).waitFor();
  assert(!(await dialog.innerText()).includes('Читаем очередь'));
  await page.keyboard.press('Enter'); assert.equal(posts.length, 1);
  await shot('admission-browser-fixture');
  holdReads = true; holdAck = false;
  for (const pending of pendingAcks.splice(0)) await reply(pending.route, pending.value);
  await dialog.waitFor({ state: 'hidden' });
  assert.equal(await widget.evaluate(node => node.pending), null);
  checks.push('Confirmed admission closes dialog before delayed queue GET; truthful busy label; duplicate Enter blocked');
  await releaseReads();

  const jobId = posts[0].body.requestId;
  jobs = [{ requestId: jobId, directory, branch, head, state: 'Deferred', permanent: true, deleteBranch: true,
    message: 'Не удалось завершить удаление.\nThe process cannot access the file because it is being used by another process.',
    archive: { archives: [], deletionStarted: true, decisionKind: 'partial', mutationId: 'old-mutation', localRetry: true, canRetry: true } }];
  await page.reload({ waitUntil: 'domcontentloaded' });
  const rowDecision = widget.locator('.row-decision');
  await rowDecision.getByRole('button', { name: 'Повторить', exact: true }).waitFor();
  assert(!(await rowDecision.innerText()).includes('AInbox'));
  assert((await rowDecision.innerText()).includes('Сохранён ваш выбор удалить локальную ветку'));
  await rowDecision.getByRole('button', { name: 'Отменить продолжение', exact: true }).waitFor();
  await shot('partial-browser-fixture');
  await widget.getByRole('button', { name: 'Текущая операция', exact: true }).click();
  assert.equal(await dialog.locator('h2').innerText(), 'Удалить worktree?');
  loseAck = true; admission = Promise.withResolvers();
  await dialog.getByRole('button', { name: 'Повторить', exact: true }).click(); await admission.promise;
  const replay = dialog.getByRole('button', { name: 'Проверить исходный запрос', exact: true }); await replay.waitFor();
  assert(await dialog.isVisible());
  const pendingId = await widget.evaluate(node => node.pending.body.requestId);
  assert.equal(pendingId, posts.at(-1).body.requestId);
  await shot('lost-ack-browser-fixture');
  holdReads = true; await replay.click(); await dialog.waitFor({ state: 'hidden' });
  await widget.locator('.removal-progress').waitFor();
  assert.equal(await rowDecision.count(), 0, 'Stale partial must not offer a second retry after acknowledged admission');
  assert.equal(posts.at(-1).body.requestId, pendingId); assert.equal(posts.at(-2).body.requestId, pendingId);
  assert.equal(commands.size, 2, 'Lost ACK created a third admitted command');
  jobs = [{ ...jobs[0], archive: { ...jobs[0].archive, mutationId: 'new-mutation' } }];
  await releaseReads();
  await rowDecision.getByRole('button', { name: 'Повторить', exact: true }).waitFor();
  await page.waitForFunction(node => !node.acceptedRemoval, await widget.elementHandle());
  checks.push('Direct retry without AInbox footer, original delete-branch warning/cancel visible; lost ACK preserves UUID/modal, exact replay closes before GET, repeated partial clears accepted spinner');
  jobs = [{ ...jobs[0], state: 'Unknown', archive: { ...jobs[0].archive, canRetry: false, localRetry: false } }];
  await page.reload({ waitUntil: 'domcontentloaded' });
  await widget.getByRole('button', { name: 'Продолжить архивирование…', exact: true }).click();
  await widget.getByRole('button', { name: 'Проверить остатки', exact: true }).first().waitFor();
  assert.equal(await widget.getByRole('button', { name: 'Повторить', exact: true }).count(), 0);
  checks.push('Unknown exposes check rather than destructive retry');
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, fixture: true, realMutations: false, numericViewport: false, checks, posts, errors }, null, 2));
  console.log('PASS visible maximized Chrome retry/admission fixture; no real mutations: ' + output);
} catch (error) {
  try { await page?.screenshot({ path: join(output, 'failure-browser-fixture.png'), timeout: 5000 }); } catch {}
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, fixture: true, error: error.message, checks, posts, errors }, null, 2));
  throw error;
} finally {
  await context?.close(); await new Promise(resolve => server.close(resolve));
}
