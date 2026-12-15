import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { createHash } from 'node:crypto';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', project = process.env.COMPACT_PROJECT ?? '37db93da-0111-4b8f-ba22-db7b003d91bb';
const fontOnly = process.argv.includes('--font-only'), fontPath = '/fonts/material-symbols-rounded-10ecc147.woff2';
const directFont = process.argv.includes('--font-direct');
const scopedRouting = process.argv.includes('--scoped-routing');
assert(!directFont || fontOnly, '--font-direct is confined to the static font diagnostic');
const result = { diagnosticsOnly: true, controlledFontDocument: fontOnly, directFont, scopedRouting, routes: [], requests: [], events: [], writes: [], errors: [] }, pending = new Map();
let owned, page;
const address = raw => { const url = new URL(raw, base); return url.origin + url.pathname; }; // Never log headers, body or query values.
async function bounded(operation, name, ms = 5000) { let timer; try { return await Promise.race([operation, new Promise((_, reject) => timer = setTimeout(() => reject(new Error('Diagnostic deadline: ' + name)), ms))]); } finally { clearTimeout(timer); } }
try {
  const sessionFile = join(output, 'session.json');
  await promisify(execFile)('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', resolve('tests/WorktreeCatalogSmoke/read-session-lock-state.ps1'), '-OutputPath', sessionFile], { timeout: 15000 });
  result.session = JSON.parse(await readFile(sessionFile, 'utf8')); assert.equal(result.session.lockState, 'Unlocked');
  if (fontOnly) {
    const started = Date.now(), response = await fetch(base + fontPath, { signal: AbortSignal.timeout(15000) });
    const bytes = Buffer.from(await response.arrayBuffer());
    result.fontHttp = { status: response.status, type: response.headers.get('content-type'), bytes: bytes.length, milliseconds: Date.now() - started, sha256: createHash('sha256').update(bytes).digest('hex') };
    const file = await readFile(resolve('artifacts/todo-graph/wwwroot', fontPath.slice(1)));
    assert.equal(result.fontHttp.sha256, createHash('sha256').update(file).digest('hex'), 'Actual HTTP font must match the installed asset');
  }
  const module = process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs');
  const { chromium } = await import(pathToFileURL(module));
  owned = await launchChrome(chromium, output);
  const context = await owned.browser.newContext({ viewport: null }); page = await context.newPage();
  page.on('pageerror', error => result.errors.push(error.message));
  page.on('domcontentloaded', () => result.events.push({ name: 'domcontentloaded', at: new Date().toISOString() }));
  page.on('load', () => result.events.push({ name: 'load', at: new Date().toISOString() }));
  page.on('request', request => { const row = { address: address(request.url()), method: request.method(), type: request.resourceType(), at: new Date().toISOString() }; result.requests.push(row); pending.set(request, row); });
  page.on('response', response => { const row = pending.get(response.request()); if (row) row.status = response.status(); });
  page.on('requestfinished', request => { const row = pending.get(request); if (row) row.finishedAt = new Date().toISOString(); pending.delete(request); });
  page.on('requestfailed', request => { const row = pending.get(request); if (row) { row.failure = request.failure()?.errorText; row.finishedAt = new Date().toISOString(); } pending.delete(request); });
  if (scopedRouting) {
    const origin = new URL(base).origin.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    await context.route(new RegExp(`^(?!${origin}(?:/|$))https?://`), route => route.abort());
  }
  await context.route(directFont ? '**/__readonly-font-diagnostic' : scopedRouting ? new URL('/api/**', base).href : '**/*', async route => {
    const request = route.request(), url = new URL(request.url());
    const record = { address: address(request.url()), at: new Date().toISOString() }; result.routes.push(record);
    if (fontOnly && url.origin === new URL(base).origin && url.pathname === '/__readonly-font-diagnostic') return route.fulfill({ contentType: 'text/html; charset=utf-8', body: `<!doctype html><meta charset="utf-8"><title>Font diagnostic, not TodoGraph UI</title><style>@font-face{font-family:diagnostic-icons;font-style:normal;font-weight:100 700;font-display:block;src:url('${fontPath}') format('woff2')}[data-font-fixture]{font-family:diagnostic-icons;font-size:24px}</style><h1>Проверка локального шрифта иконок</h1><p>Статическая диагностическая страница без TodoGraph и плагинов.</p><span data-font-fixture>delete_outline</span>` });
    if (['http:', 'https:'].includes(url.protocol) && url.origin !== new URL(base).origin) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { result.writes.push(url.pathname); return route.abort(); }
    try { await route.continue(); record.continuedAt = new Date().toISOString(); }
    catch (error) { record.error = error.message; throw error; }
  });
  const started = Date.now();
  try { await page.goto(fontOnly ? base + '/__readonly-font-diagnostic' : `${base}/projects/${project}`, { timeout: 30000 }); result.navigation = { completed: true, milliseconds: Date.now() - started }; }
  catch (error) { result.navigation = { completed: false, milliseconds: Date.now() - started, error: error.message }; }
  result.pendingAfterNavigation = [...pending.values()].map(row => ({ ...row }));
  try {
    result.dom = await bounded(page.evaluate(() => {
      const owner = document.querySelector('tg-worktree-catalog'), root = owner?.shadowRoot;
      return { readyState: document.readyState, visible: document.visibilityState, focused: document.hasFocus(), width: innerWidth, height: innerHeight,
        appRoot: !!document.querySelector('app-root'), owner: !!owner, ownerLoaded: owner?.loaded, cardCount: root?.querySelectorAll('.worktree-card').length ?? 0,
        fonts: document.fonts.status, fontFaces: [...document.fonts].map(face => ({ family: face.family, status: face.status })), scripts: [...document.scripts].filter(node => node.src).map(node => new URL(node.src).pathname),
        styles: [...document.querySelectorAll('link[rel=stylesheet]')].map(node => ({ path: new URL(node.href).pathname, sheet: !!node.sheet })),
        images: [...document.images].filter(node => !node.complete).map(node => new URL(node.src).pathname) };
    }), 'page state');
  } catch (error) { result.domError = error.message; }
  await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
  if (result.dom?.cardCount > 0 || fontOnly && result.navigation.completed) {
    try { await page.screenshot({ path: join(output, 'installed-diagnostic.png'), timeout: 10000 }); result.screenshot = 'installed-diagnostic.png'; }
    catch (error) { result.screenshotError = error.message; }
  }
} catch (error) { result.failure = error.stack; process.exitCode = 1; }
finally {
  await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
  if (owned) await owned.close().catch(error => { result.closeError = error.message; });
  await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
}
console.log(JSON.stringify({ output, navigation: result.navigation, dom: result.dom, pending: result.pendingAfterNavigation, failure: result.failure }, null, 2));
if (!result.navigation?.completed) process.exitCode = 1;
