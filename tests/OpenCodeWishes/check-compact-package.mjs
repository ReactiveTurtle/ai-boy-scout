import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const [stage, baseline, installed] = process.argv.slice(2).map(path => resolve(path));
const postInstall = process.argv.includes('--installed');
const source = resolve('opencode/plugins/wishes');
const files = ['plugin.json', 'src/index.mjs', 'src/rpc.mjs', 'src/owner.mjs', 'src/reads.mjs', 'src/answer-time.mjs',
  'src/tui.tsx', 'src/tui-controller.mjs', 'dist/gui-experimental.cjs'];
const json = async (path, file) => JSON.parse(await readFile(join(path, file), 'utf8'));
const fingerprint = async path => {
  const hash = createHash('sha256');
  for (const file of files) { hash.update(file); hash.update(await readFile(join(path, file))); }
  const deployment = await json(path, 'deployment.json');
  assert.equal(deployment.repositoryRoot, 'D:/Projects/boy-scout');
  hash.update(JSON.stringify(deployment)); return hash.digest('hex');
};
const original = await json(baseline, 'release.json'), current = await json(installed, 'release.json'), next = await json(stage, 'release.json');
assert.equal(original.id, 'boy-scout-wishes'); assert.equal(original.version, '0.3.11');
assert.equal(original.fingerprint, '84a03e924082646add97d1b76287e13d1a37f5b10d5458e7fe9b31e54b5a5352');
assert.equal(await fingerprint(baseline), original.fingerprint);
const expectedInstalled = postInstall ? next : original;
assert.equal(current.version, expectedInstalled.version);
assert.equal(current.fingerprint, expectedInstalled.fingerprint);
assert.equal(await fingerprint(installed), expectedInstalled.fingerprint);
for (const file of files) assert((await readFile(join(postInstall ? stage : baseline, file))).equals(await readFile(join(installed, file))), `Installed changed: ${file}`);
assert.equal(next.version, '0.3.12'); assert.equal(next.id, original.id);
assert.equal(await fingerprint(stage), next.fingerprint);
for (const file of files) assert((await readFile(join(source, file))).equals(await readFile(join(stage, file))), `Candidate changed: ${file}`);
for (const file of files.filter(file => !['plugin.json', 'src/tui.tsx', 'src/tui-controller.mjs'].includes(file))) {
  const normalize = text => text.replaceAll('\r\n', '\n');
  assert.equal(normalize(await readFile(join(source, file), 'utf8')), normalize(await readFile(join(baseline, file), 'utf8')), `Non-UI change: ${file}`);
}
console.log(JSON.stringify({ preflightPassed: true, originalVersion: original.version, candidateVersion: next.version,
  candidateFingerprint: next.fingerprint, sourceMatchesStage: true, postInstall, expectedInstalledMatches: true, noNonUiChanges: true }));
