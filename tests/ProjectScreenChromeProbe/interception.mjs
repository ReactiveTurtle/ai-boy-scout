import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
assert(process.env.PLAYWRIGHT_MODULE, 'Select an existing Playwright module.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: true });
const serverComparison = process.argv[3] === '--servers';
const result = { startedAt: new Date().toISOString(), profile: join(output, 'normal-chrome-profile'),
  comparison: serverComparison ? 'node-vs-aspnet' : 'request-interception',
  ordinaryVisibleChrome: true, todoGraph: false, legs: [], requests: [], passed: false };
const save = () => writeFile(join(output, 'comparison.json'), JSON.stringify(result, null, 2));
const bounded = async (operation, ms, label) => {
  let timer;
  try { return await Promise.race([operation, new Promise((_, reject) => { timer = setTimeout(() => reject(new Error(`${label}: deadline ${ms}ms`)), ms); })]); }
  finally { clearTimeout(timer); }
};
const document = `<!doctype html><html lang="ru"><meta charset="utf-8"><title>Request interception control</title>
<h1>Проверка перехвата запросов</h1><p>Одна и та же простая страница. Без TodoGraph и плагинов.</p>
<button type="button" onclick="document.getElementById('outcome').textContent='Готово'">Проверить</button><p role="status" id="outcome"></p></html>`;
const server = createServer((request, response) => {
  const url = new URL(request.url, 'http://localhost');
  result.requests.push({ at: new Date().toISOString(), path: url.pathname, leg: url.searchParams.get('leg'), method: request.method, userAgent: request.headers['user-agent'] });
  response.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store', Connection: 'close', ...(serverComparison ? { 'Content-Length': Buffer.byteLength(document) } : {}) }); response.end(document);
});
await new Promise((ok, fail) => { server.once('error', fail); server.listen(0, '127.0.0.1', ok); });
const origin = 'http://127.0.0.1:' + server.address().port;
result.origin = origin; let chrome, aspnet, aspnetOrigin;
const htmlHash = createHash('sha256').update(document).digest('hex').toUpperCase();
async function aspnetRequests() {
  const response = await fetch(aspnetOrigin + '/_probe/requests', { signal: AbortSignal.timeout(5000) });
  assert(response.ok, 'ASP.NET request trace is unavailable.');
  result.aspnetRequests = await response.json(); return result.aspnetRequests;
}
try {
  const preflight = await fetch(origin + '/probe?leg=node-preflight', { signal: AbortSignal.timeout(10000) });
  assert(preflight.ok && (await preflight.text()) === document, 'Node HTTP preflight failed.');
  result.preflight = true; await save();
  if (serverComparison) {
    await writeFile(join(output, 'document.html'), document);
    const dll = resolve('tests/ProjectScreenChromeProbe/AspNet/bin/Release/net10.0/AspNetProbe.dll');
    aspnet = spawn('dotnet', [dll, output, join(output, 'document.html')], { windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
    result.aspnetProcessId = aspnet.pid; result.aspnetStdout = ''; result.aspnetStderr = '';
    aspnet.stdout.on('data', data => { result.aspnetStdout = (result.aspnetStdout + data).slice(-16000); });
    aspnet.stderr.on('data', data => { result.aspnetStderr = (result.aspnetStderr + data).slice(-16000); });
    aspnet.on('error', error => { result.aspnetSpawnError = error.message; }); await save();
    const deadline = Date.now() + 15000; let address;
    while (Date.now() < deadline) {
      try { address = JSON.parse(await readFile(join(output, 'aspnet-server.json'), 'utf8')); break; } catch { }
      if (result.aspnetSpawnError || aspnet.exitCode !== null) throw new Error('Owned ASP.NET server failed before readiness.');
      await new Promise(resolve => setTimeout(resolve, 50));
    }
    assert(address?.processId === aspnet.pid && /^http:\/\/127\.0\.0\.1:\d+$/.test(address.url), 'Owned ASP.NET readiness identity not confirmed.');
    aspnetOrigin = address.url; result.aspnetOrigin = aspnetOrigin;
    const response = await fetch(aspnetOrigin + '/probe?leg=aspnet-preflight', { signal: AbortSignal.timeout(10000) });
    const body = Buffer.from(await response.arrayBuffer());
    const receivedHash = createHash('sha256').update(body).digest('hex').toUpperCase();
    assert(response.ok && receivedHash === htmlHash && receivedHash === address.sha256, 'Node/ASP.NET HTML bytes differ.');
    result.identicalHtml = { passed: true, sha256: htmlHash, bytes: body.length }; await save();
  }
  process.env.PROJECT_CONTENT_CHROME_MODE = 'normal';
  const { chromium } = await import(pathToFileURL(resolve(process.env.PLAYWRIGHT_MODULE)));
  chrome = await launchChrome(chromium, output, { startupTimeout: 60000 });
  result.browserVersion = chrome.browser.version(); await save();
  const cases = serverComparison ? [{ mode: 'node', intercepted: true, origin }, { mode: 'aspnet', intercepted: true, origin: aspnetOrigin }] :
    [false, true].map(intercepted => ({ mode: intercepted ? 'with-route' : 'without-route', intercepted, origin }));
  for (const test of cases) {
    const { intercepted, origin: legOrigin } = test;
    const leg = { mode: test.mode, origin: legOrigin, intercepted, stage: 'create-context',
      startedAt: new Date().toISOString(), passed: false, events: [], routeEvents: [], errors: [], blocked: [] };
    result.legs.push(leg); await save(); let context;
    const mark = async stage => { leg.stage = stage; await save(); console.log(`${leg.mode}: ${stage}`); };
    try {
      context = await bounded(chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' }), 15000, 'Create owned context');
      if (intercepted) {
        await mark('enable-route');
        await bounded(context.route('**/*', async route => {
          const request = route.request(), url = new URL(request.url());
          const entry = { url: request.url(), method: request.method(), enteredAt: new Date().toISOString() }; leg.routeEvents.push(entry);
          try {
            if (url.origin !== legOrigin || !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
              leg.blocked.push({ url: request.url(), method: request.method() }); await route.abort(); entry.outcome = 'blocked';
            } else { await route.continue(); entry.outcome = 'continued'; }
          } catch (error) { entry.error = error.message; leg.errors.push('Route: ' + error.message); }
          finally { entry.finishedAt = new Date().toISOString(); }
        }), 15000, 'Enable context route');
      }
      const page = await bounded(context.newPage(), 15000, 'Create owned page'); page.setDefaultTimeout(15000);
      page.on('pageerror', error => leg.errors.push(error.message));
      page.on('request', request => leg.events.push({ kind: 'request', url: request.url(), at: new Date().toISOString() }));
      page.on('response', response => leg.events.push({ kind: 'response', url: response.url(), status: response.status(), headers: response.headers(), at: new Date().toISOString() }));
      page.on('requestfailed', request => leg.events.push({ kind: 'failed', url: request.url(), error: request.failure()?.errorText, at: new Date().toISOString() }));
      await mark('maximize'); await bounded(page.bringToFront(), 15000, 'Activate owned page');
      const control = await bounded(context.newCDPSession(page), 15000, 'Window CDP session');
      try {
        const { windowId } = await bounded(control.send('Browser.getWindowForTarget'), 15000, 'Get own window');
        await bounded(control.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }), 15000, 'Maximize own window');
      } finally { await bounded(control.detach(), 5000, 'Detach window control'); }
      await mark('navigate'); const navigationStarted = Date.now();
      await page.goto(legOrigin + '/probe?leg=' + leg.mode, { waitUntil: 'domcontentloaded', timeout: 60000 });
      leg.navigationMilliseconds = Date.now() - navigationStarted;
      assert.equal(await bounded(page.title(), 5000, 'Read document title'), 'Request interception control');
      await mark('click'); await page.getByRole('button', { name: 'Проверить', exact: true }).click();
      await page.getByRole('status').filter({ hasText: 'Готово' }).waitFor();
      leg.viewport = await bounded(page.evaluate(() => ({ width: innerWidth, height: innerHeight, visible: document.visibilityState, focused: document.hasFocus() })), 5000, 'Read viewport');
      await mark('screenshot'); await page.screenshot({ path: join(output, leg.mode + '.png'), timeout: 15000 });
      assert.deepEqual(leg.errors, []); assert.deepEqual(leg.blocked, []);
      if (intercepted) assert(leg.routeEvents.some(entry => entry.url.includes('/probe?leg=' + leg.mode) && entry.outcome === 'continued'), 'Intercepted request was not actually continued.');
      const observedRequests = leg.mode === 'aspnet' ? await aspnetRequests() : result.requests;
      assert(observedRequests.some(request => request.leg === leg.mode), 'Browser did not reach the actual server.');
      leg.passed = true; await mark('checks-passed');
    } catch (error) { leg.error = error.stack; await save(); console.error(leg.mode + ': ' + error.message); }
    finally {
      if (context) {
        try { await bounded(context.unrouteAll({ behavior: 'wait' }), 10000, 'Drain own route handlers'); }
        catch (error) { leg.drainError = error.message; leg.passed = false; }
        try { await bounded(context.close(), 10000, 'Close owned context'); }
        catch (error) { leg.closeError = error.message; leg.passed = false; }
      }
      if (leg.errors.length || leg.blocked.length) leg.passed = false;
      leg.finishedAt = new Date().toISOString(); await save();
    }
  }
} catch (error) { result.bootstrapError = error.stack; await save(); }
finally {
  if (chrome) { try { await bounded(chrome.close(), 15000, 'Close owned Chrome'); } catch (error) { result.closeError = error.message; } }
  if (aspnetOrigin) { try { await aspnetRequests(); } catch (error) { result.aspnetTraceError = error.message; } }
  if (aspnet && aspnet.exitCode === null) {
    try { const stopped = new Promise(resolve => aspnet.once('exit', resolve)); aspnet.kill(); await bounded(stopped, 10000, 'Stop owned ASP.NET probe'); result.aspnetStoppedByProbe = true; }
    catch (error) { result.serverCloseError = error.message; }
  }
  server.closeAllConnections(); await new Promise(resolve => server.close(resolve));
  result.passed = !result.bootstrapError && !result.closeError && !result.serverCloseError && !result.aspnetTraceError && result.legs.length === 2 && result.legs.every(leg => leg.passed);
  result.finishedAt = new Date().toISOString(); await save();
}
console.log(JSON.stringify({ output, passed: result.passed, browserVersion: result.browserVersion, bootstrapError: result.bootstrapError, closeError: result.closeError,
  legs: result.legs.map(({ mode, passed, stage, error, navigationMilliseconds, drainError, closeError }) => ({ mode, passed, stage, error, navigationMilliseconds, drainError, closeError })) }, null, 2));
if (!result.passed) process.exitCode = 1;
