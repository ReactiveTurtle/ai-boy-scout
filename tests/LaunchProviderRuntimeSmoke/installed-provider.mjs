import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { DatabaseSync } from 'node:sqlite';

if (!process.env.BOY_SCOUT_UPDATE_SESSION || !process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use lifecycle then verification locks.');
const [mode, evidence, projectId] = process.argv.slice(2);
assert(['--capture', '--bind', '--check'].includes(mode) && evidence && projectId);
const output = resolve(evidence); await mkdir(output, { recursive: true });
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', providerId = 'service-management-launch';
const selectionUrl = `/api/projects/${projectId}/application-launch-provider`;
const hash = value => createHash('sha256').update(value).digest('hex');
const stable = value => Array.isArray(value) ? value.map(stable) : value && typeof value === 'object' ? Object.fromEntries(Object.keys(value).sort().map(key => [key, stable(value[key])])) : value;
const jsonHash = value => hash(JSON.stringify(stable(value)));
const get = async path => { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); };
const db = new DatabaseSync(join(process.env.LOCALAPPDATA, 'todo-graph-v2/todo-graph.db'), { readOnly: true });
const counts = () => Object.fromEntries(['project_tasks', 'repository_workspaces', 'process_runs', 'application_launch_attempts'].map(table => [table, db.prepare(`SELECT COUNT(*) AS count FROM ${table}`).get().count]));
async function snapshot() {
  const catalog = await get('/api/plugins'), discovery = await get(`/api/projects/${projectId}/application`), panel = await get(`/api/projects/${projectId}/application-panel`), settings = await get(`/api/plugins/projects/${projectId}`);
  const engine = catalog.plugins.find(plugin => plugin.id === 'application-launch');
  assert.equal(engine.version, '1.2.0'); assert.equal(engine.ownerProjectId, projectId);
  for (const task of discovery.tasks) assert.equal((await get(task.statusUrl)).canStop, false, 'Managed instance active; do not restart for this operation.');
  return { profile: discovery.profile, tasks: discovery.tasks, panel, counts: counts(), engine,
    engineDll: hash(await readFile('artifacts/todo-graph/plugins/application-launch/ApplicationLaunch.Plugin.dll')),
    engineUi: hash(await readFile('artifacts/todo-graph/plugins/application-launch/ui/main.js')),
    preferences: settings.plugins.map(({ id, configuredEnabled }) => ({ id, configuredEnabled })).sort((a, b) => a.id.localeCompare(b.id)),
    provider: catalog.plugins.find(plugin => plugin.id === providerId) ?? null, selection: await get(selectionUrl) };
}
try {
  if (mode === '--capture') {
    try { await readFile(join(output, 'before.json')); throw new Error('Do not overwrite a baseline.'); } catch (error) { if (error.code !== 'ENOENT') throw error; }
    const before = await snapshot(); assert.equal(before.provider, null); assert.equal(before.selection.pluginId, null); assert.equal(before.selection.revision, 0); assert.equal(before.selection.changeDisabledReason, null); assert.equal(before.counts.application_launch_attempts, 0);
    await writeFile(join(output, 'before.json'), JSON.stringify(before, null, 2)); console.log('PASS provider-install preflight: engine1.2 preserved, provider absent, binding0, no active attempt: ' + output);
  } else {
    const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8')), current = await snapshot();
    assert(current.provider); assert.equal(current.provider.version, '1.0.0'); assert.equal(current.provider.ownerProjectId, projectId);
    for (const field of ['profile', 'tasks', 'panel', 'counts', 'engine', 'engineDll', 'engineUi']) assert.equal(jsonHash(current[field]), jsonHash(before[field]), `Unexpected saved-state/engine delta: ${field}`);
    assert.equal(jsonHash(current.preferences.filter(plugin => plugin.id !== providerId)), jsonHash(before.preferences), 'Old plugin settings changed.');
    assert(current.preferences.some(plugin => plugin.id === providerId && plugin.configuredEnabled));
    const capability = current.selection.providers.find(item => item.pluginId === providerId); assert(capability?.enabled, capability?.reason ?? 'Provider not actually available.');
    if (mode === '--bind') {
      const selection = await get(selectionUrl);
      if (!(selection.pluginId === providerId && selection.revision === 1)) {
        assert.equal(selection.pluginId, null); assert.equal(selection.revision, 0); assert.equal(selection.changeDisabledReason, null);
        const intent = { projectId, pluginId: providerId, expectedRevision: 0, confirmed: true };
        await writeFile(join(output, 'binding-intent.json'), JSON.stringify(intent, null, 2), { flag: 'wx' });
        let response;
        try {
          response = await fetch(base + selectionUrl, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ pluginId: providerId, expectedRevision: 0, confirmed: true }) });
          assert(response.ok, `Binding PUT refused: ${response.status}`);
        } catch (error) {
          const observed = await get(selectionUrl);
          if (observed.pluginId !== providerId || observed.revision !== 1) throw error; // Never replay a lost PUT.
        }
      }
      const receipt = await get(selectionUrl); assert.equal(receipt.pluginId, providerId); assert.equal(receipt.revision, 1);
      await writeFile(join(output, 'binding-receipt.json'), JSON.stringify(receipt, null, 2)); console.log('PASS real project provider selected via CAS; no Start: ' + output);
    } else {
      assert.equal(current.selection.pluginId, providerId); assert.equal(current.selection.revision, 1);
      assert.equal(hash(await readFile('artifacts/todo-graph/plugins/service-management-launch/TravelLine.ServiceManagement.TodoGraphLaunch.dll')), '68450432b09227b2caba4cdf8e68d3daac68264a054ee90a8cdada85e003ab8f');
      const inventory = await get(`/api/projects/${projectId}/git/worktrees`), inspected = [];
      let directory, state;
      for (const tree of inventory.worktrees.filter(tree => tree.exists && !tree.isMainWorktree && !tree.prunable)) {
        const preview = await get(`/api/projects/${projectId}/worktree/application?${new URLSearchParams({ directory: tree.path })}`);
        inspected.push({ directory: tree.path, canStart: preview.canStart, reason: preview.startDisabledReason });
        if (preview.canStart) { directory = tree.path; state = preview; break; }
      }
      assert(directory && state, `No launchable registered linked worktree: ${JSON.stringify(inspected)}. Do not create/restore a task as a workaround.`);
      assert.equal(state.canStop, false); assert.equal(state.instanceId, null); assert.equal(state.providerId, providerId);
      const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
      const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
      const writes = [], errors = [];
      const url = `${base}/projects/${projectId}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`;
      try {
        const context = await browser.newContext({ viewport: null }); await context.route('**/*', route => {
          const request = route.request(), target = new URL(request.url()); if (target.origin !== base) return route.abort();
          if (target.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(target.pathname); return route.abort(); }
          return route.continue();
        });
        const page = await context.newPage(); page.setDefaultTimeout(30000); page.on('pageerror', error => errors.push(error.message));
        await page.goto(url, { waitUntil: 'domcontentloaded' });
        const widget = page.locator('tg-application-launch'), start = widget.getByRole('button', { name: 'Запустить выбранное', exact: true });
        await widget.getByText('Готово к запуску', { exact: true }).waitFor(); assert(await start.isDisabled());
        const first = widget.getByRole('checkbox').first(); await first.check(); assert(!await start.isDisabled(), 'Valid explicit selection did not enable Start.');
        assert(await widget.getByRole('button', { name: 'Остановить экземпляр', exact: true }).isDisabled());
        assert.equal(await widget.getByRole('region', { name: 'Решение по запуску', exact: true }).count(), 0);
        await page.screenshot({ path: join(output, 'ready-wide.png'), fullPage: true });
        const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
        await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
        await page.waitForFunction(() => innerWidth < 700); await widget.scrollIntoViewIfNeeded(); await page.screenshot({ path: join(output, 'ready-narrow.png'), fullPage: true });
        assert.equal(await widget.evaluate(node => document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 1), false);
        assert.deepEqual(writes, []); assert.deepEqual(errors, []); assert.deepEqual(counts(), before.counts);
      } finally { await browser.close(); }
      await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, url, directory, inspected, providerId, providerVersion: '1.0.0', bindingRevision: 1, validExplicitSelectionEnablesStart: true, startPressed: false, serviceManagementStarted: false, engineAndSavedDataPreserved: true, counts: counts(), writes, errors }, null, 2));
      console.log('PASS installed worktree launch ready: valid explicit selection enables Start, zero actual Start/task/process/attempt; engine/data preserved: ' + output);
    }
  }
} finally { db.close(); }
