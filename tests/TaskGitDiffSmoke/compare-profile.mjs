import assert from 'node:assert/strict';
import { readFile, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const root = process.env.DIFF_PROFILE_FIXTURE;
assert(root, 'Set DIFF_PROFILE_FIXTURE to the same fixture used for both measurements.');
const read = async name => JSON.parse(await readFile(resolve(root, name + '.json'), 'utf8')).filter(row => row.sample !== undefined);
const before = await read('before'), after = await read('after');
assert.equal(before.length, 5); assert.equal(after.length, 5);
for (const sample of [...before, ...after]) {
  assert.equal(sample.State, 'Ready'); assert.equal(sample.files, 27);
  assert.equal(sample.snapshotSha256, before[0].snapshotSha256, 'Exact complete snapshot content, apart from capture time, must be unchanged');
  assert.deepEqual(sample.Version, before[0].Version);
  assert.deepEqual(sample.status, before[0].status, 'Branch/base/counts/dirty/conflicts/operation must be unchanged');
}
const median = values => [...values].sort((a, b) => a - b)[Math.floor(values.length / 2)];
const beforeMs = median(before.map(row => row.totalMs)), afterMs = median(after.map(row => row.totalMs));
const result = { beforeMs, afterMs, improvementPercent: (beforeMs - afterMs) / beforeMs * 100,
  statusBeforeMs: median(before.map(row => row.statusMs)), statusAfterMs: median(after.map(row => row.statusMs)),
  snapshotSha256: before[0].snapshotSha256, snapshotsIdentical: true };
await writeFile(resolve(root, 'comparison.json'), JSON.stringify(result, null, 2));
console.log(JSON.stringify(result, null, 2));
assert(afterMs < beforeMs, 'No measured full-snapshot improvement; inspect host load and repeat before accepting the optimization.');
