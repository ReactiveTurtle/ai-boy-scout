import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, readdir, writeFile } from 'node:fs/promises';
import { join, resolve, relative } from 'node:path';
import { DatabaseSync } from 'node:sqlite';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) throw new Error('Use deployment then verification locks.');
const [mode, evidence, previousPackage, candidatePackage, originalRecovery] = process.argv.slice(2);
assert(['--before', '--after'].includes(mode) && evidence && previousPackage && candidatePackage && originalRecovery);
const output = resolve(evidence), base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const old = JSON.parse(await readFile(join(previousPackage, 'plugin.json'), 'utf8')), candidate = JSON.parse(await readFile(join(candidatePackage, 'plugin.json'), 'utf8'));
assert(['application-launch', 'service-management-launch'].includes(old.id)); assert.equal(candidate.id, old.id); assert.notEqual(candidate.version, old.version);
const get = async path => { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); };
const inventory = async root => {
  const files = {};
  async function walk(path) { for (const item of await readdir(path, { withFileTypes: true })) { assert(!item.isSymbolicLink()); const child = join(path, item.name); if (item.isDirectory()) await walk(child); else files[relative(root, child)] = createHash('sha256').update(await readFile(child)).digest('hex'); } }
  await walk(root); return files;
};
const installed = resolve('artifacts/todo-graph/plugins', old.id);
const original = JSON.parse(await readFile(join(originalRecovery, 'result.json'), 'utf8'));
const fields = { directory: 'C:\\projects\\service-management\\.worktrees\\feature-TRAVELLINE-34757-edit-weekday-schedule-prices',
  attemptId: original.plan.attemptId, expectedRevision: original.plan.revision, fingerprint: original.plan.fingerprint, requestId: original.delivery.id };
const status = await get(`/api/projects/${projectId}/worktree/application?${new URLSearchParams({ directory: fields.directory })}`);
assert(!status.canStop && status.services.every(service => service.processIds.length === 0), 'A live managed application prevents this UI maintenance proof.');
const catalog = await get('/api/plugins');
const snapshot = { profile: await get(`/api/projects/${projectId}/application-profile`), panel: await get(`/api/projects/${projectId}/application-panel`),
  settings: (await get(`/api/plugins/projects/${projectId}`)).plugins.map(({ id, configuredEnabled }) => ({ id, configuredEnabled })).sort((a, b) => a.id.localeCompare(b.id)),
  packages: catalog.plugins.map(({ id, version, ownerProjectId }) => ({ id, version, ownerProjectId })).sort((a, b) => a.id.localeCompare(b.id)),
  ownership: await readFile(join(installed, '.todograph-installation.json'), 'utf8'), candidateFiles: await inventory(resolve(candidatePackage)) };
const selection = await get(`/api/projects/${projectId}/application-launch-provider`); snapshot.binding = { pluginId: selection.pluginId, revision: selection.revision };
const db = new DatabaseSync(join(process.env.LOCALAPPDATA, 'todo-graph-v2/todo-graph.db'), { readOnly: true });
try { snapshot.attempts = db.prepare('SELECT * FROM application_launch_attempts WHERE lower(ProjectId) = ? ORDER BY Id').all(projectId).map(row => ({ ...row })); }
finally { db.close(); }
assert(snapshot.attempts.some(attempt => attempt.Id.toLowerCase() === fields.attemptId), 'Original attempt must remain present.');
const response = await fetch(`${base}/api/projects/${projectId}/worktree/application/recovery/read`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(fields) });
assert(response.ok, `Original recovery request read failed: ${response.status} ${await response.clone().text()}`);
const delivery = await response.json(); assert.equal(delivery.id, fields.requestId);
if (mode === '--before') {
  await mkdir(output);
  for (const [path, hash] of Object.entries(await inventory(resolve(previousPackage)))) assert.equal(createHash('sha256').update(await readFile(join(installed, path))).digest('hex'), hash, 'Original package mismatch: ' + path);
  await writeFile(join(output, 'before.json'), JSON.stringify(snapshot, null, 2), { flag: 'wx' });
} else {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
  assert.deepEqual(snapshot, { ...before, packages: before.packages.map(plugin => plugin.id === candidate.id ? { ...plugin, version: candidate.version } : plugin) }, 'User data, journal, binding, ownership or other package changed; do not restore over it.');
  for (const [path, hash] of Object.entries(snapshot.candidateFiles)) assert.equal(createHash('sha256').update(await readFile(join(installed, path))).digest('hex'), hash, 'Installed package mismatch: ' + path);
  await writeFile(join(output, 'after.json'), JSON.stringify(snapshot, null, 2), { flag: 'wx' });
}
await writeFile(join(output, mode === '--before' ? 'recovery-before.json' : 'recovery-after.json'), JSON.stringify({ fields, delivery, agreement: original.plan.agreement }, null, 2), { flag: 'wx' });
console.log(`PASS ${mode} ${old.id} package preservation; original request ${delivery.id}: ${delivery.state}, exactAgreement=${delivery.reply === original.plan.agreement}`);
