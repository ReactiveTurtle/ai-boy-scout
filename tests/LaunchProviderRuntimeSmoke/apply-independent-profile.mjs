import assert from 'node:assert/strict';
import { readFile, writeFile, mkdir } from 'node:fs/promises';
import { join, resolve } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) throw new Error('Use deployment then verification locks.');
const [mode, recoveryEvidence, evidence, preparedDirectory] = process.argv.slice(2);
assert.equal(mode, '--apply'); assert(recoveryEvidence && evidence);
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const directory = 'C:\\projects\\service-management\\.worktrees\\feature-TRAVELLINE-34757-edit-weekday-schedule-prices';
const output = resolve(evidence), source = preparedDirectory ?? 'C:/projects/service-management/.todograph/launch/prepared/independent-20261126-c7a46e';
const saved = JSON.parse(await readFile(join(recoveryEvidence, 'result.json'), 'utf8'));
assert(saved.plan?.attemptId === '4ff36298-1401-4d02-991a-2f547d8c7d98' && saved.delivery?.id > 0, 'Exact original recovery receipt required.');
const fields = { directory, attemptId: saved.plan.attemptId, expectedRevision: saved.plan.revision, fingerprint: saved.plan.fingerprint, requestId: saved.delivery.id };
// A stop-only confirmation is a separate audited purpose; never pretend it was an external-effects Agreement.
if (saved.stoppedConfirmation) {
  assert.equal(saved.stoppedConfirmation.fields.attemptId, fields.attemptId);
  assert.equal(saved.stoppedConfirmation.fields.requestId, fields.requestId);
  assert.equal(saved.stoppedConfirmation.fields.expectedRevision, fields.expectedRevision);
  assert.equal(saved.stoppedConfirmation.fields.fingerprint, fields.fingerprint);
  fields.decision = 'confirm-stopped';
}
async function request(path, options) { const result = await fetch(base + path, options); assert(result.ok, `${path}: ${result.status} ${await result.clone().text()}`); return result.json(); }
const completion = await request(`/api/projects/${projectId}/worktree/application/recovery/read`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(fields) });
assert.equal(completion.state, 'applied', 'Human-addressed recovery is not completed. Do not clear the journal, fabricate agree, or apply profile.');
const candidate = JSON.parse(await readFile(join(source, 'candidate.json'), 'utf8')), receipt = JSON.parse(await readFile(join(source, 'receipt.json'), 'utf8'));
const shape = profile => ({ independentComponents: profile.independentComponents === true, services: profile.services.map(({ name, directory, command, ports }) => ({ name, directory, command, ports })),
  startComponents: profile.startComponents, files: [...profile.files].map(({ path, content }) => ({ path, content: content.replace(/^\uFEFF/, '') })).sort((a, b) => a.path.localeCompare(b.path)) });
const profilePath = `/api/projects/${projectId}/application-profile`, current = await request(profilePath);
let priorIntent = null;
try { priorIntent = JSON.parse(await readFile(join(output, 'intent.json'), 'utf8')); } catch (error) { if (error.code !== 'ENOENT') throw error; }
if (priorIntent) {
  assert.deepEqual(shape(current), shape(candidate), 'Prior CAS acknowledgement unknown. Only read/reconcile; do not repeat PUT.');
  console.log('Original profile CAS observed by exact desired content; no PUT repeated.');
} else {
  assert.equal(current.version, receipt.expectedVersion, 'Profile changed; preserve new user work.');
  const selection = await request(`/api/projects/${projectId}/application-launch-provider`);
  assert.equal(selection.pluginId, 'service-management-launch'); assert.equal(selection.revision, 1);
  assert(selection.providers.some(x => x.pluginId === selection.pluginId && x.enabled && x.supportsIndependentComponents));
  const status = await request(`/api/projects/${projectId}/worktree/application?${new URLSearchParams({ directory })}`);
  assert(!status.decision && !status.canStop && status.services.every(x => x.processIds.length === 0));
  await mkdir(output); await writeFile(join(output, 'before.json'), JSON.stringify(current, null, 2), { flag: 'wx' });
  const body = { expectedVersion: current.version, profile: candidate };
  await writeFile(join(output, 'intent.json'), JSON.stringify(body, null, 2), { flag: 'wx' });
  await request(`/api/projects/${projectId}/application-handles/launch`, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
}
const after = await request(profilePath); assert.deepEqual(shape(after), shape(candidate));
const status = await request(`/api/projects/${projectId}/worktree/application?${new URLSearchParams({ directory })}`);
assert.equal(status.independentComponents, true); assert.deepEqual(status.services.map(x => x.name), ['ExtranetApi', 'ExtranetWeb', 'InternalApi', 'PublicApi', 'nginx']);
assert(status.services.every(x => x.canStart && !x.canStop && x.processIds.length === 0));
await writeFile(join(output, 'after.json'), JSON.stringify(after, null, 2), { flag: 'wx' });
await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, profileApplied: true, newVersion: after.version, originalRecoveryRequestId: saved.delivery.id, nativeStartSent: false, status }, null, 2), { flag: 'wx' });
console.log('PASS supported CAS profile application; independent buttons available, no application started: ' + output);
