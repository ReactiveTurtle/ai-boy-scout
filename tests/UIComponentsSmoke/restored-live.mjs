import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve(process.argv[2]), expectedVersion = process.argv[3], verifyRestoredCard = process.argv.includes('--restored-card');
await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb', sourceId = '1e834fc0-7f5b-492b-ac7b-9f78b5815e2f';
const get = async path => { const response = await fetch(base + path, { signal: AbortSignal.timeout(10000) }); assert(response.ok); return response.json(); };
const queuePath = `/api/plugins/git-worktrees/projects/${projectId}/removal-queue`, catalogPath = `/api/plugins/git-worktrees/projects/${projectId}/catalog`;
const queue = await get(queuePath), source = queue.items.find(job => job.requestId === sourceId);
const catalog = await get(catalogPath);
assert(source?.archive?.archives.some(file => file.commands?.some(command => command.action === 'restore' && command.state === 'Completed')));
const result = { version: (await get('/api/plugins')).plugins.find(plugin => plugin.id === 'git-worktrees')?.version, writes: [], errors: [], realMutations: false };
let browser;
try {
  if (expectedVersion) assert.equal(result.version, expectedVersion);
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized', '--disable-gpu'] });
  const context = await browser.newContext({ viewport: null }), page = await context.newPage();
  page.setDefaultTimeout(20000);
  await page.addInitScript(() => {
    window.__restoredReadOnly = { writes: [], fixtures: {} };
    const original = window.fetch.bind(window);
    window.fetch = (input, init) => {
      const method = (init?.method ?? input?.method ?? 'GET').toUpperCase(), url = new URL(typeof input === 'string' || input instanceof URL ? input : input.url, location.href);
      if (!['GET', 'HEAD', 'OPTIONS'].includes(method)) { window.__restoredReadOnly.writes.push({ method, path: url.pathname }); return Promise.reject(new Error('Read-only restored UI check blocked this request.')); }
      if (window.__restoredReadOnly.fixtures[url.pathname]) return Promise.resolve(new Response(JSON.stringify(window.__restoredReadOnly.fixtures[url.pathname]), { status: 200, headers: { 'Content-Type': 'application/json' } }));
      return original(input, init);
    };
    const open = XMLHttpRequest.prototype.open, send = XMLHttpRequest.prototype.send;
    XMLHttpRequest.prototype.open = function(method, url, ...rest) { this.__restoredRequest = { method, url }; return open.call(this, method, url, ...rest); };
    XMLHttpRequest.prototype.send = function(...args) { const request = this.__restoredRequest; if (request && !['GET', 'HEAD', 'OPTIONS'].includes(request.method.toUpperCase())) { window.__restoredReadOnly.writes.push(request); throw new Error('Read-only UI check blocked XHR.'); } return send.apply(this, args); };
  });
  page.on('pageerror', error => result.errors.push(error.message));
  await page.goto(`${base}/projects/${projectId}`, { waitUntil: 'domcontentloaded', timeout: 20000 });
  const owner = page.locator('tg-worktree-catalog');
  await owner.getByRole('searchbox', { name: 'Поиск worktree' }).fill(source.branch);
  const row = owner.locator('.worktree-card').filter({ hasText: source.branch }).first();
  await row.waitFor();
  await row.getByRole('button', { name: 'Удалить worktree…', exact: true }).waitFor();
  result.buttons = await row.getByRole('button').allTextContents();
  result.widgets = await row.locator('tg-worktree-remove, tg-worktree-archive-actions').evaluateAll(nodes => nodes.map(node => ({ element: node.localName, context: node.context, queueError: node.queueError, job: node.job ? { requestId: node.job.requestId, state: node.job.state } : null })));
  result.chips = await row.locator('.row-tags').boundingBox(); result.title = await row.locator('.branch-value').boundingBox();
  const checkHeading = async state => {
    assert.equal(await row.locator('.worktree-name').innerText(), source.directory.replaceAll('\\', '/').split('/').at(-1));
    assert.equal(await row.locator('.branch-icon .material-symbols-rounded').innerText(), 'folder_copy');
    const branch = row.locator('.branch-name'); assert.equal(await branch.locator('.material-symbols-rounded').innerText(), 'account_tree');
    const text = await branch.innerText(); assert(text.trim().startsWith('(') && text.trim().endsWith(')') && text.includes(source.branch));
    const order = await row.locator('.branch-value').evaluate(node => [...node.children].map(child => child.className)); assert.deepEqual(order, ['worktree-name', 'branch-name']);
    const title = await row.locator('.branch-value').boundingBox(), chips = await row.locator('.row-tags').boundingBox();
    assert(chips.y >= title.y + title.height - 1, 'Chips remained alongside the title');
    (result.headingChecks ??= []).push({ state, title, chips, order });
  };
  if (verifyRestoredCard) await checkHeading('real restored card');
  await page.screenshot({ path: join(output, 'restored-live.png') });
  await writeFile(join(output, 'row-accessibility.txt'), await row.ariaSnapshot());
  await row.getByRole('button', { name: 'Удалить worktree…', exact: true }).click();
  const dialog = row.getByRole('dialog', { name: 'Удалить worktree?', exact: true }); await dialog.waitFor();
  assert.equal(await dialog.getByRole('checkbox', { name: 'Удалить локальную ветку', exact: true }).isChecked(), false);
  await page.screenshot({ path: join(output, 'restored-delete-popup-live.png') });
  await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  if (verifyRestoredCard) {
    const restoredFile = source.archive.archives.find(file => file.commands?.some(command => command.action === 'restore' && command.state === 'Completed'));
    const restore = restoredFile.commands.filter(command => command.action === 'restore' && command.state === 'Completed').at(-1);
    const fakeCatalog = structuredClone(catalog); fakeCatalog.snapshot.worktrees = fakeCatalog.snapshot.worktrees.filter(tree => tree.path.toLowerCase() !== source.directory.toLowerCase());
    fakeCatalog.observedAt = fakeCatalog.snapshot.observedAt = new Date(Date.parse(restore.finishedAt) - 60000).toISOString();
    const fixture = async (label, catalog, queue) => page.evaluate(({ label, catalogPath, catalog, queuePath, queue }) => {
      window.__restoredReadOnly.fixtures = { [catalogPath]: catalog, [queuePath]: queue };
      let mark = document.getElementById('restored-fixture-label'); if (!mark) { mark = document.createElement('p'); mark.id = 'restored-fixture-label'; mark.style.cssText = 'background:#fff2c6;padding:12px;'; (document.querySelector('main') ?? document.body).prepend(mark); }
      mark.textContent = 'КЛИЕНТСКИЙ ТЕСТ: ' + label + '. Реальные файлы и архивы не изменяются.';
    }, { label, catalogPath, catalog, queuePath, queue });
    await fixture('восстановление завершено, Git-каталог ещё старый', fakeCatalog, queue);
    await row.locator('.status-badge').filter({ hasText: 'Git-данные обновляются' }).waitFor();
    for (const label of ['Архивировать', 'Удалить архив', 'Удалить worktree…']) assert(await row.getByRole('button', { name: label, exact: true }).isEnabled(), label);
    assert.equal(await row.getByRole('button', { name: 'Восстановить worktree', exact: true }).count(), 0);
    await checkHeading('stale catalog after completed restore');
    await page.screenshot({ path: join(output, 'restored-controls-before-catalog-client-fixture.png') });
    fakeCatalog.observedAt = fakeCatalog.snapshot.observedAt = new Date(Date.parse(restore.finishedAt) + 60000).toISOString();
    await fixture('более свежий каталог подтвердил отсутствие worktree', fakeCatalog, queue);
    await row.getByRole('button', { name: 'Восстановить worktree', exact: true }).waitFor();
    assert.equal(await row.getByRole('button', { name: 'Удалить worktree…', exact: true }).count(), 0);
    await checkHeading('fresh absent archive card');
    await page.screenshot({ path: join(output, 'fresh-missing-no-delete-client-fixture.png') });
    const uncertain = structuredClone(queue), uncertainFile = uncertain.items.find(job => job.requestId === sourceId).archive.archives.find(file => file.id === restoredFile.id);
    uncertainFile.commands.find(command => command.requestId === restore.requestId).state = 'Unknown';
    fakeCatalog.observedAt = fakeCatalog.snapshot.observedAt = new Date(Date.parse(restore.finishedAt) - 60000).toISOString();
    await fixture('исход восстановления не подтверждён', fakeCatalog, uncertain);
    await page.waitForFunction(({ node, id, archiveId, requestId }) => node.queueItems?.find(job => job.requestId === id)?.archive?.archives.find(file => file.id === archiveId)?.commands.find(command => command.requestId === requestId)?.state === 'Unknown', { node: await owner.elementHandle(), id: sourceId, archiveId: restoredFile.id, requestId: restore.requestId });
    assert.equal(await row.getByRole('button', { name: 'Удалить worktree…', exact: true }).count(), 0);
    await page.screenshot({ path: join(output, 'unknown-no-invented-worktree-client-fixture.png') });
    await page.evaluate(() => { window.__restoredReadOnly.fixtures = {}; document.getElementById('restored-fixture-label')?.remove(); });
    await page.waitForFunction(({ node, path, id, archiveId, requestId }) => !node.readError && node.inventory?.worktrees.some(tree => tree.path.toLowerCase() === path.toLowerCase() && tree.exists) &&
      node.queueItems?.find(job => job.requestId === id)?.archive?.archives.find(file => file.id === archiveId)?.commands.find(command => command.requestId === requestId)?.state === 'Completed',
      { node: await owner.elementHandle(), path: source.directory, id: sourceId, archiveId: restoredFile.id, requestId: restore.requestId });
    await row.getByRole('button', { name: 'Удалить worktree…', exact: true }).waitFor();
    await checkHeading('final real restored card'); await page.screenshot({ path: join(output, 'final-restored-live.png') });
    result.clientOnlyStates = ['Completed restore with delayed catalog returns all three controls', 'fresh absent catalog overrides old restore', 'Unknown restore does not invent presence'];
  }
  result.writes = await page.evaluate(() => window.__restoredReadOnly.writes);
  assert.deepEqual(result.writes.filter(request => !/\/(catalog|sizes)\/refresh$/.test(request.path)), []);
  const stable = job => ({ ...job, archive: { ...job.archive, archives: job.archive.archives.map(({ availability, ...file }) => file) } });
  assert.deepEqual(stable((await get(queuePath)).items.find(job => job.requestId === sourceId)), stable(source));
  assert.deepEqual(result.errors, []); result.passed = true;
  console.log('PASS real restored worktree row and delete confirmation without submission: ' + output);
} catch (error) {
  result.passed = false; result.error = error.message;
  const page = browser?.contexts().flatMap(context => context.pages()).at(-1);
  if (page) { try { await page.screenshot({ path: join(output, 'failure-actual.png'), timeout: 10000 }); } catch { } }
  throw error;
} finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await browser?.close(); }
