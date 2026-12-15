import assert from 'node:assert/strict';
import { readFile, writeFile, mkdir } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { DatabaseSync } from 'node:sqlite';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) throw new Error('Use deployment then verification locks.');
const [mode, evidence] = process.argv.slice(2); assert(['--capture', '--complete', '--read'].includes(mode) && evidence);
const output = resolve(evidence), base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb';
// Two human buttons in this conversation explicitly confirmed these exact old launches as stopped.
// This helper never infers permission for another attempt or sends the external-effects Agreement.
const sources = ['artifacts/launch-actions-installed-20261126-c7a46e/after.json', 'artifacts/launch-actions-recovery-34756-20261126-c7a46e/result.json'];
const request = async (path, body) => {
  const response = await fetch(base + path, body ? { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) } : undefined);
  assert(response.ok, `${path}: HTTP${response.status} ${await response.clone().text()}. Preserve the original intent; do not allocate another request.`);
  return response.json();
};
const endpoint = `/api/projects/${projectId}/worktree/application`;
function rows() {
  const db = new DatabaseSync(join(process.env.LOCALAPPDATA, 'todo-graph-v2/todo-graph.db'), { readOnly: true });
  try { return db.prepare('SELECT * FROM application_launch_attempts WHERE lower(ProjectId) = ? ORDER BY Id').all(projectId).map(row => ({ ...row })); }
  finally { db.close(); }
}
async function savedState() {
  const selection = await request(`/api/projects/${projectId}/application-launch-provider`);
  return { profile: await request(`/api/projects/${projectId}/application-profile`), panel: await request(`/api/projects/${projectId}/application-panel`),
    binding: { pluginId: selection.pluginId, revision: selection.revision },
    settings: (await request(`/api/plugins/projects/${projectId}`)).plugins.map(({ id, configuredEnabled }) => ({ id, configuredEnabled })).sort((a, b) => a.id.localeCompare(b.id)), attempts: rows() };
}
if (mode === '--capture') {
  await mkdir(output); const fields = [];
  for (const source of sources) {
    const saved = JSON.parse(await readFile(source, 'utf8'));
    const body = { ...saved.fields, requestId: saved.delivery.id, decision: 'confirm-stopped' };
    const preview = await request(endpoint + '/recovery/preview?' + new URLSearchParams({ directory: body.directory, attemptId: body.attemptId }));
    assert(preview.canClose && preview.revision === body.expectedRevision && preview.fingerprint === body.fingerprint, 'Fresh evidence changed. Do not reuse stop confirmation for a different generation.');
    fields.push(body);
  }
  await writeFile(join(output, 'before.json'), JSON.stringify({ state: await savedState(), fields, confirmation: 'Explicit addressed Остановлен — закрыть учёт buttons in this conversation', externalEffectsVerified: false }, null, 2), { flag: 'wx' });
  console.log('Captured exact stopped attempts and saved data; no completion/answer/profile write.');
} else {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
  if (mode === '--complete') {
    assert.deepEqual(await savedState(), before.state, 'State changed before completion; preserve user work.');
    await writeFile(join(output, 'intent.json'), JSON.stringify(before.fields, null, 2), { flag: 'wx' });
  }
  const completions = [];
  for (const fields of before.fields) {
    const delivery = await request(endpoint + '/recovery/' + (mode === '--complete' ? 'complete' : 'read'), fields);
    assert.equal(delivery.state, 'applied', 'Old bookkeeping is not completed. Do not apply a new profile.');
    assert(!delivery.error, delivery.error);
    assert(delivery.id > 0 && delivery.id !== fields.requestId, 'Stop confirmation must not overwrite the old external-effects question.');
    completions.push({ fields, delivery });
    if (mode === '--complete') await writeFile(join(output, `completion-${fields.attemptId}.json`), JSON.stringify({ fields, delivery }, null, 2), { flag: 'wx' });
  }
  const after = await savedState();
  assert.deepEqual({ ...after, attempts: before.state.attempts }, before.state, 'Profile/panel/binding/settings changed during bookkeeping completion.');
  assert.equal(after.attempts.length, before.state.attempts.length, 'History rows were removed/added.');
  for (const row of after.attempts) {
    const previous = before.state.attempts.find(old => old.Id === row.Id), completion = completions.find(item => item.fields.attemptId.toLowerCase() === row.Id.toLowerCase());
    if (!completion) { assert.deepEqual(row, previous, 'Unrelated attempt changed.'); continue; }
    assert(['Completed', 'Cancelled'].includes(row.State)); assert.equal(row.Revision, previous.Revision + 1);
    assert.deepEqual({ ...row, State: previous.State, Revision: previous.Revision, Error: previous.Error, UpdatedAt: previous.UpdatedAt }, previous, 'Original intent or ownership changed.');
    const prefix = '[stopped-reconciliation] '; assert(row.Error.startsWith(prefix)); const audit = JSON.parse(row.Error.slice(prefix.length));
    assert.equal(audit.externalEffectsVerified, false); assert.equal(audit.humanExternalEffectsAttestation, false); assert.equal(audit.callbackReplayed, false);
    assert.equal(audit.requestId, completion.delivery.id); assert.equal(audit.previousRequestId, completion.fields.requestId);
  }
  await writeFile(join(output, mode === '--complete' ? 'result.json' : 'read-result.json'), JSON.stringify({ passed: true, completions, after,
    nativeStartOrStopSent: false, profileApplied: false, externalEffectsVerified: false }, null, 2), { flag: 'wx' });
  if (mode === '--complete') {
    const original = JSON.parse(await readFile('artifacts/launch-installed-recovery-20261126-c7a46e/result.json', 'utf8'));
    const profileEvidence = join(output, 'profile-recovery'); await mkdir(profileEvidence);
    await writeFile(join(profileEvidence, 'result.json'), JSON.stringify({ plan: original.plan, delivery: original.delivery,
      originalDeliveryIsHistorical: true, stoppedConfirmation: completions.find(item => item.fields.attemptId === original.plan.attemptId),
      externalEffectsVerified: false }, null, 2), { flag: 'wx' });
  }
  console.log(JSON.stringify(completions.map(({ fields, delivery }) => ({ attemptId: fields.attemptId, originalRequestId: fields.requestId, stoppedRequestId: delivery.id, state: delivery.state, error: delivery.error })), null, 2));
}
