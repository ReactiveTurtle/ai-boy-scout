import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile, readdir, lstat } from 'node:fs/promises';
import { resolve, join, relative } from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) throw new Error('Use lifecycle then verification locks.');
const [mode, evidence, packagePath] = process.argv.slice(2);
assert(['--before', '--after'].includes(mode) && evidence && packagePath);
const output = resolve(evidence); await mkdir(output, { recursive: true });
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', installed = resolve('artifacts/todo-graph/plugins/application-launch');
const hash = value => createHash('sha256').update(value).digest('hex');
const canonical = value => Array.isArray(value) ? value.map(canonical) : value && typeof value === 'object'
  ? Object.fromEntries(Object.keys(value).sort().map(key => [key, canonical(value[key])])) : value;
const jsonHash = value => hash(JSON.stringify(canonical(value)));
const fingerprint = async root => {
  const result = {};
  async function walk(path) {
    for (const entry of await readdir(path, { withFileTypes: true })) {
      const child = join(path, entry.name); assert(!(await lstat(child)).isSymbolicLink(), 'Reparse package not allowed');
      if (entry.isDirectory()) await walk(child); else result[relative(root, child)] = hash(await readFile(child));
    }
  }
  await walk(root); return result;
};
const candidate = JSON.parse(await readFile(join(packagePath, 'plugin.json'), 'utf8'));
assert.equal(candidate.id, 'application-launch'); assert.equal(candidate.version, '1.2.0');
const get = async path => { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); };
const db = new DatabaseSync(join(process.env.LOCALAPPDATA, 'todo-graph-v2/todo-graph.db'), { readOnly: true });
try {
  assert.equal(db.prepare("SELECT COUNT(*) AS count FROM application_launch_attempts WHERE State NOT IN ('Completed','Cancelled')").get().count, 0, 'Active/Unknown launch: no restart allowed for this proof.');
  const catalog = await get('/api/plugins'), engine = catalog.plugins.find(plugin => plugin.id === 'application-launch'); assert(engine?.ownerProjectId);
  assert(!catalog.plugins.some(plugin => plugin.id === 'service-management-launch'), 'Do not silently adopt/install a project provider.');
  const projects = [];
  for (const project of await get('/api/projects')) {
    const discovery = await get(`/api/projects/${project.id}/application`), panel = await get(`/api/projects/${project.id}/application-panel`);
    const settings = await get(`/api/plugins/projects/${project.id}`), selection = await get(`/api/projects/${project.id}/application-launch-provider`);
    const tasks = [];
    for (const task of discovery.tasks) {
      const status = await get(task.statusUrl); assert(!status.canStop, 'Managed application is running; do not restart it.');
      tasks.push({ id: task.taskId, directory: status.worktreePath, canStart: status.canStart, reason: status.startDisabledReason, services: status.services.map(item => ({ name: item.name, state: item.state })) });
    }
    projects.push({ id: project.id, profile: discovery.profile, panel, selection: { pluginId: selection.pluginId, revision: selection.revision }, preferences: settings.plugins.map(item => ({ id: item.id, enabled: item.configuredEnabled })).sort((a, b) => a.id.localeCompare(b.id)), tasks: tasks.sort((a, b) => a.id.localeCompare(b.id)) });
  }
  projects.sort((a, b) => a.id.localeCompare(b.id));
  const packages = catalog.plugins.map(({ id, name, version, ownerProjectId, contributions }) => ({ id, name, version, ownerProjectId, contributions })).sort((a, b) => a.id.localeCompare(b.id));
  const metadata = await readFile(join(installed, '.todograph-installation.json'), 'utf8');
  const snapshot = { projects, packages, owner: engine.ownerProjectId, metadata, candidateFiles: await fingerprint(resolve(packagePath)) };
  if (mode === '--before') {
    assert.equal(engine.version, '1.1.0');
    try { await readFile(join(output, 'before.json')); throw new Error('Never overwrite an existing baseline.'); } catch (error) { if (error.code !== 'ENOENT') throw error; }
    await writeFile(join(output, 'before.json'), JSON.stringify(snapshot, null, 2));
    console.log('PASS immutable pre-update application-launch baseline: ' + output);
  } else {
    const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
    assert.equal(engine.version, '1.2.0'); assert.equal(snapshot.owner, before.owner); assert.equal(metadata, before.metadata);
    assert.equal(jsonHash(projects), jsonHash(before.projects), 'Profiles/panels/preferences/tasks/binding changed; never restore over user work.');
    assert.deepEqual(snapshot.candidateFiles, before.candidateFiles, 'Verified package changed after preparation.');
    const contributions = candidate.contributions.map(ui => ({ slot: ui.slot, entry: `/api/plugins/${candidate.id}/assets/${ui.entry}?v=${candidate.version}`, element: ui.element, order: ui.order, title: ui.title ?? null }));
    const expectedPackages = before.packages.map(plugin => plugin.id === 'application-launch' ? { ...plugin, name: candidate.name, version: candidate.version, contributions } : plugin);
    assert.equal(jsonHash(packages), jsonHash(expectedPackages), 'Unexpected package metadata/ownership change.');
    for (const [path, expected] of Object.entries(before.candidateFiles)) assert.equal(hash(await readFile(join(installed, path))), expected, `Installed package mismatch: ${path}`);
    const project = projects.find(item => item.id === engine.ownerProjectId); assert.equal(project.selection.pluginId, null); assert.equal(project.selection.revision, 0);
    const inventory = await get(`/api/projects/${project.id}/git/worktrees`);
    const directory = inventory.worktrees.find(tree => tree.exists && !tree.isMainWorktree && !tree.prunable)?.path;
    assert(directory, 'No registered worktree available for the read-only UI proof.');
    const capability = await get(`/api/plugins/application-launch/projects/${project.id}/capability`);
    assert.equal(capability.supported, true); assert.equal(capability.packageScriptsSupported, true);
    const other = projects.find(item => item.id !== project.id);
    if (other) assert.equal((await fetch(`${base}/api/plugins/application-launch/projects/${other.id}/capability`)).status, 403, 'Foreign project gained engine access.');
    const rejected = await fetch(`${base}/api/projects/${project.id}/worktree/application/decision/1?${new URLSearchParams({ directory, attemptId: '00000000-0000-0000-0000-000000000001', phase: 'setup' })}`);
    assert.equal(rejected.status, 409, 'Host decision scope guard not available or admitted a nonexistent attempt.');
    const writes = [], errors = [];
    const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs')));
    const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
    try {
      const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
      await context.route('**/*', route => {
        const request = route.request(), url = new URL(request.url());
        if (url.origin !== base) return route.abort();
        if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
        return route.continue();
      });
      const page = await context.newPage(); page.setDefaultTimeout(30000); page.on('pageerror', error => errors.push(error.message));
      const counts = () => Object.fromEntries(['project_tasks', 'repository_workspaces', 'process_runs', 'application_launch_attempts'].map(table => [table, db.prepare(`SELECT COUNT(*) AS count FROM ${table}`).get().count]));
      const countsBefore = counts();
      await page.goto(`${base}/projects/${project.id}/worktree?${new URLSearchParams({ directory, tab: 'plugin:application-launch:tg-application-launch' })}`, { waitUntil: 'domcontentloaded' });
      const widget = page.locator('tg-application-launch');
      await widget.getByRole('heading', { name: 'Запуск приложения', exact: true }).waitFor();
      await widget.getByRole('heading', { name: 'Что запустить', exact: true }).waitFor();
      assert(await widget.getByRole('button', { name: 'Запустить выбранное', exact: true }).isDisabled());
      assert(await widget.getByRole('button', { name: 'Остановить экземпляр', exact: true }).isDisabled());
      await widget.getByText('Провайдер запуска: требуется подключение', { exact: true }).waitFor();
      await page.screenshot({ path: join(output, 'installed-wide.png'), fullPage: true });
      const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
      await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } }); await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
      await page.waitForFunction(() => innerWidth < 700); await widget.scrollIntoViewIfNeeded();
      await page.screenshot({ path: join(output, 'installed-narrow.png'), fullPage: true });
      assert.equal(await widget.evaluate(node => document.documentElement.scrollWidth > innerWidth + 1 || node.scrollWidth > node.clientWidth + 1), false);
      assert.deepEqual(counts(), countsBefore, 'Installed UI GET created a task/workspace/process/attempt');
      assert.deepEqual(writes, []); assert.deepEqual(errors, []);
      await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installedVersion: engine.version, owner: engine.ownerProjectId, dataAndBindingUnchanged: true, exactPackageIdentity: true, writes, errors, countsBefore, countsAfter: counts(), realServiceManagementStarted: false, projectProviderInstalled: false }, null, 2));
    } finally { await browser.close(); }
    console.log('PASS installed application-launch1.2.0: exact bytes/owner/data/binding preserved; actual worktree slot Chrome wide/narrow read-only: ' + output);
  }
} finally { db.close(); }
