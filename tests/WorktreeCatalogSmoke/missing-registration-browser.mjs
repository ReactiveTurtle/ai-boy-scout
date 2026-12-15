import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1, after the installed capture.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const base = 'http://127.0.0.1:5207', project = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const prefix = `/api/plugins/git-worktrees/projects/${project}`;
const get = async path => { const response = await fetch(base + path, { signal: AbortSignal.timeout(15000) }); assert.ok(response.ok, path); return response.json(); };
const result = { passed: false, installedAssets: true, gpuDisabled: process.argv.includes('--disable-gpu'), fixture: 'Browser-only catalogue/path/queue/process responses. No real API writes or worktree deletion.', checks: [], errors: [], writes: [], screenshots: [] };
const check = (condition, name) => { assert.ok(condition, name); result.checks.push(name); };
let owned, page, releaseAccess;
try {
  const native = await get(prefix + '/catalog');
  const runtime = await get(`/api/plugin-catalog?projectId=${project}`);
  const descriptions = new Map();
  for (const id of ['git-worktrees', 'application-launch']) descriptions.set(id, await get(`/api/plugin-catalog/${id}?projectId=${project}`));
  const selected = native.snapshot.worktrees.find(tree => !tree.isMainWorktree && tree.exists && !tree.locked);
  assert.ok(selected); result.directory = selected.path;
  let mode = 'missing', running = false, reads = 0, refreshes = 0, holdAccess = false;
  const projection = () => {
    const data = structuredClone(native), tree = structuredClone(selected);
    tree.exists = mode === 'restored'; tree.missingConfirmed = mode === 'missing' || mode === 'locked'; tree.locked = mode === 'locked';
    if (mode === 'legacy') delete tree.missingConfirmed;
    tree.prunable = mode !== 'restored';
    if (mode !== 'restored') tree.summary = { ...tree.summary, state: 'MissingDirectory', accessible: false };
    data.snapshot.worktrees = [data.snapshot.worktrees.find(item => item.isMainWorktree), tree];
    data.error = null; data.storageError = null; return data;
  };
  const service = name => ({ name, state: running ? 'Running' : 'NotStarted', processIds: running ? [777] : [], ports: [], output: [], canStart: !running, canStop: running,
    instanceId: running ? '11111111-1111-4111-8111-111111111111' : null });
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'));
  owned = await launchChrome(chromium, output, { disableGpu: result.gpuDisabled });
  const context = await owned.browser.newContext({ viewport: null });
  await context.route('**/api/**', async route => {
    const request = route.request(), url = new URL(request.url()), path = url.pathname;
    if (request.method() === 'POST' && path === prefix + '/catalog/refresh') {
      refreshes++; if (holdAccess) await new Promise(resolve => { releaseAccess = resolve; });
      return route.fulfill({ json: projection() });
    }
    if (request.method() === 'POST' && path === prefix + '/removal-queue') {
      result.writes.push({ path, body: request.postDataJSON(), simulated: true });
      return route.fulfill({ status: 409, json: { error: 'Контрольный отказ: реальная очередь не изменялась.' } });
    }
    if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { result.writes.push({ path, unexpected: true }); return route.abort(); }
    if (path === prefix + '/catalog') return route.fulfill({ json: projection() });
    if (path === prefix + '/removal-queue') return route.fulfill({ json: { items: [] } });
    if (path === '/api/plugin-catalog') return route.fulfill({ json: { ...runtime, plugins: runtime.plugins.filter(plugin => descriptions.has(plugin.id)) } });
    for (const [id, descriptor] of descriptions) if (path === '/api/plugin-catalog/' + id) return route.fulfill({ json: descriptor });
    if (path === `/api/projects/${project}/worktree/application`) {
      reads++;
      return route.fulfill({ json: { directory: url.searchParams.get('directory'), observedAt: new Date().toISOString(), canStart: true, canStop: running,
        independentComponents: true, bindingRevision: 1, profileVersion: 'fixture', services: [service('Api')] } });
    }
    return route.continue();
  });
  page = await context.newPage(); page.setDefaultTimeout(20000);
  page.on('pageerror', error => result.errors.push(error.message));
  await page.goto(`${base}/projects/${project}`, { waitUntil: 'domcontentloaded' });
  const catalog = page.locator('tg-worktree-catalog');
  const row = catalog.locator('.worktree-card').filter({ has: page.locator('tg-worktree-remove') }).last();
  const removal = row.locator('tg-worktree-remove'), pathAlert = removal.locator('tg-alert.worktree-path-alert');
  await pathAlert.locator('.heading').waitFor();
  const shot = async (name, target = page) => { const path = join(output, name + '.png'); await target.screenshot({ path, timeout: 10000 }); result.screenshots.push(path); };
  const update = () => catalog.evaluate(async element => { await element.load(); await element.updateComplete; });
  check(await pathAlert.locator('.heading').innerText() === 'Папка worktree отсутствует', 'Confirmed absence explained as retained Git registration');
  check((await pathAlert.locator('.message').innerText()).includes('В Git осталась регистрация'), 'The reason this row remains is explicit');
  const summary = row.locator('tg-application-launch-summary');
  await summary.getByRole('button', { name: 'Проверить процессы', exact: true }).waitFor();
  check(!(await row.innerText()).includes('Ранее запущенные процессы могли продолжить работу'), 'No speculative process warning on an idle unavailable row');
  check(reads === 0, 'No automatic management read for an idle unavailable worktree');
  await row.scrollIntoViewIfNeeded(); await shot('fixture-missing-wide'); await shot('fixture-missing-alert', pathAlert);
  await pathAlert.getByRole('button', { name: 'Удалить регистрацию из Git…', exact: true }).click();
  const dialog = removal.locator('dialog'); await dialog.waitFor();
  check((await dialog.innerText()).includes('Удалить регистрацию из Git?') && (await dialog.innerText()).includes('Файлы рабочей папки не удаляются'), 'Separate registration-only confirmation, not a file-deletion warning');
  await shot('fixture-registration-dialog', dialog);
  mode = 'restored'; await update();
  check(await dialog.getByRole('button', { name: 'Удалить регистрацию из Git', exact: true }).isDisabled(), 'Folder returning while the dialog is open disables cleanup; mode never changes to file deletion');
  check(await dialog.getByRole('button', { name: 'Удалить навсегда', exact: true }).count() === 0, 'No silent conversion to permanent deletion');
  await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  mode = 'missing'; await update();
  await pathAlert.getByRole('button', { name: 'Удалить регистрацию из Git…', exact: true }).click();
  await dialog.getByRole('button', { name: 'Удалить регистрацию из Git', exact: true }).click();
  await dialog.getByText('Контрольный отказ: реальная очередь не изменялась.', { exact: false }).first().waitFor();
  check(result.writes.length === 1 && result.writes[0].body.cleanupMissing === true && !result.writes[0].body.permanent, 'Actual UI sends only cleanupMissing to the browser-intercepted queue, never permanent');
  await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  mode = 'locked'; await update();
  check(await pathAlert.getByRole('button', { name: 'Удалить регистрацию из Git…', exact: true }).isDisabled(), 'Git lock remains a visible blocker');
  mode = 'legacy'; await update();
  check(await pathAlert.getByRole('button', { name: 'Проверить доступ', exact: true }).count() === 1, 'Old snapshots without absence evidence do not offer cleanup');
  mode = 'inaccessible'; await update();
  check((await pathAlert.locator('.heading').innerText()).includes('Не удалось получить доступ'), 'Inaccessibility is not reported as deletion');
  check(await pathAlert.getByRole('button', { name: 'Удалить регистрацию из Git…', exact: true }).count() === 0, 'No cleanup action when absence is not confirmed');
  await shot('fixture-inaccessible-wide'); await shot('fixture-inaccessible-alert', pathAlert);
  holdAccess = true;
  await pathAlert.getByRole('button', { name: 'Проверить доступ', exact: true }).click();
  await pathAlert.getByRole('button', { name: 'Запрашиваем проверку', exact: true }).waitFor();
  check(await pathAlert.locator('button').isDisabled(), 'Access retry is locally guarded while pending');
  await page.waitForRequest(request => request.method() === 'GET' && request.url().includes('/catalog')).catch(() => null);
  assert.ok(releaseAccess); releaseAccess(); releaseAccess = null; holdAccess = false;
  await pathAlert.getByRole('button', { name: 'Проверить доступ', exact: true }).waitFor();
  check(refreshes === 1, 'Access check submits exactly one catalogue refresh, no extra refresh');
  running = true; await summary.getByRole('button', { name: 'Проверить процессы', exact: true }).click();
  await summary.getByRole('button', { name: 'Остановить Api', exact: true }).waitFor();
  check(await summary.getByRole('button', { name: 'Остановить Api', exact: true }).isEnabled(), 'Previously managed process retains its exact Stop affordance');
  check(await summary.locator('tg-alert').first().getAttribute('tone') === 'warning', 'Process alert appears only with known active work');
  await shot('fixture-known-process-wide');
  await page.setViewportSize({ width: 560, height: 1000 }); await pathAlert.scrollIntoViewIfNeeded();
  const geometry = await pathAlert.evaluate(element => {
    const message = element.shadowRoot.querySelector('.message'), action = element.shadowRoot.querySelector('button');
    return { font: getComputedStyle(message).fontSize, overflow: message.scrollWidth > message.clientWidth + 1, below: action.getBoundingClientRect().top >= message.getBoundingClientRect().bottom };
  });
  check(geometry.font === '16px' && !geometry.overflow && geometry.below, 'Narrow standard alert keeps readable type and moves its action below');
  await shot('fixture-inaccessible-narrow', pathAlert);
  check(result.errors.length === 0, 'No browser runtime errors');
  check(!result.writes.some(write => write.unexpected), 'No real or unexpected mutation commands');
  result.passed = true;
  console.log('PASS missing-registration installed UI: ' + result.checks.length + '; only browser-intercepted mutations. ' + output);
} catch (error) {
  result.error = error.stack;
  if (page) result.diagnostics = await page.locator('tg-worktree-catalog').evaluate(element => ({ text: element.shadowRoot?.innerText,
    slots: [...element.shadowRoot.querySelectorAll('tg-contribution-slot')].map(slot => ({ slot: slot.slotName, discovery: slot.discovery, records: slot.records.map(record => ({ state: record.state, error: record.error })) })) })).catch(() => null);
  throw error;
} finally { releaseAccess?.(); await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await owned?.close(); }
