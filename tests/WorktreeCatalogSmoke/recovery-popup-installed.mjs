import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Read-only installed verification.');
const output = resolve(process.argv[2]); await mkdir(output);
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const requestId = '37eb94d1-49c2-42f9-9ea9-5a0abda6f396';
const queuePath = `/api/plugins/git-worktrees/projects/${projectId}/removal-queue`;
const get = async path => { const r = await fetch(base + path, { signal: AbortSignal.timeout(10000) }); assert(r.ok, `${path}: ${r.status}`); return r.json(); };
const progressFirst = process.argv.includes('--progress-first');
const result = { writes: [], errors: [], screenshots: [], numericWindowSizesSet: false, runningIsClientOnlyFixture: true, navigationRouting: false, progressFirst };
// Availability observedAt is per-read evidence, not a durable queue mutation.
const durableView = job => ({ ...job, archive: job.archive ? { ...job.archive, archives: job.archive.archives.map(({ availability, ...file }) => file) } : job.archive });
let browser, page;
try {
  result.version = (await get('/api/plugins')).plugins.find(p => p.id === 'git-worktrees')?.version;
  assert.equal(result.version, '2.2.6', 'Do not mix evidence across installed generations.');
  const queue = await get(queuePath), job = queue.items.find(j => j.requestId === requestId);
  assert(job?.state === 'Unknown' && job.recovery?.canContinue && job.recovery.canDeleteBranch && !job.recovery.deleteBranch);
  result.original = job;
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'], timeout: 20000 });
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  // No Playwright/CDP network routing during navigation or capture. The local
  // guard blocks writes before network dispatch; ordinary GET uses native fetch.
  await context.addInitScript(({ queuePath }) => {
    const state = window.__worktreeRecoveryCheck = { writes: [], fixture: null };
    const allowed = method => ['GET', 'HEAD', 'OPTIONS'].includes(method.toUpperCase());
    const denied = (method, raw) => { state.writes.push({ method, path: new URL(raw, location.href).pathname }); throw new Error('Verification blocked a network write.'); };
    const originalFetch = window.fetch.bind(window);
    window.fetch = (input, init) => {
      const method = init?.method ?? input?.method ?? 'GET', url = new URL(typeof input === 'string' || input instanceof URL ? input : input.url, location.href);
      if (!allowed(method)) return Promise.reject().catch(() => denied(method, url));
      if (state.fixture && url.origin === location.origin && url.pathname === queuePath) return Promise.resolve(new Response(JSON.stringify(state.fixture), { status: 200, headers: { 'Content-Type': 'application/json' } }));
      return originalFetch(input, init);
    };
    const open = XMLHttpRequest.prototype.open, send = XMLHttpRequest.prototype.send;
    XMLHttpRequest.prototype.open = function(method, url, ...rest) { this.__verificationRequest = { method, url }; return open.call(this, method, url, ...rest); };
    XMLHttpRequest.prototype.send = function(...args) { const req = this.__verificationRequest; if (req && !allowed(req.method)) return denied(req.method, req.url); return send.apply(this, args); };
    navigator.sendBeacon = url => { state.writes.push({ method: 'BEACON', path: new URL(url, location.href).pathname }); return false; };
  }, { queuePath });
  page = await context.newPage(); page.setDefaultTimeout(20000);
  page.on('pageerror', e => result.errors.push(e.message));
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 20000 });
  const catalog = page.locator('tg-worktree-catalog');
  await catalog.getByRole('searchbox', { name: 'Поиск worktree', exact: true }).fill(job.branch);
  const row = catalog.locator('.worktree-card').filter({ hasText: job.branch }).first(), widget = row.locator('tg-worktree-remove');
  const entry = widget.locator('.removal-entry');
  const trigger = entry.getByRole('button', { name: 'Продолжить архивирование…', exact: true });
  await trigger.waitFor(); await row.scrollIntoViewIfNeeded();
  assert.equal(await entry.locator('input[type=checkbox], .row-decision, .removal-state').count(), 0);
  const shot = async name => { const path = join(output, name + '.png'); await page.screenshot({ path, timeout: 15000 }); result.screenshots.push(path); };
  const showProgress = async () => {
    const fixture = { ...queue, items: queue.items.map(j => j.requestId === requestId ? { ...j, state: 'Running', recovery: null } : j) };
    await page.evaluate(fixture => { window.__worktreeRecoveryCheck.fixture = fixture; const mark = document.createElement('p'); mark.id = 'verification-fixture-label'; mark.textContent = 'Клиентский тест: выполнение удаления (серверное состояние не изменено)'; mark.style.cssText = 'background:#fff0c2;padding:12px;'; document.body.prepend(mark); }, fixture);
    const progress = entry.locator('.removal-progress'); await progress.waitFor();
    assert.equal(await progress.getAttribute('aria-busy'), 'true');
    assert.equal(await entry.locator('.removal-state').count(), 0);
    result.progressGeometry = await progress.evaluate(n => ({ width: n.getBoundingClientRect().width, height: n.getBoundingClientRect().height, label: n.getAttribute('aria-label') }));
    await shot('running-preloader-client-fixture');
    await page.evaluate(() => { window.__worktreeRecoveryCheck.fixture = null; document.getElementById('verification-fixture-label')?.remove(); });
    await trigger.waitFor();
  };
  if (progressFirst) await showProgress();
  await shot('recovery-compact-real');
  await trigger.click();
  const dialog = widget.getByRole('dialog', { name: 'Продолжить архивирование?', exact: true });
  await dialog.waitFor();
  const checkbox = dialog.getByRole('checkbox', { name: 'Удалить локальную ветку', exact: true });
  assert.equal(await checkbox.isChecked(), false);
  result.typography = await checkbox.evaluate(n => ({ label: getComputedStyle(n.parentElement).fontSize, input: getComputedStyle(n).fontSize }));
  assert(parseFloat(result.typography.label) >= 14);
  result.realRecovery = { compact: true, popup: true, defaultOff: true, localToggle: false, closedWithoutDecision: false };
  await shot('recovery-popup-default-real');
  await checkbox.check();
  await dialog.getByText('История ветки будет сохранена в ZIP. Восстановить ветку можно отдельно от файлов.', { exact: true }).waitFor();
  result.realRecovery.localToggle = true;
  await shot('recovery-popup-branch-real');
  await checkbox.uncheck(); await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  assert.equal(await dialog.isVisible(), false);
  result.realRecovery.closedWithoutDecision = true;
  if (!progressFirst) await showProgress();
  await shot('final-recovery-compact-real');
  result.writes = await page.evaluate(() => window.__worktreeRecoveryCheck.writes);
  assert.deepEqual(durableView((await get(queuePath)).items.find(j => j.requestId === requestId)), durableView(job), 'Live job changed; do not claim read-only proof.');
  assert.equal((await get('/api/plugins')).plugins.find(p => p.id === 'git-worktrees')?.version, result.version);
  assert.deepEqual(result.writes, []); assert.deepEqual(result.errors, []);
  result.passed = true; console.log('PASS real recovery popup/default-off/local toggle/no writes + labeled client-only Running: ' + output);
} catch (error) {
  result.passed = false; result.error = error.message;
  if (page) { try { result.writes = await page.evaluate(() => window.__worktreeRecoveryCheck?.writes ?? []); } catch { } }
  if (result.original) { try { result.liveJobUnchanged = JSON.stringify(durableView((await get(queuePath)).items.find(j => j.requestId === requestId))) === JSON.stringify(durableView(result.original)); } catch (e) { result.liveReadbackError = e.message; } }
  if (page) { try { result.page = { url: page.url(), text: (await page.locator('body').innerText({ timeout: 3000 })).slice(-12000) }; } catch { } }
  throw error;
} finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await browser?.close(); }
