// Explicit, parameterized application of an already authorized original recovery.
// A persisted local submission marker prevents this script from issuing a second POST.
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash, randomUUID } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [projectId, originalId, directory, branch, expectedHead, originalReceipt, permission] = process.argv.slice(2);
assert.equal(permission, '--execute-authorized-recovery');
assert(/^[0-9a-f-]{36}$/i.test(projectId ?? '') && /^[0-9a-f-]{36}$/i.test(originalId ?? ''));
assert(/^[0-9a-f]{40}$/i.test(expectedHead ?? ''));
const base = (process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207').replace(/\/+$/, '');
const output = resolve('artifacts/authorized-worktree-recovery', originalId); await mkdir(output, { recursive: true });
const endpoint = `/api/plugins/git-worktrees/projects/${projectId}/creations/${originalId}`;
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
const catalog = await get('/api/plugins'); assert.equal(catalog.plugins.find(plugin => plugin.id === 'git-worktrees')?.version, '1.3.0');
const project = (await get('/api/projects')).find(project => project.id === projectId); assert(project);
const same = (a, b) => resolve(a).toLowerCase() === resolve(b).toLowerCase();
const git = (path, ...args) => execFileSync('git', ['--no-optional-locks', '-c', 'core.longpaths=true', '-C', path, ...args], { encoding: 'utf8' }).trim();
const status = await get(endpoint); await writeFile(join(output, 'before.json'), JSON.stringify(status, null, 2));
assert.equal(status.creation.branch, branch); assert.equal(status.creation.startCommit, expectedHead); assert(same(status.creation.directory, directory));
assert.equal(status.receipt.requestId, originalId);
assert.equal(git(project.fullPath, 'rev-parse', '--verify', 'refs/heads/' + branch), expectedHead);
const hash = value => createHash('sha256').update(value).digest('hex');
const originalBytes = await readFile(originalReceipt), journal = JSON.parse(originalBytes.toString('utf8'));
assert.equal(journal.requestId, originalId); assert.equal(journal.state, 'Unknown', 'The original failure journal must not be rewritten');
const originalHash = hash(originalBytes);
const config = git(project.fullPath, 'config', '--local', '--list');
if (status.receipt.state !== 'Completed') {
  assert.equal(status.canRecover, true, status.reason); assert.equal(status.recoveryRequestId ?? null, null);
  const recoveryRequestId = randomUUID();
  // Never replace this file or invent another ID after a lost response.
  await writeFile(join(output, 'submission.json'), JSON.stringify({ originalId, recoveryRequestId, directory, branch, expectedHead, originalHash, submittedAt: new Date().toISOString() }, null, 2), { flag: 'wx' });
  const response = await fetch(base + endpoint + '/recover', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ requestId: recoveryRequestId }) });
  const text = await response.text(); await writeFile(join(output, 'response.json'), text);
  assert(response.ok, `Recovery ${response.status}: ${text}. Do not submit a new ID.`);
}
const after = await get(endpoint); assert.equal(after.receipt.state, 'Completed');
assert.equal(git(directory, 'rev-parse', 'HEAD'), expectedHead); assert.equal(git(directory, 'symbolic-ref', '--short', 'HEAD'), branch);
assert.equal(git(directory, 'status', '--porcelain=v1'), '');
assert.equal(git(directory, 'for-each-ref', '--format=%(upstream)', 'refs/heads/' + branch), '');
assert.equal(git(project.fullPath, 'config', '--local', '--list'), config); assert.equal(hash(await readFile(originalReceipt)), originalHash);
await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, after, directory, branch, expectedHead, originalReceiptUnchanged: true, originalHash, noUpstream: true, cleanCheckout: true }, null, 2));
console.log('PASS authorized original recovery; same branch/SHA, clean worktree, no upstream, original Unknown receipt unchanged. ' + output);
