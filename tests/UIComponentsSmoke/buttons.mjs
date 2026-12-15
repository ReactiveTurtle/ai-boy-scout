import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdir, readFile, readdir, writeFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { resolve, join, dirname } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const require = createRequire(import.meta.url), { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild'), sass = require('../../src/TodoGraph.WebApp/node_modules/sass');
const output = resolve(process.argv[2]); await mkdir(dirname(output), { recursive: true }); await mkdir(output);
const bundle = await build({ entryPoints: ['tests/UIComponentsSmoke/showcase.mjs'], bundle: true, write: false, format: 'esm', nodePaths: [resolve('src/TodoGraph.WebApp/node_modules')] });
const css = sass.compile('src/Plugins/UI/styles.scss').css;
const headingCss = sass.compileString("@use 'src/TodoGraph.WebApp/src/app/tokens' as *; h1 { font-size: $text-page; line-height: $leading-heading; }", { loadPaths: [resolve('.')] }).css;
const fontDirectory = resolve('artifacts/todo-graph/wwwroot/fonts'), fontName = (await readdir(fontDirectory)).find(name => name.startsWith('material-symbols-rounded-') && name.endsWith('.woff2'));
assert(fontName, 'Need installed local Material Symbols font.'); const font = await readFile(join(fontDirectory, fontName));
const document = `<!doctype html><html lang="ru"><meta charset="utf-8"><title>TodoGraph — компоненты UI</title><style>@font-face{font-family:'Material Symbols Rounded';font-weight:100 700;src:url('/font.woff2')}html{font-size:100%}body{font-family:Segoe UI,Arial,sans-serif;background:#f4f6f3;color:#1b2821;margin:0;padding:2rem}main{max-width:90rem;margin:auto}header{margin-bottom:2rem}header>p:first-child{color:#246b45;font-weight:650}h2{margin:2rem 0 1rem}.matrix{display:grid;grid-template-columns:8rem repeat(6,minmax(0,1fr));gap:1rem;align-items:center;background:white;border:1px solid #e3e9e4;border-radius:1rem;padding:1.5rem}.states{display:flex;flex-wrap:wrap;gap:1rem;align-items:center}${css}${headingCss}</style><body><script type="module" src="/showcase.mjs"></script></body></html>`;
await writeFile(join(output, 'showcase.html'), document); await writeFile(join(output, 'showcase.mjs'), bundle.outputFiles[0].text);
const server = createServer((req, res) => { res.setHeader('Content-Type', req.url === '/showcase.mjs' ? 'text/javascript' : req.url === '/font.woff2' ? 'font/woff2' : 'text/html; charset=utf-8'); res.end(req.url === '/showcase.mjs' ? bundle.outputFiles[0].text : req.url === '/font.woff2' ? font : document); });
await new Promise(r => server.listen(0, '127.0.0.1', r));
const disableGpu = process.argv.includes('--disable-gpu'), installed = process.argv.includes('--installed');
let browser; const result = { screenshots: [], errors: [], realApplicationOperations: false, disableGpu, installed };
try {
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE)); browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized', ...(disableGpu ? ['--disable-gpu'] : [])], timeout: 20000 });
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' }), page = await context.newPage();
  page.on('pageerror', e => result.errors.push(e.message));
  await page.goto(`http://127.0.0.1:${server.address().port}`, { timeout: 20000 });
  const matrix = page.getByRole('region', { name: 'Варианты кнопок' });
  // section with aria-label has the native region role.
  await matrix.waitFor(); assert.equal(await matrix.locator('button').count(), 18);
  const first = matrix.locator('button').first(); await first.click(); await page.keyboard.press('Enter'); await page.keyboard.press('Space');
  assert.equal(await page.locator('#clicks').innerText(), '3');
  const disabled = page.getByRole('button', { name: 'Недоступно', exact: true }); assert(await disabled.isDisabled());
  const busy = page.getByRole('button', { name: 'Архивируем…', exact: true }); assert(await busy.isDisabled());
  assert.equal(await busy.getAttribute('aria-busy'), 'true');
  assert.equal(await busy.locator('.tg-button-spinner').evaluate(n => getComputedStyle(n).animationName), 'none');
  await page.getByRole('button', { name: 'Проверяем…', exact: true }).click(); assert.equal(await page.locator('#clicks').innerText(), '4');
  await first.focus(); await page.keyboard.press('Tab');
  result.focusVisible = await page.evaluate(() => document.activeElement.matches(':focus-visible') && getComputedStyle(document.activeElement).outlineStyle !== 'none'); assert(result.focusVisible);
  result.buttons = await matrix.locator('button').evaluateAll(nodes => nodes.map(n => { const s = getComputedStyle(n); return { variant: n.dataset.variant, color: n.dataset.color, font: s.fontSize, foreground: s.color, background: s.backgroundColor, clipped: n.scrollWidth > n.clientWidth + 2 }; }));
  for (const button of result.buttons) { assert.equal(button.font, '14px'); assert(!button.clipped); }
  const luminance = color => { const values = color.match(/[\d.]+/g).slice(0, 3).map(Number).map(n => { const v = n / 255; return v <= .04045 ? v / 12.92 : ((v + .055) / 1.055) ** 2.4; }); return values[0] * .2126 + values[1] * .7152 + values[2] * .0722; };
  for (const button of result.buttons) { const bg = button.variant === 'outlined' ? 'rgb(255,255,255)' : button.background, a = luminance(button.foreground), b = luminance(bg); button.contrast = (Math.max(a, b) + .05) / (Math.min(a, b) + .05); assert(button.contrast >= 4.5, `${button.color}/${button.variant}: contrast ${button.contrast}`); }
  const png = join(output, 'buttons-catalog.png'); await page.screenshot({ path: png, timeout: 15000 }); result.screenshots.push(png);
  if (installed) {
    const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb', requestId = '1e834fc0-7f5b-492b-ac7b-9f78b5815e2f';
    const queuePath = `/api/plugins/git-worktrees/projects/${projectId}/removal-queue`, catalogPath = `/api/plugins/git-worktrees/projects/${projectId}/catalog`;
    const get = async path => { const response = await fetch(base + path, { signal: AbortSignal.timeout(10000) }); assert(response.ok); return response.json(); };
    result.installedVersion = (await get('/api/plugins')).plugins.find(p => p.id === 'git-worktrees')?.version; assert.equal(result.installedVersion, '2.3.3');
    const queue = await get(queuePath), source = queue.items.find(job => job.requestId === requestId), catalog = await get(catalogPath);
    assert(source?.state === 'Completed' && source.archive?.archives.some(file => file.complete && file.availability?.canRestore));
    const selected = source.archive.archives.find(file => file.complete && file.availability?.canRestore), app = await context.newPage();
    await app.addInitScript(() => {
      const state = window.__uiComponentCheck = { writes: [], fixtures: {} }, original = window.fetch.bind(window);
      window.fetch = (input, init) => { const url = new URL(typeof input === 'string' || input instanceof URL ? input : input.url, location.href), method = (init?.method ?? input?.method ?? 'GET').toUpperCase();
        if (!['GET', 'HEAD', 'OPTIONS'].includes(method)) { state.writes.push({ method, path: url.pathname }); return Promise.reject(new Error('Read-only UI verification blocked this request.')); }
        if (state.fixtures[url.pathname]) return Promise.resolve(new Response(JSON.stringify(state.fixtures[url.pathname]), { status: 200, headers: { 'Content-Type': 'application/json' } }));
        return original(input, init);
      };
      const open = XMLHttpRequest.prototype.open, send = XMLHttpRequest.prototype.send;
      XMLHttpRequest.prototype.open = function(method, url, ...rest) { this.__uiRequest = { method, url }; return open.call(this, method, url, ...rest); };
      XMLHttpRequest.prototype.send = function(...args) { const r = this.__uiRequest; if (r && !['GET', 'HEAD', 'OPTIONS'].includes(r.method.toUpperCase())) { state.writes.push({ method: r.method, path: new URL(r.url, location.href).pathname }); throw new Error('Read-only verification blocked request.'); } return send.apply(this, args); };
    });
    app.on('pageerror', e => result.errors.push(e.message)); app.setDefaultTimeout(20000);
    await app.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 20000 });
    const owner = app.locator('tg-worktree-catalog'); await owner.getByRole('searchbox', { name: 'Поиск worktree' }).fill(source.branch);
    const row = owner.locator('.worktree-card').filter({ hasText: source.branch }).first();
    const shot = async name => { const path = join(output, name + '.png'); await app.screenshot({ path, timeout: 15000 }); result.screenshots.push(path); };
    result.layout = [];
    const actionRow = async (state, labels, belowContributions = false) => {
      const handles = [];
      for (const label of labels) { const button = row.getByRole('button', { name: label, exact: true }); await button.waitFor(); handles.push(await button.elementHandle()); }
      // Independent queue widgets mount at different times. Wait for the final
      // row, then measure all buttons in one browser frame rather than mixing
      // the first button's placeholder-era Y with later loaded buttons.
      await app.waitForFunction(nodes => {
        const boxes = nodes.map(node => node.getBoundingClientRect());
        return boxes.every(box => box.width > 0 && box.height > 0 && Math.abs(box.y - boxes[0].y) <= 1);
      }, handles);
      const boxes = await app.evaluate(nodes => nodes.map(node => { const box = node.getBoundingClientRect(); return { x: box.x, y: box.y, width: box.width, height: box.height }; }), handles);
      const buttons = labels.map((label, index) => ({ label, ...boxes[index] }));
      for (let index = 1; index < buttons.length; index++) {
        assert(Math.abs(buttons[index].y - buttons[0].y) <= 1, `${state}: buttons are not on the same horizontal row`);
        assert(buttons[index].x >= buttons[index - 1].x + buttons[index - 1].width + 5, `${state}: buttons overlap or order changed`);
      }
      let contributionLayout;
      if (belowContributions) {
        contributionLayout = await row.locator('tg-worktree-remove').evaluate(node => {
          const shell = node.parentElement, mounts = shell.parentElement;
          const rect = element => { const box = element.getBoundingClientRect(); return { x: box.x, y: box.y, width: box.width, height: box.height, bottom: box.bottom }; };
          return { own: rect(node), others: [...mounts.children].filter(element => element !== shell && +element.style.order < +shell.style.order).map(rect).filter(box => box.height > 0) };
        });
        assert(contributionLayout.others.length > 0, 'No launch-status contribution observed; cannot prove relative placement');
        for (const panel of contributionLayout.others) assert(contributionLayout.own.y >= panel.bottom - 1, `${state}: controls remain beside launch statuses`);
      }
      result.layout.push({ state, buttons, contributionLayout });
    };
    await row.getByRole('button', { name: 'Восстановить worktree', exact: true }).waitFor();
    assert.equal(await row.getByRole('button', { name: 'Архивировать', exact: true }).count(), 0);
    assert.equal(await row.getByRole('button', { name: 'Восстановить ветку', exact: true }).count(), 0);
    await actionRow('real archive', ['Восстановить worktree', 'Удалить архив']);
    await shot('installed-archive-without-worktree-real');
    await row.getByRole('button', { name: 'Восстановить worktree', exact: true }).click();
    const restore = row.getByRole('dialog', { name: 'Восстановить worktree?', exact: true }); await restore.waitFor(); await shot('installed-full-restore-popup-real');
    await restore.getByRole('button', { name: 'Отмена', exact: true }).click();
    const fixtureQueue = structuredClone(queue), fixtureFile = fixtureQueue.items.find(job => job.requestId === requestId).archive.archives.find(file => file.id === selected.id);
    fixtureFile.restoredAt = new Date().toISOString();
    const fixtureCatalog = structuredClone(catalog);
    fixtureCatalog.snapshot.worktrees = fixtureCatalog.snapshot.worktrees.filter(tree => tree.path.replaceAll('\\', '/').toLowerCase() !== source.directory.replaceAll('\\', '/').toLowerCase());
    fixtureCatalog.snapshot.worktrees.push({ path: source.directory, branch: source.branch, head: source.head, exists: true, isMainWorktree: false, locked: false, prunable: false, summary: { state: 'Ready', accessible: true, isDirty: true, changedFileCount: 3, hasConflicts: false, upstreamState: 'None', ahead: 0, behind: 0, lastCommitAt: new Date().toISOString() } });
    const fixtures = { [queuePath]: fixtureQueue, [catalogPath]: fixtureCatalog };
    await app.evaluate(fixtures => { window.__uiComponentCheck.fixtures = fixtures; const mark = document.createElement('p'); mark.id = 'ui-fixture-label'; mark.textContent = 'КЛИЕНТСКИЙ ТЕСТ: восстановленный worktree. Серверные данные не изменены.'; mark.style.cssText = 'background:#fff2c6;padding:12px;'; (document.querySelector('main') ?? document.body).prepend(mark); }, fixtures);
    await row.getByRole('button', { name: 'Архивировать', exact: true }).waitFor();
    await row.locator('.status-badge').filter({ hasText: 'Worktree восстановлен' }).waitFor();
    assert.equal(await row.getByRole('button', { name: 'Удалить архив', exact: true }).count(), 1);
    assert.equal(await row.getByRole('button', { name: 'Удалить worktree…', exact: true }).count(), 1);
    await actionRow('restored fixture', ['Архивировать', 'Удалить архив', 'Удалить worktree…'], true);
    await shot('retained-archive-three-actions-client-fixture');
    await row.getByRole('button', { name: 'Архивировать', exact: true }).click();
    const archiveDialog = row.getByRole('dialog', { name: 'Архивировать worktree?', exact: true }); await archiveDialog.waitFor();
    await archiveDialog.getByRole('button', { name: 'Архивировать', exact: true }).waitFor({ state: 'visible' });
    await app.waitForFunction(node => node.retentionDays > 0, await row.locator('tg-worktree-remove').elementHandle());
    assert(await archiveDialog.getByRole('button', { name: 'Архивировать', exact: true }).isEnabled(), 'Archive submit did not become ready after retention read');
    assert.equal(await archiveDialog.getByRole('checkbox').count(), 0); await shot('archive-keeps-worktree-client-fixture');
    await archiveDialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
    await row.getByRole('button', { name: 'Удалить worktree…', exact: true }).click();
    const remove = row.getByRole('dialog', { name: 'Удалить worktree?', exact: true }); await remove.waitFor();
    const branch = remove.getByRole('checkbox', { name: 'Удалить локальную ветку', exact: true }); assert.equal(await branch.isChecked(), false); await branch.check(); await shot('delete-worktree-branch-choice-client-fixture');
    await remove.getByRole('button', { name: 'Закрыть', exact: true }).click();
    fixtureQueue.items.push({ requestId: '4c4a4b70-f0c6-40ce-9617-bf2b1f749187', directory: source.directory, branch: source.branch, head: source.head, state: 'Running', archiveOnly: true, permanent: false, archive: { archives: [] } });
    await app.evaluate(({ path, queue }) => { window.__uiComponentCheck.fixtures[path] = queue; document.getElementById('ui-fixture-label').textContent = 'КЛИЕНТСКИЙ ТЕСТ: архивирование выполняется. Реальная операция не запускалась.'; }, { path: queuePath, queue: fixtureQueue });
    const progress = row.getByRole('button', { name: 'Архивируем…', exact: true }); await progress.waitFor(); assert.equal(await progress.getAttribute('data-color'), 'yellow'); assert.equal(await progress.locator('.tg-button-spinner').count(), 1);
    await actionRow('running fixture', ['Архивируем…', 'Удалить архив'], true);
    await shot('archive-yellow-progress-client-fixture');
    const pending = fixtureQueue.items.at(-1); pending.state = 'Unknown'; pending.recovery = { state: 'AwaitingDecision', decisionId: '79c9876e-176d-43e8-a3a1-c165b7f5a627', inboxId: 7, canContinue: true, canDeleteBranch: true, canArchiveOnly: true, choiceVersion: 2 };
    await app.evaluate(({ path, queue }) => { window.__uiComponentCheck.fixtures[path] = queue; document.getElementById('ui-fixture-label').textContent = 'КЛИЕНТСКИЙ ТЕСТ: продолжение и отмена. Реальные решения не отправлялись.'; }, { path: queuePath, queue: fixtureQueue });
    await row.getByRole('button', { name: 'Продолжить архивирование…', exact: true }).waitFor();
    await actionRow('unknown fixture', ['Продолжить архивирование…', 'Удалить архив', 'Удалить worktree…', 'Отмена'], true);
    await shot('bottom-row-continuation-client-fixture');
    await app.evaluate(() => { window.__uiComponentCheck.fixtures = {}; document.getElementById('ui-fixture-label')?.remove(); });
    // Both the inventory AND the shared queue observer must have returned to
    // real data before labeling the final screenshot real. A visible restore
    // button alone can precede the queue poll and leave the fixture's badge.
    await app.waitForFunction(({ node, sourceId, archiveId, restoredAt }) => Array.isArray(node.queueItems) &&
      !node.queueItems.some(job => job.requestId === '4c4a4b70-f0c6-40ce-9617-bf2b1f749187') &&
      node.queueItems.find(job => job.requestId === sourceId)?.archive?.archives.find(file => file.id === archiveId)?.restoredAt === restoredAt,
      { node: await owner.elementHandle(), sourceId: requestId, archiveId: selected.id, restoredAt: selected.restoredAt });
    await row.getByRole('button', { name: 'Восстановить worktree', exact: true }).waitFor(); await shot('final-installed-real');
    result.blockedRequests = await app.evaluate(() => window.__uiComponentCheck.writes);
    result.blockedReadRefresh = result.blockedRequests.filter(r => /\/(catalog|sizes)\/refresh$/.test(r.path));
    assert.deepEqual(result.blockedRequests.filter(r => !/\/(catalog|sizes)\/refresh$/.test(r.path)), [], 'A destructive API action was attempted.');
    const stable = job => ({ ...job, archive: job.archive ? { ...job.archive, archives: job.archive.archives.map(({ availability, ...file }) => file) } : job.archive });
    assert.deepEqual(stable((await get(queuePath)).items.find(job => job.requestId === requestId)), stable(source));
    result.realArchivedPopup = true; result.clientOnlyStates = ['restored worktree/retained ZIP/horizontal buttons below launch panel', 'archive without deleting worktree/no branch checkbox/ready submit', 'delete worktree/branch checkbox default-off', 'yellow Archive progress on the same bottom row', 'Unknown continuation/cancel horizontal bottom controls'];
  }
  assert.deepEqual(result.errors, []); result.passed = true; console.log('PASS UI-003 18 variants, native keyboard/focus, disabled/busy, reduced-motion, contrast, typography: ' + output);
} catch (e) {
  result.passed = false; result.error = e.message;
  // Preserve the one authorized browser process's actual failure state. Never
  // relaunch Chrome automatically to replace a failed/partial visual check.
  const pages = browser?.contexts().flatMap(context => context.pages()) ?? [];
  const last = pages.at(-1);
  if (last && !last.isClosed()) {
    result.failureUrl = last.url();
    try { const png = join(output, 'failure-actual.png'); await last.screenshot({ path: png, timeout: 10000 }); result.screenshots.push(png); } catch (capture) { result.captureError = capture.message; }
    try { await writeFile(join(output, 'failure-page.html'), await last.content()); } catch { }
  }
  throw e;
}
finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await browser?.close(); await new Promise(r => server.close(r)); }
