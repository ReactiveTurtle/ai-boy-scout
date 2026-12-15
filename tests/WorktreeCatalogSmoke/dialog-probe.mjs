import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.env.COMPACT_OUTPUT ?? `artifacts/worktree-compact/dialog-probe-${Date.now()}`);
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
process.env.PROJECT_CONTENT_CHROME_MODE = 'normal';
const owned = await launchChrome(chromium, output), results = [];
async function frames(page) {
  return page.evaluate(async () => {
    const samples = []; let active = true;
    const ready = new Promise(done => { const tick = time => { if (!active) return; samples.push(time); if (samples.length === 5) done('five frames'); else requestAnimationFrame(tick); }; requestAnimationFrame(tick); });
    const outcome = await Promise.race([ready, new Promise(done => setTimeout(() => done('no five frames within 2s'), 2000))]); active = false;
    return { samples, outcome, visible: document.visibilityState, focused: document.hasFocus(), width: innerWidth, height: innerHeight };
  });
}
async function shot(page, result, name) {
  const start = Date.now();
  try { await page.screenshot({ path: join(output, name + '.png'), timeout: 5000 }); result[name] = { captured: true, milliseconds: Date.now() - start }; }
  catch (error) { result[name] = { error: error.message, milliseconds: Date.now() - start }; }
}
try {
  const context = await owned.browser.newContext({ viewport: null });
  for (const mode of process.argv.includes('--installed-only') ? ['installed-2.0.5'] : ['plain-native-dialog', 'installed-2.0.5']) {
    const result = { mode, blockedWrites: [], errors: [] }; results.push(result);
    const page = await context.newPage(); page.setDefaultTimeout(15000);
    page.on('pageerror', error => result.errors.push(error.message));
    try {
      await page.bringToFront();
      const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
      result.window = await cdp.send('Browser.getWindowBounds', { windowId });
      if (mode === 'plain-native-dialog') {
        await page.setContent('<!doctype html><html lang="ru"><title>Проверка HTML dialog</title><body><h1>Стандартный dialog без TodoGraph</h1><button onclick="document.querySelector(\'dialog\').showModal()">Открыть диалог</button><dialog aria-label="Контрольный диалог"><h2>Контрольный диалог</h2><label><input type="checkbox">Условие проверки</label><form method="dialog"><button>Закрыть</button></form></dialog></body></html>');
        result.before = await frames(page); await shot(page, result, 'plain-before');
        await page.getByRole('button', { name: 'Открыть диалог', exact: true }).click();
        await page.getByRole('dialog', { name: 'Контрольный диалог' }).getByRole('checkbox').check();
        result.after = await frames(page); await shot(page, result, 'plain-dialog');
      } else {
        const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
        await page.route('**/api/**', route => {
          if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
          result.blockedWrites.push(route.request().url()); return route.abort();
        });
        const json = async path => { const response = await page.request.get(base + path); assert(response.ok(), path); return response.json(); };
        const plugins = await json('/api/plugins'); result.version = plugins.plugins.find(p => p.id === 'git-worktrees')?.version;
        assert.equal(result.version, '2.0.5', 'Diagnostic baseline must be the unchanged installed version.');
        const projects = await json('/api/projects'), project = projects.find(p => /service.?management/i.test(p.name)); assert(project);
        const prefix = `/api/plugins/git-worktrees/projects/${project.id}`;
        const inventory = await json(prefix + '/catalog'), queue = await json(prefix + '/removal-queue');
        const tree = inventory.snapshot.worktrees.find(t => !t.isMainWorktree && t.exists && !t.locked && t.summary?.state === 'Ready' && t.summary.accessible !== false && !queue.items.some(j => j.directory === t.path && ['Waiting','Running','Unknown','AwaitingDecision','AwaitingDelivery','Deferred'].includes(j.state))); assert(tree);
        await page.goto(`${base}/projects/${project.id}`);
        const catalog = page.locator('tg-worktree-catalog'), row = catalog.locator('.worktree-card').filter({ has: page.locator('.tree-path > span').filter({ hasText: tree.path }) });
        const widget = row.locator('tg-worktree-remove'); await widget.getByRole('button', { name: 'Удалить…', exact: true }).waitFor();
        result.before = await frames(page); await shot(page, result, 'installed-before');
        await widget.getByRole('button', { name: 'Удалить…', exact: true }).click();
        const dialog = widget.getByRole('dialog', { name: 'Удаление worktree', exact: true }); await dialog.waitFor();
        await dialog.getByRole('checkbox', { name: 'Включая игнорируемые файлы' }).check();
        result.after = await frames(page); await shot(page, result, 'installed-dialog');
      }
    } catch (error) { result.failure = error.stack; }
    finally { await page.close().catch(error => result.closeError = error.message); }
  }
} finally { await writeFile(join(output, 'result.json'), JSON.stringify(results, null, 2)); await owned.close(); }
console.log(JSON.stringify({ output, results }, null, 2));
