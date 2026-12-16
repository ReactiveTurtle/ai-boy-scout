import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [packagePath, out] = process.argv.slice(2);
await mkdir(out, { recursive: true });
const manifest = JSON.parse(await readFile(join(packagePath, 'plugin.json'), 'utf8'));
const bundle = await readFile(join(packagePath, 'ui/main.js'));
const font = await readFile('src/TodoGraph.WebApp/public/fonts/material-symbols-rounded-10ecc147.woff2');
const projectId = crypto.randomUUID(), directory = 'C:\\owned-fixture\\linked', posts = [], errors = [];
let run = null, build = null, loseReply = true;
const at = () => new Date().toISOString();
const body = value => JSON.stringify(value);
const host = () => ({ directory, profileVersion: 'own-profile', bindingRevision: 1, providerId: manifest.id, canStart: false, canStop: false, independentComponents: true,
  observedAt: at(), launchPresentation: manifest.launchPresentation, services: manifest.launchPresentation.map(entry => ({ name: entry.component, state: 'NotStarted', processIds: [], ports: [], output: [], canStart: false, canStop: false, actions: [] })) });
const receipt = (id, command, state) => ({ controlContract: 'service-management-launch-control-v1', requestId: id, worktree: directory, component: 'ExtranetWeb', state, outcome: 'observed',
  ...(command.includes('build') ? { operationId: id, contract: 'sm-ui-build-only-v1' } : { runId: id }) });
const server = createServer(async (req, res) => {
  try {
    const url = new URL(req.url, 'http://fixture'); res.setHeader('Cache-Control', 'no-store');
    if (url.pathname === '/') {
      res.setHeader('Content-Type', 'text/html; charset=utf-8');
      return res.end(`<!doctype html><meta charset="utf-8"><title>Проверка канонического запуска</title><style>@font-face{font-family:'Material Symbols Rounded';src:url('/symbols.woff2') format('woff2')}body{font-family:Arial,sans-serif;background:#f8faf9;padding:24px;color:#18342d}section.fixture{display:flex;align-items:center;gap:12px;border-bottom:1px solid #d6e0db;padding:20px 0}h1{font-size:1.5rem}</style><h1>Проверка запуска · изолированная копия</h1><p>Контролируемые ответы. Настоящие приложения не запускаются.</p><section class="fixture"><strong>feature/own-ui-fixture</strong><tg-service-management-launch-summary></tg-service-management-launch-summary></section><script type="module">await import('/bundle.js');document.querySelector('tg-service-management-launch-summary').context=${body({ projectId, directory, tree: { path: directory, exists: true, available: true } })};</script>`);
    }
    if (url.pathname === '/bundle.js') { res.setHeader('Content-Type', 'text/javascript'); return res.end(bundle); }
    if (url.pathname === '/symbols.woff2') { res.setHeader('Content-Type', 'font/woff2'); return res.end(font); }
    if (url.pathname === '/favicon.ico') { res.statusCode = 204; return res.end(); }
    res.setHeader('Content-Type', 'application/json');
    if (req.method === 'POST') {
      const chunks = []; for await (const chunk of req) chunks.push(chunk);
      const input = JSON.parse(Buffer.concat(chunks).toString('utf8')); const command = url.pathname.split('/').at(-1);
      assert(url.pathname.includes('/launch-ui/')); posts.push({ command, input });
      assert.equal(input.directory, directory); assert.equal(input.expectedProfileVersion, 'own-profile'); assert.equal(input.expectedBindingRevision, 1);
      if (command === 'start') {
        run = { runId: input.requestId, component: input.component, mode: 'standalone', state: 'ready', active: true, ownerPid: 12345,
          manifestPath: 'C:\\owned-fixture\\receipt.json', observedAt: at(), checkedAt: at(), updatedAt: at(), checking: false };
        if (loseReply) { loseReply = false; res.statusCode = 409; return res.end(body({ outcome: 'unknown', requestId: input.requestId, message: 'Тестовая потеря ответа после принятия' })); }
      } else if (command === 'stop') { assert.equal(input.requestId, run.runId); run = { ...run, state: 'stopped', active: false, observedAt: at(), updatedAt: at() }; }
      else if (command === 'rebuild-ui') { assert.notEqual(input.requestId, run.runId); build = receipt(input.requestId, command, 'building'); }
      else throw new Error('Unexpected fixture command');
      return res.end(body(command === 'rebuild-ui' ? build : receipt(input.requestId, command, run.state)));
    }
    if (url.pathname === '/api/plugin-catalog') return res.end(body({ plugins: [{ id: manifest.id, name: manifest.name, contractVersion: '1.0', ownerProjectId: projectId }] }));
    if (url.pathname === '/api/plugin-catalog/' + manifest.id) return res.end(body({ ...manifest, available: true, ownerProjectId: projectId }));
    if (url.pathname.endsWith('/worktree/application')) return res.end(body(host()));
    if (url.pathname.endsWith('/worktree/application/recovery')) return res.end(body([])); // У этого fixture нет старых managed attempts.
    if (url.pathname.endsWith('/launch-observations')) return res.end(body({ contract: 'application-launch-observation-v1', sourceCoverage: 'sm-local-launch-schema1-only',
      worktree: directory, state: 'ready', complete: true, sequence: posts.length + 1, catalogObservedAt: at(), runs: run ? [{ ...run, observedAt: at(), checkedAt: at() }] : [] }));
    if (url.pathname.endsWith('/launch-control/status')) return res.end(body(receipt(url.searchParams.get('runId'), 'status', run?.state ?? 'not-found')));
    if (url.pathname.endsWith('/launch-control/build-status')) return res.end(body(build ?? receipt(url.searchParams.get('operationId'), 'build-status', 'not-found')));
    throw new Error('Unexpected fixture route: ' + req.method + ' ' + url.pathname);
  } catch (error) { errors.push(error.stack); res.statusCode = 500; res.end(body({ error: error.message })); }
});
await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
const origin = `http://127.0.0.1:${server.address().port}`;
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? join(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
let chrome;
try {
  chrome = await chromium.launchPersistentContext(join(out, 'chrome-profile'), { channel: 'chrome', headless: false, viewport: null, args: ['--start-maximized'] });
  const page = chrome.pages()[0]; page.on('pageerror', error => errors.push(error.message));
  await page.goto(origin);
  const widget = page.locator('tg-service-management-launch-summary');
  await widget.locator('.service-dot').nth(4).waitFor();
  await widget.locator('.indicator-group').press('Enter');
  const start = widget.getByRole('button', { name: 'Запустить ExtranetWeb', exact: true });
  await start.waitFor(); await start.click();
  await page.waitForFunction(() => !!document.querySelector('tg-service-management-launch-summary').intent.componentCommands?.ExtranetWeb);
  await page.evaluate(async () => { const w = document.querySelector('tg-service-management-launch-summary'); await w.observations.retry(); await w.load(true); await w.componentCommands.reconcile(); });
  await widget.getByRole('button', { name: 'Остановить ExtranetWeb', exact: true }).waitFor();
  assert.equal(posts.filter(item => item.command === 'start').length, 1);
  await page.screenshot({ path: join(out, 'native-ready.png') });
  await widget.getByRole('button', { name: 'Пересобрать UI', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('tg-service-management-launch-summary').state.services.find(item => item.name === 'ExtranetWeb').actions[0]?.operation?.state === 'Running');
  assert.notEqual(build.operationId, run.runId);
  build.state = 'succeeded';
  await page.evaluate(async () => { const w = document.querySelector('tg-service-management-launch-summary'); await w.actionCommands.reconcile(); });
  await widget.getByText('Готово', { exact: true }).waitFor();
  await page.screenshot({ path: join(out, 'native-rebuild.png') });
  await page.keyboard.press('Escape');
  await widget.locator('.indicator-group').focus(); await page.keyboard.press('Space');
  const stopReply = page.waitForResponse(response => response.request().method() === 'POST' && response.url().endsWith('/launch-ui/stop'));
  await widget.getByRole('button', { name: 'Остановить ExtranetWeb', exact: true }).click();
  await stopReply;
  await page.waitForFunction(() => !document.querySelector('tg-service-management-launch-summary').intent.componentCommands?.ExtranetWeb);
  assert.equal(posts.filter(item => item.command === 'stop').length, 1); assert.equal(posts.length, 3);
  assert.deepEqual(errors, []);
  await writeFile(join(out, 'result.json'), body({ passed: true, visibleChrome: true, viewportNull: true, actualProjectBundle: true, controlledRepliesOnly: true,
    fiveIndicators: true, lostResponseOriginalUuidNoReplay: true, independentBuildUuid: true, keyboardPopover: true, realServiceManagementStarted: false, installed: false, posts }));
  console.log('PASS actual project bundle / maximized Chrome / original UUID / GET-only recovery / build / exact Stop: ' + out);
} finally { await chrome?.close(); await new Promise(resolve => server.close(resolve)); }
