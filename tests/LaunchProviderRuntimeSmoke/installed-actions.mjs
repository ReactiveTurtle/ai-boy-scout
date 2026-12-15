import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, readdir, writeFile } from 'node:fs/promises';
import { join, resolve, relative } from 'node:path';
import { DatabaseSync } from 'node:sqlite';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) throw new Error('Use deployment then verification locks.');
const [mode, evidence] = process.argv.slice(2);
assert(['--capture', '--host', '--after'].includes(mode) && evidence);
const output = resolve(evidence), base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const packages = [
  { id: 'application-launch', oldVersion: '1.2.4', version: '1.2.6', original: 'artifacts/launch-recovery-ui-final-package-20261126-c7a46e/application-launch', candidate: 'artifacts/launch-actions-check-b-20261126-c7a46e/application-launch' },
  { id: 'service-management-launch', oldVersion: '1.0.2', version: '1.0.4', original: 'artifacts/launch-release-20261126-c7a46e/service-management-launch', candidate: 'artifacts/launch-actions-provider-b-20261126-c7a46e' },
];
const get = async path => { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); };
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
async function inventory(root) {
  const files = {};
  async function walk(path) {
    for (const item of await readdir(path, { withFileTypes: true })) {
      assert(!item.isSymbolicLink(), 'No linked installed paths'); const child = join(path, item.name);
      if (item.isDirectory()) await walk(child); else files[relative(root, child)] = hash(await readFile(child));
    }
  }
  await walk(root); return files;
}
const selection = await get(`/api/projects/${projectId}/application-launch-provider`);
const installedRoot = resolve('artifacts/todo-graph/plugins');
const manifests = [];
for (const item of await readdir(installedRoot, { withFileTypes: true })) if (item.isDirectory()) {
  const value = JSON.parse(await readFile(join(installedRoot, item.name, 'plugin.json'), 'utf8'));
  manifests.push({ id: value.id, version: value.version });
}
manifests.sort((a, b) => a.id.localeCompare(b.id));
const database = new DatabaseSync(join(process.env.LOCALAPPDATA, 'todo-graph-v2/todo-graph.db'), { readOnly: true });
let attempts;
try { attempts = database.prepare('SELECT * FROM application_launch_attempts WHERE lower(ProjectId) = ? ORDER BY Id').all(projectId).map(row => ({ ...row })); }
finally { database.close(); }
const originalRecovery = JSON.parse(await readFile('artifacts/launch-installed-recovery-20261126-c7a46e/result.json', 'utf8'));
assert(attempts.some(attempt => attempt.Id.toLowerCase() === originalRecovery.plan.attemptId.toLowerCase()), 'Original launch intent must survive');
const snapshot = {
  profile: await get(`/api/projects/${projectId}/application-profile`), panel: await get(`/api/projects/${projectId}/application-panel`),
  settings: (await get(`/api/plugins/projects/${projectId}`)).plugins.map(({ id, configuredEnabled }) => ({ id, configuredEnabled })).sort((a, b) => a.id.localeCompare(b.id)),
  binding: { pluginId: selection.pluginId, revision: selection.revision }, attempts, manifests, files: {}, data: {},
};
for (const item of packages) {
  const original = await inventory(resolve(item.original)), candidate = await inventory(resolve(item.candidate));
  const actual = await inventory(join(installedRoot, item.id)), expected = mode === '--after' ? candidate : original;
  for (const [path, digest] of Object.entries(expected)) assert.equal(actual[path], digest, `${item.id} managed bytes differ: ${path}`);
  for (const path of Object.keys(original)) if (!(path in expected)) assert(!(path in actual), 'Old managed file must not remain: ' + path);
  snapshot.files[item.id] = { original, candidate };
  snapshot.data[item.id] = Object.fromEntries(Object.entries(actual).filter(([path]) => !(path in expected)));
}
if (mode === '--capture') {
  await mkdir(output); await writeFile(join(output, 'before.json'), JSON.stringify(snapshot, null, 2), { flag: 'wx' });
} else {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
  assert.deepEqual(snapshot, { ...before, manifests: before.manifests.map(plugin => mode === '--after' && packages.some(item => item.id === plugin.id)
    ? { ...plugin, version: packages.find(item => item.id === plugin.id).version } : plugin) }, 'Saved state, journal, ownership/data or unrelated package changed; do not overwrite it');
  const catalog = await get('/api/plugins');
  for (const item of packages) assert(catalog.plugins.some(plugin => plugin.id === item.id && plugin.version === (mode === '--after' ? item.version : item.oldVersion)), 'Target package not loaded: ' + item.id);
  if (mode === '--after') {
    const provider = selection.providers.find(item => item.pluginId === 'service-management-launch');
    assert(provider?.enabled && provider.supportsIndependentComponents && provider.componentActions.some(action => action.id === 'rebuild-ui' && action.component === 'ExtranetWeb' && action.contract === 'sm-ui-build-only-v1'), 'Installed provider action metadata/SDK is unavailable');
    const response = await fetch(`${base}/api/projects/${projectId}/worktree/application/components/actions/00000000-0000-4000-8000-000000000001?` + new URLSearchParams({ directory: 'C:/projects/service-management/.worktrees/feature-TRAVELLINE-34757-edit-weekday-schedule-prices' }));
    assert.equal(response.status, 404, 'Installed action receipt route must reject unknown UUID without executing it');
  }
  const fields = { directory: 'C:\\projects\\service-management\\.worktrees\\feature-TRAVELLINE-34757-edit-weekday-schedule-prices',
    attemptId: originalRecovery.plan.attemptId, expectedRevision: originalRecovery.plan.revision, fingerprint: originalRecovery.plan.fingerprint, requestId: originalRecovery.delivery.id };
  const response = await fetch(`${base}/api/projects/${projectId}/worktree/application/recovery/read`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(fields) });
  assert(response.ok, `Original recovery read: ${response.status} ${await response.clone().text()}`);
  const delivery = await response.json(); assert.equal(delivery.id, 136471);
  await writeFile(join(output, mode.slice(2) + '.json'), JSON.stringify({ passed: true, snapshot, fields, delivery, realServiceManagementStarted: false, attemptCompleted: false, profileChanged: false }, null, 2), { flag: 'wx' });
}
console.log(`PASS ${mode} installed package bytes/data/profile/binding/journal preservation: ${output}`);
