import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = 'http://127.0.0.1:5207', project = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const output = resolve(process.argv[2]), candidate = resolve(process.argv[3]);
await mkdir(output, { recursive: false });
const result = { passed: false, installed: false, controlledGetProjection: true, writes: [], errors: [], checks: [] };
let owned, page;
try {
  const lockPath = join(output, 'session.json');
  await promisify(execFile)('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', resolve('tests/WorktreeCatalogSmoke/read-session-lock-state.ps1'), '-OutputPath', lockPath], { timeout: 15000 });
  result.session = JSON.parse(await readFile(lockPath, 'utf8'));
  if (result.session.lockState !== 'Unlocked') throw new Error('Windows session is Locked; visible UI verification is blocked, Chrome not launched.');
  const nativeCatalog = await (await fetch(`${base}/api/plugins/git-worktrees/projects/${project}/catalog`)).json();
  const tree = nativeCatalog.snapshot.worktrees.find(tree => tree.exists && !tree.prunable && !tree.isMainWorktree);
  assert(tree); result.directory = tree.path;
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'));
  owned = await launchChrome(chromium, output);
  const context = await owned.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  let unavailable = true, reads = 0, running = false;
  const observedAt = '2026-12-07T10:00:00Z';
  const service = (name, live) => ({ name, state: live ? 'Running' : 'NotStarted', processIds: live ? [777] : [], ports: [], output: [], canStart: !live, canStop: live, instanceId: live ? '11111111-1111-4111-8111-111111111111' : null });
  await context.route('**/*', async route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { result.writes.push(url.pathname); return route.abort(); }
    for (const id of ['git-worktrees', 'application-launch']) if (url.pathname === `/api/plugins/${id}/assets/ui/main.js`)
      return route.fulfill({ contentType: 'text/javascript', body: await readFile(join(candidate, id, 'ui/main.js')) });
    if (url.pathname === `/api/plugins/git-worktrees/projects/${project}/catalog`) {
      const value = structuredClone(nativeCatalog), selected = value.snapshot.worktrees.find(item => item.path === tree.path);
      selected.exists = true; selected.prunable = unavailable;
      if (unavailable) selected.summary = { ...selected.summary, state: 'Unavailable', accessible: false, message: 'Контрольный недоступный путь' };
      return route.fulfill({ json: value });
    }
    if (url.pathname === `/api/plugins/git-worktrees/projects/${project}/sizes`) return route.fulfill({ json: { loaded: true, error: null, activePath: tree.path, snapshot: { repositoryPath: nativeCatalog.snapshot.repositoryPath,
      worktrees: [{ path: tree.path, bytes: 1024, observedAt, pending: true, error: null }] } } });
    if (url.pathname === `/api/projects/${project}/worktree/application`) {
      const selected = url.searchParams.get('directory') === tree.path; if (selected) reads++;
      return route.fulfill({ json: { directory: url.searchParams.get('directory'), providerId: 'fixture', observedAt, canStart: true, canStop: selected && running,
        independentComponents: true, bindingRevision: 1, profileVersion: 'fixture', services: [service('Api', selected && running), service('Web', false)] } });
    }
    return route.continue();
  });
  page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => result.errors.push(error.message));
  await page.goto(`${base}/projects/${project}`, { waitUntil: 'domcontentloaded' });
  const catalog = page.locator('tg-worktree-catalog');
  await catalog.locator('.worktree-card').first().waitFor();
  const row = catalog.locator('.worktree-card').filter({ has: page.getByRole('heading', { name: tree.branch ?? 'Detached HEAD', exact: true }) });
  assert.equal(await row.count(), 1);
  const summary = row.locator('tg-application-launch-summary');
  await summary.getByText('Путь worktree недоступен', { exact: true }).waitFor();
  await row.getByText('Последний замер: 1 КиБ', { exact: false }).waitFor();
  assert.equal(await row.locator('.size-retry,.size-spinner').count(), 0);
  assert.equal(await summary.getByRole('status', { name: 'Загрузка состояний приложений' }).count(), 0);
  await summary.evaluate(async node => { await node.load(); }); assert.equal(reads, 0);
  assert.equal(await row.locator('.worktree-size time').getAttribute('datetime'), observedAt);
  result.checks.push('known unavailable context is immediate; zero automatic management reads; cached pending/active bytes labelled last measurement with original timestamp, no size retry/spinner');
  async function shot(name) {
    await row.scrollIntoViewIfNeeded();
    const geometry = await row.evaluate(node => ({ width: innerWidth, overflow: document.documentElement.scrollWidth > innerWidth + 1,
      text: [...node.querySelector('tg-application-launch-summary').shadowRoot.querySelectorAll('button')].map(button => ({ font: parseFloat(getComputedStyle(button).fontSize), clipped: button.scrollWidth > button.clientWidth + 2 })) }));
    assert(!geometry.overflow && geometry.text.every(button => button.font >= 14 && !button.clipped));
    await page.screenshot({ path: join(output, name + '.png'), timeout: 10000 });
  }
  await shot('unavailable-wide');
  running = true; await summary.getByRole('button', { name: 'Проверить процессы', exact: true }).click();
  await summary.getByRole('button', { name: 'Остановить Api', exact: true }).waitFor();
  assert(await summary.getByRole('button', { name: 'Остановить Api', exact: true }).isEnabled());
  assert(await summary.getByRole('button', { name: 'Запустить Web', exact: true }).isDisabled());
  await summary.evaluate(async node => { await node.componentCommands.send('Web', 'start'); });
  assert.deepEqual(result.writes, []);
  result.checks.push('explicit read exposes exact existing Stop and keeps stale canStart blocked; no real Start/Stop/decision commands');
  await shot('existing-process-wide');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
  await page.waitForFunction(() => innerWidth < 700); await shot('existing-process-narrow');
  unavailable = false; running = false;
  await catalog.evaluate(async node => { await node.load(); });
  await summary.locator('.path-unavailable').waitFor({ state: 'detached' });
  await summary.getByRole('button', { name: 'Запустить Web', exact: true }).waitFor();
  assert(await summary.getByRole('button', { name: 'Запустить Web', exact: true }).isEnabled());
  assert.equal(await row.getByText('Последний замер:', { exact: false }).count(), 0);
  result.checks.push('ordinary auto read/Start affordance and size projection return after path recovery without clearing old data');
  await shot('restored-narrow');
  assert.deepEqual(result.errors, []); assert.deepEqual(result.writes, []); result.passed = true;
} catch (error) { result.error = error.message; throw error; }
finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await owned?.close(); }
