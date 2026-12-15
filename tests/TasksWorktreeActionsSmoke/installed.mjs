import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchTasksChrome } from '../TasksPluginSmoke/chrome.mjs';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 + PLAYWRIGHT_MODULE.');
const [relativeOutput, project] = process.argv.slice(2);
assert(relativeOutput && /^[0-9a-f-]{36}$/i.test(project ?? ''), 'Pass NEW output and exact project.');
const output = resolve(relativeOutput); await mkdir(output, { recursive: false }); const base = 'http://127.0.0.1:5207';
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const disableGpu = process.argv.includes('--disable-gpu');
let chrome;
const errors = [], forbidden = [], checks = [];
try {
  if (disableGpu) { process.env.PROJECT_CONTENT_CHROME_MODE = 'normal'; chrome = await launchChrome(chromium, join(output, 'worktree-installed-chrome'), { disableGpu: true }); }
  else chrome = await launchTasksChrome(chromium, output, 'worktree-installed-chrome');
  const context = await chrome.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.tracing.start({ screenshots: true, snapshots: true });
  await context.route('**/*', route => {
    const request = route.request();
    if (new URL(request.url()).origin !== base || request.method() !== 'GET') { forbidden.push({ method: request.method(), path: new URL(request.url()).pathname }); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const main = page.locator('tg-tasks'), monitor = page.locator('tg-jira-monitor');
  await main.getByRole('combobox', { name: 'Проект задач', exact: true }).selectOption(project);
  await main.getByRole('button', { name: 'Задачи', exact: true }).click();
  await monitor.locator('tg-jira-worktree').first().waitFor();
  const catalog = await main.evaluate(node => node.request('/api/plugins'));
  assert.equal(catalog.plugins.find(row => row.id === 'tasks')?.version, '0.1.12');
  assert.equal(catalog.plugins.find(row => row.id === 'git-worktrees')?.version, '2.2.5');
  const snapshot = await monitor.evaluate(node => structuredClone(node.snapshot));
  const widgets = monitor.locator('tg-jira-worktree');
  for (const widget of await widgets.all()) {
    const state = await widget.evaluate(node => ({ row: node.row, catalog: node.catalog }));
    assert.equal(state.catalog, null, 'Unrequested catalog lookup.');
    if (!state.row.worktree) await widget.getByText('Worktree не привязан', { exact: false }).waitFor();
    else assert.equal(await widget.locator('.worktree-path code').first().innerText(), state.row.worktree.directory);
  }
  const first = widgets.first(); await first.scrollIntoViewIfNeeded(); await shot('installed-worktree-wide.png');
  await first.getByRole('button', { name: /Выбрать существующий|Изменить связь/ }).click();
  const dialog = first.getByRole('dialog'); await dialog.getByRole('combobox', { name: 'Worktree задачи Jira' }).waitFor();
  await geometry(first, 'link-wide'); await shot('installed-link-wide.png');
  await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  // Preview only: do not leave a durable Draft on a user's real Jira task just to inspect the form.
  const row = await first.evaluate(node => structuredClone(node.row));
  const ownerUi = await main.evaluate((node, id) => node.request(`/api/plugins/git-worktrees/projects/${id}/creation-ui`), project);
  await page.route(`${base}/api/plugins/tasks/projects/${project}/jira/issues/${encodeURIComponent(row.issue.id)}/creation/open`, route => route.fulfill({ contentType: 'application/json', body: JSON.stringify({ creation: null, surface: { bindingId: crypto.randomUUID(), pluginId: 'git-worktrees', slot: ownerUi.slot, element: ownerUi.element, repositoryPath: ownerUi.repositoryPath, description: `${row.issue.key}: ${row.issue.title}\nПодготовить только worktree, не начинать разработку.`, previousRequestId: null, nativeRequestId: null } }) }));
  await first.getByRole('button', { name: 'Создать worktree', exact: false }).click();
  const owner = first.locator('tg-worktree-create');
  const ownerDialog = owner.getByRole('dialog', { name: 'Создание worktree', exact: true });
  await ownerDialog.getByRole('textbox', { name: 'Задача для нового worktree', exact: true }).waitFor();
  assert.match(await ownerDialog.getByRole('textbox', { name: 'Задача для нового worktree', exact: true }).inputValue(), new RegExp(row.issue.key));
  assert.equal(await first.locator('tg-worktree-removal-queue').count(), 0, 'Entire owner toolbar was mounted.');
  assert.equal(await first.getByRole('textbox', { name: 'Описание создания worktree', exact: true }).count(), 0, 'Duplicate Tasks form remains.');
  await ownerDialog.getByRole('combobox', { name: 'Модель создания worktree', exact: true }).waitFor();
  checks.push({ label: 'owner-profile-loaded', profile: await owner.locator('tg-ai-profile').evaluate(node => ({ loaded: node.state.loaded, loading: node.state.loading, model: node.state.model, error: node.state.error })) });
  await geometry(owner, 'owner-create-wide'); await shot('installed-create-wide.png');
  const syntheticNativeId = crypto.randomUUID();
  await owner.evaluate((node, id) => { node.busy = true; node.pending = { body: { requestId: id } }; }, syntheticNativeId);
  await ownerDialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
  const closed = await owner.evaluate(node => ({ open: node.shadowRoot.querySelector('dialog').open, pendingId: node.pending?.body.requestId, busy: node.busy }));
  assert(!closed.open && closed.busy && closed.pendingId === syntheticNativeId, 'Bound close lost the original operation or remained modal.');
  checks.push({ label: 'bound-close-while-running', browserOnlyBusyFixture: true, originalPendingPreserved: true });
  await owner.evaluate(node => { node.busy = false; node.pending = null; });
  await first.scrollIntoViewIfNeeded(); await shot('installed-worktree-final.png');
  const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
  const window = await cdp.send('Browser.getWindowBounds', { windowId });
  assert.equal(window.bounds.windowState, 'maximized', 'Check only a real maximized OS window.');
  assert.deepEqual(errors, []); assert.deepEqual(forbidden, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, versions: { tasks: '0.1.12', worktrees: '2.2.5' }, project, disableGpu, window, serverWrites: false, openingBindingIsBrowserOnlyFixture: true, actualOwnerComponent: true, displayedRows: await widgets.count(), total: snapshot.monitor.items.length, bound: snapshot.monitor.items.filter(row => row.worktree).length, existingProblem: snapshot.monitor.problem?.code, decisionId: snapshot.monitor.problem?.decisionId, checks, errors, forbidden }, null, 2));
  await context.tracing.stop({ path: join(output, 'browser-trace.zip') });
  async function shot(name) { await page.screenshot({ path: join(output, name), fullPage: false }); }
  async function geometry(widget, label) {
    const result = await widget.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
      bad: [...node.shadowRoot.querySelectorAll('dialog select,dialog textarea,dialog button')].filter(item => { const r = item.getBoundingClientRect(); return r.width && (r.left < -1 || r.right > innerWidth + 1); }).map(item => item.tagName),
      inputs: [...node.shadowRoot.querySelectorAll('dialog select,dialog textarea')].map(item => getComputedStyle(item).fontSize) }));
    assert(!result.overflow && !result.bad.length, label + ': overflow ' + JSON.stringify(result)); assert(result.inputs.every(size => parseFloat(size) >= 16)); checks.push({ label, ...result });
  }
} catch (error) {
  await writeFile(join(output, 'failure.json'), JSON.stringify({ passed: false, installed: true, disableGpu, failure: error.stack, checks, errors, forbidden }, null, 2));
  throw error;
} finally { await chrome?.close(); }
