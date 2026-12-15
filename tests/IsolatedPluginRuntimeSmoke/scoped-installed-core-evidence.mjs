import assert from 'node:assert/strict';
import { readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve('artifacts/scoped-gitlab-production-82a4d1f6');
const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
const after = JSON.parse(await readFile(join(output, 'after.json'), 'utf8'));
assert.equal(after.hostPid, before.hostPid); assert.equal(after.hostStartedTicks, before.hostStartedTicks);
assert.equal(after.hostSha256, before.hostSha256); assert.equal(after.moduleSha256, before.moduleSha256);
assert.deepEqual(Object.keys(after.packages).sort(), Object.keys(before.packages).sort());
for (const [id, hash] of Object.entries(before.packages)) if (id !== 'gitlab-comments') assert.equal(after.packages[id], hash, id);
assert.equal(before.catalog.plugins.find(item => item.id === 'gitlab-comments').version, '1.10.2');
assert.equal(after.catalog.plugins.find(item => item.id === 'gitlab-comments').version, '1.10.3');
assert.equal(after.providerSelection.pluginId, before.providerSelection.pluginId);
assert.equal(after.providerSelection.revision, before.providerSelection.revision);
assert.deepEqual(after.providerSelection.providers, before.providerSelection.providers);
const preferencesCaptured = Array.isArray(before.projectSettings) && before.projectSettings.every(item => item?.projectId && Array.isArray(item.plugins));
assert.equal(preferencesCaptured, false, 'This evidence records the known malformed original capture; do not manufacture a new before state.');
await writeFile(join(output, 'core-result.json'), JSON.stringify({ status: 'Partial', sameHostProcess: true, allOtherPackageHashesPreserved: true,
  launchBindingPreserved: true, updatedVersion: '1.10.3', preferencesBeforeAfterVerified: false,
  runtimeReasonBefore: before.providerSelection.changeDisabledReason, runtimeReasonAfter: after.providerSelection.changeDisabledReason,
  limitation: 'Original PowerShell foreach incorrectly captured HTML fallback instead of project preference JSON. Original before/after remain unchanged; the update was not repeated.' }, null, 2));
console.log('CONFIRMED scoped update same PID/host binaries/all other package hashes/launch binding. PARTIAL only: project preference before-state was not captured. ' + output);
