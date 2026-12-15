import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFile, readdir, mkdir, writeFile } from 'node:fs/promises';
import { join, relative, resolve } from 'node:path';
import { DatabaseSync } from 'node:sqlite';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) throw new Error('Use deployment then verification locks.');
const [mode, evidence, packageDirectory, providerDirectory] = process.argv.slice(2); assert(['--before', '--after', '--engine', '--provider'].includes(mode) && evidence);
const output = resolve(evidence), base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const project = `/api/projects/${projectId}`;
const directories = ['C:/projects/service-management/.worktrees/34756', 'C:/projects/service-management/.worktrees/feature-TRAVELLINE-34757-edit-weekday-schedule-prices'];
const hash = value => createHash('sha256').update(value).digest('hex');
const digest = value => hash(JSON.stringify(value));
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: HTTP${response.status}`); return response.json(); }
async function inventory(root) {
  const files = {};
  async function walk(directory) {
    for (const item of (await readdir(directory, { withFileTypes: true })).sort((a, b) => a.name.localeCompare(b.name))) {
      assert(!item.isSymbolicLink(), 'Do not follow linked package paths'); const child = join(directory, item.name);
      if (item.isDirectory()) await walk(child); else files[relative(root, child)] = hash(await readFile(child));
    }
  }
  await walk(root); return files;
}
const statuses = [];
for (const directory of directories) {
  const start = Date.now(), state = await get(project + '/worktree/application?' + new URLSearchParams({ directory }));
  assert(!state.canStop && state.services.every(service => !service.processIds.length), 'A new user instance is active. Do not update/stop it under the no-stop scope.');
  statuses.push({ directory, elapsedMs: Date.now() - start, observedAt: state.observedAt, startDisabledReason: state.startDisabledReason,
    services: state.services.map(({ name, state, instanceId, lastOperationId, processIds, decision }) => ({ name, state, instanceId, lastOperationId, processIds, decision })) });
}
const selection = await get(project + '/application-launch-provider');
const db = new DatabaseSync(join(process.env.LOCALAPPDATA, 'todo-graph-v2/todo-graph.db'), { readOnly: true });
let attempts;
try { attempts = db.prepare('SELECT * FROM application_launch_attempts WHERE lower(ProjectId) = ? ORDER BY Id').all(projectId).map(row => ({ id: row.Id, state: row.State, revision: row.Revision, digest: digest(row) })); }
finally { db.close(); }
const saved = {
  profile: digest(await get(project + '/application-profile')), panel: digest(await get(project + '/application-panel')),
  binding: { pluginId: selection.pluginId, revision: selection.revision },
  settings: (await get(`/api/plugins/projects/${projectId}`)).plugins.map(({ id, configuredEnabled }) => ({ id, configuredEnabled })).sort((a, b) => a.id.localeCompare(b.id)),
  attempts,
  packages: {}, sources: {},
  serviceManagementServer: hash(await readFile('C:/projects/service-management/.worktrees/34756/src/ExtranetWeb/server.js')),
};
for (const id of ['application-launch', 'service-management-launch']) saved.packages[id] = await inventory(resolve('artifacts/todo-graph/plugins', id));
for (const file of ['src/Modules/Contracts/GitWorkspaces/IGitWorktreeIdentityReader.cs', 'src/Modules/GitWorkspaces/GitWorktreeIdentityReader.cs',
  'src/Modules/GitWorkspaces/GitWorkspacesModule.cs', 'src/TodoGraph.Api/Applications/WorktreeApplicationLaunch.cs', 'src/TodoGraph.Api/Applications/ApplicationLaunchAttempts.cs',
  'src/Plugins/Host/IsolatedHostImports.cs', 'src/Plugins/Optional/ApplicationLaunch/ApplicationLaunchEngine.cs', 'src/Plugins/Optional/ApplicationLaunch/plugin.json'])
  saved.sources[file] = hash(await readFile(file));
if (mode === '--before') {
  await mkdir(output); await writeFile(join(output, 'before.json'), JSON.stringify({ saved, statuses }, null, 2), { flag: 'wx' });
  console.log('PASS read-only before: no active handles, exact profile/panel/binding/journal/packages/source captured; no Start/Stop/recovery.');
} else {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
  let expected = before.saved;
  if (mode === '--engine' || mode === '--provider') {
    assert(packageDirectory, 'Pass the exact verified immutable package.');
    const original = await inventory(resolve('artifacts/launch-actions-check-b-20261126-c7a46e/application-launch'));
    const candidate = await inventory(resolve(packageDirectory));
    const data = Object.fromEntries(Object.entries(before.saved.packages['application-launch']).filter(([file]) => !(file in original)));
    expected = { ...before.saved, packages: { ...before.saved.packages, 'application-launch': { ...data, ...candidate } } };
    const manifest = JSON.parse(await readFile(join(resolve(packageDirectory), 'plugin.json'), 'utf8'));
    const catalog = await get('/api/plugins'); assert(catalog.plugins.some(plugin => plugin.id === 'application-launch' && plugin.version === manifest.version), 'Updated engine not loaded.');
    if (mode === '--provider') {
      assert(providerDirectory, 'Pass exact verified provider package.');
      const originalProvider = await inventory(resolve('artifacts/launch-actions-provider-b-20261126-c7a46e'));
      const provider = await inventory(resolve(providerDirectory));
      const providerData = Object.fromEntries(Object.entries(before.saved.packages['service-management-launch']).filter(([file]) => !(file in originalProvider)));
      expected = { ...expected, packages: { ...expected.packages, 'service-management-launch': { ...providerData, ...provider } } };
      const providerManifest = JSON.parse(await readFile(join(resolve(providerDirectory), 'plugin.json'), 'utf8'));
      assert(catalog.plugins.some(plugin => plugin.id === providerManifest.id && plugin.version === providerManifest.version), 'Updated provider not loaded.');
    }
  }
  assert.deepEqual(saved, expected, 'Saved user data, journal, package bytes or verified source changed; do not overwrite it.');
  for (const state of statuses) assert(!state.startDisabledReason?.includes('Git-операция не завершилась вовремя'), 'Installed identity still reports the old full-status timeout');
  const binaries = {};
  for (const [name, source] of [['ModuleContracts.dll', 'src/Modules/Contracts/bin/Release/net10.0/ModuleContracts.dll'],
    ['GitWorkspaces.dll', 'src/Modules/GitWorkspaces/bin/Release/net10.0/GitWorkspaces.dll'],
    ['TodoGraph.Module.dll', 'src/TodoGraph.Api/bin/Release/net10.0/TodoGraph.Module.dll']]) {
    binaries[name] = hash(await readFile(join('artifacts/todo-graph', name))); assert.equal(binaries[name], hash(await readFile(source)), 'Installed binary differs from final Release: ' + name);
  }
  const response = await fetch(base + project + '/worktree/application/components/actions/b8d0fbd3-db09-4fb9-9019-5eb732e4e838?' + new URLSearchParams({ directory: directories[0] }));
  assert.equal(response.status, 404, 'Historical missing action receipt changed unexpectedly; preserve original browser intent.');
  await writeFile(join(output, mode === '--provider' ? 'provider-result.json' : mode === '--engine' ? 'engine-result.json' : 'result.json'), JSON.stringify({ passed: true, saved, statuses, binaries, nativeStartOrStopSent: false, recoveryCompleted: false,
    oldActionReceiptStillMissing: true, serviceManagementProjectEdited: false, installedBrowserChecked: false }, null, 2), { flag: 'wx' });
  console.log('PASS installed final Release identity/HTTP and exact user data/journal/package preservation; old waits remain, no Start/Stop/recovery: ' + output);
}
