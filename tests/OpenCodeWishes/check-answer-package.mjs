// Task40 pre-publication byte proof: clean original output, installed baseline,
// source and staged immutable candidate. No config, process or package writes.
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const [stage, baseline, installed] = process.argv.slice(2).map(path => resolve(path));
const source = resolve('opencode/plugins/wishes');
const oldFiles = ['plugin.json', 'src/index.mjs', 'src/rpc.mjs', 'src/owner.mjs', 'src/reads.mjs', 'src/tui.tsx', 'src/tui-controller.mjs', 'dist/gui-experimental.cjs'];
const newFiles = [...oldFiles.slice(0, 5), 'src/answer-time.mjs', ...oldFiles.slice(5)];
const json = async (path, file) => JSON.parse(await readFile(join(path, file), 'utf8'));
const fingerprint = async (path, files) => {
  const hash = createHash('sha256');
  for (const file of files) { hash.update(file); hash.update(await readFile(join(path, file))); }
  const deployment = await json(path, 'deployment.json');
  assert.equal(deployment.repositoryRoot, 'D:/Projects/boy-scout');
  hash.update(JSON.stringify(deployment)); return hash.digest('hex');
};
const previous = await json(baseline, 'release.json'), current = await json(installed, 'release.json'), next = await json(stage, 'release.json');
assert.equal(previous.id, 'boy-scout-wishes'); assert.equal(previous.version, '0.3.9');
assert.equal(previous.fingerprint, '47f585ef053399b745713bd5ccfcb4ab99acdee7d414b4e8b3e2d9d26b32a821');
assert.equal(await fingerprint(baseline, oldFiles), previous.fingerprint);
assert.equal(current.fingerprint, previous.fingerprint); assert.equal(current.version, previous.version);
for (const file of oldFiles) assert((await readFile(join(baseline, file))).equals(await readFile(join(installed, file))), `Original baseline changed: ${file}`);
assert.equal(next.id, previous.id); assert.equal(next.version, '0.3.10');
assert.equal(await fingerprint(stage, newFiles), next.fingerprint);
for (const file of newFiles) assert((await readFile(join(source, file))).equals(await readFile(join(stage, file))), `Candidate source changed: ${file}`);
assert.equal((await json(source, 'plugin.json')).version, next.version);
console.log(JSON.stringify({ preflightPassed: true, originalVersion: previous.version, originalFingerprint: previous.fingerprint,
  candidateVersion: next.version, candidateFingerprint: next.fingerprint, sourceMatchesStage: true, originalCleanOutputMatchesInstalled: true }));
