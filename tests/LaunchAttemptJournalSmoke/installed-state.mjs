import assert from 'node:assert/strict';
import { readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';

// Evidence analysis only. Never rewrite capture/check inputs or relax the shared installed smoke.
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [directory, flag, id, from, to] = process.argv.slice(2);
assert(directory && flag === '--expected-package-update' && id && from && to && from !== to,
  'Pass <evidence-directory> --expected-package-update <id> <old-version> <new-version>, after verifying the independent updater.');
const output = resolve(directory);
const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
const after = JSON.parse(await readFile(join(output, 'after.json'), 'utf8'));
const expected = structuredClone(before);
const changes = [];
const installed = expected.packages.filter(plugin => plugin.id === id);
assert.equal(installed.length, 1, 'The independently updated package must already have existed.');
assert.equal(installed[0].version, from);
installed[0].version = to;
changes.push(`packages.${id}.version`);
for (const project of expected.projects) {
  const matching = project.settings.plugins.filter(plugin => plugin.id === id);
  assert(matching.length <= 1, 'Duplicate package in saved project catalog.');
  if (!matching.length) continue;
  assert.equal(matching[0].version, from);
  matching[0].version = to;
  changes.push(`projects.${project.projectId}.settings.${id}.version`);
}
assert.deepEqual(after, expected, 'Changes beyond the explicitly verified independent package version exist; do not restore or overwrite user data.');
await writeFile(join(output, 'saved-state-result.json'), JSON.stringify({ passed: true, readOnlyEvidenceAnalysis: true,
  originalStrictCheckPassed: false, independentlyUpdatedPackage: { id, from, to, changedFields: changes },
  profilesPanelsTaskStatusesPreferencesUnchanged: true, allOtherPackageMetadataUnchanged: true,
  beforeAndAfterPreserved: true }, null, 2));
console.log(`PASS saved-state evidence: only ${changes.length} explicitly expected ${id} version fields changed (${from} → ${to}); inputs unchanged. ${output}`);
