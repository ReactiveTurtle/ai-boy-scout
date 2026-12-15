import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.argv[2] ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/worktree-removal-queue/contract-probe'); await mkdir(output, { recursive: true });
const catalog = await (await fetch(base + '/api/plugins')).json();
const version = catalog.plugins.find(plugin => plugin.id === 'git-worktrees')?.version;
const projects = await (await fetch(base + '/api/projects')).json();
let project;
for (const candidate of projects) {
  const response = await fetch(`${base}/api/plugins/projects/${candidate.id}`);
  if (response.ok && (await response.json()).plugins?.some(plugin => plugin.id === 'git-worktrees' && plugin.enabled)) { project = candidate; break; }
}
assert(project, 'An enabled project is required');
const url = `${base}/api/plugins/git-worktrees/projects/${project.id}/removal-queue`;
const before = await (await fetch(url)).json();
const results = [];
for (const includeIgnored of [false, true]) {
  // Empty RequestId is rejected BEFORE admission in every supported queue version.
  // This is a negative contract probe, never consent to delete a user's worktree.
  const payload = { requestId: '00000000-0000-0000-0000-000000000000', directory: project.fullPath, expectedHead: null, expectedBranch: null, ...(includeIgnored ? { includeIgnored: true } : {}) };
  const response = await fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload) });
  const body = await response.text(); assert.equal(response.status, 400);
  results.push({ includeIgnored, status: response.status, contentType: response.headers.get('content-type'), body });
}
assert.deepEqual(await (await fetch(url)).json(), before, 'Negative probes must not add or alter queue operations');
const result = { version, projectId: project.id, results, queueUnchanged: true };
await writeFile(resolve(output, 'result.json'), JSON.stringify(result, null, 2));
console.log(JSON.stringify(result, null, 2));
