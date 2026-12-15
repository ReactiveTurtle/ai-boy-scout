import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createHash, randomUUID } from 'node:crypto';
import { resolve, join } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = 'http://127.0.0.1:5207';
const output = resolve('artifacts/plugin-migration-installed', randomUUID()); await mkdir(output, { recursive: true });
const owner = '37db93da-0111-4b8f-ba22-db7b003d91bb';
async function get(path, status = 200) {
  const response = await fetch(base + path, { signal: AbortSignal.timeout(30000) });
  assert.equal(response.status, status, path); return response.json();
}
const catalog = await get('/api/plugins'); assert.deepEqual(catalog.errors, []);
const expected = { 'application-launch': '1.2.1', 'service-management-launch': '1.0.1', 'session-manager': '0.2.2',
  'development-chat': '1.0.1', 'git-commit': '1.2.2', 'git-worktrees': '1.7.2', 'gitlab-comments': '1.10.3' };
for (const [id, version] of Object.entries(expected)) {
  const plugin = catalog.plugins.find(item => item.id === id);
  assert(plugin && plugin.version === version && plugin.runtimeMode === 'isolated-v1', 'Unconfirmed migration: ' + id);
  assert.equal(plugin.ownerProjectId, ['application-launch', 'service-management-launch'].includes(id) ? owner : null);
}
assert(catalog.plugins.find(item => item.id === 'git-changes')?.runtimeMode === 'isolated-v1');
const projects = await get('/api/projects'); const foreign = projects.find(item => item.id !== owner); assert(foreign);
const settings = await get('/api/plugins/projects/' + owner);
for (const id of ['application-launch', 'service-management-launch']) assert(settings.plugins.some(item => item.id === id && item.enabled), id);
const capability = await get(`/api/plugins/application-launch/projects/${owner}/capability`);
assert.deepEqual(capability, { supported: true, packageScriptsSupported: true });
assert.equal((await get(`/api/plugins/application-launch/projects/${foreign.id}/capability`, 403)).code, 'PluginNotAvailableForProject');
const selection = await get(`/api/projects/${owner}/application-launch-provider`);
assert.equal(selection.pluginId, 'service-management-launch');
assert(selection.providers.some(item => item.pluginId === selection.pluginId && item.enabled));
const hashes = {};
for (const [id, candidate, files] of [
  ['application-launch', 'artifacts/launch-isolated-migration-82a4d1f6/application-launch', ['plugin.json', 'ApplicationLaunch.Plugin.dll', 'Common.Processes.dll']],
  ['service-management-launch', 'artifacts/launch-isolated-migration-82a4d1f6/service-management-launch', ['plugin.json', 'TravelLine.ServiceManagement.TodoGraphLaunch.dll']],
  ['session-manager', 'artifacts/session-manager-package/session-manager', ['plugin.json', 'SessionManager.Plugin.dll']],
]) {
  const installed = resolve('artifacts/todo-graph/plugins', id);
  assert.equal(JSON.parse(await readFile(join(installed, '.todograph-installation.json'), 'utf8')).projectId, id === 'session-manager' ? null : owner);
  for (const file of files) {
    const hash = bytes => createHash('sha256').update(bytes).digest('hex');
    hashes[id + '/' + file] = hash(await readFile(join(installed, file)));
    assert.equal(hashes[id + '/' + file], hash(await readFile(join(candidate, file))), 'Snapshot identity changed: ' + id + '/' + file);
  }
}
assert.deepEqual(await get('/api/plugins/projects/' + owner), settings);
const selectedAfter = await get(`/api/projects/${owner}/application-launch-provider`);
assert.equal(selectedAfter.pluginId, selection.pluginId); assert.equal(selectedAfter.revision, selection.revision);
assert.deepEqual(selectedAfter.providers, selection.providers); // changeDisabledReason is live workflow state, not a saved binding.
await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, readOnly: true, noProcessesOrSessionsStarted: true,
  catalog, owner, foreign: foreign.id, capability, settings, selection, hashes, checkedAt: new Date().toISOString() }, null, 2));
console.log('PASS installed isolated migrations, exact packages/ownership, engine capability/foreign refusal and preserved provider selection. ' + output);
