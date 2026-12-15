import assert from 'node:assert/strict';
import { randomUUID, createHash } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { execFileSync } from 'node:child_process';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const projectId = process.env.TODOGRAPH_REVIEW_PROJECT_ID ?? '37db93da-0111-4b8f-ba22-db7b003d91bb';
const directory = process.env.TODOGRAPH_TREE_DIRECTORY ?? 'C:\\projects\\service-management\\.worktrees\\feature-TRAVELLINE-34760-display-weekly-prices-on-edit';
const output = resolve('artifacts/plugin-workflow/comment-save-installed'); await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
const query = new URLSearchParams({ directory });
const historyPath = `/api/projects/${projectId}/git/review/comments?${query}`;
const parent = await get(`/api/plugins/git-changes/projects/${projectId}/parent?${query}`);
assert.equal(parent.state, 'Ready');
const file = parent.files.find(file => file.kind === 'Text' && file.version?.kind === 'ContentFingerprint'); assert(file);
const before = await get(historyPath);
const git = (...args) => execFileSync('git', ['--no-optional-locks', '-c', 'core.fsmonitor=false', ...args], { cwd: directory, encoding: 'utf8', windowsHide: true }).trim();
const digest = bytes => createHash('sha256').update(bytes).digest('hex');
async function fingerprint() { return { head: git('rev-parse', 'HEAD'), refs: git('for-each-ref', '--format=%(refname)%00%(objectname)%00%(upstream)'), config: git('config', '--local', '--list'),
  index: digest(await readFile(join(git('rev-parse', '--absolute-git-dir'), 'index'))), status: git('status', '--porcelain=v1', '-z', '--untracked-files=all') }; }
const originalGit = await fingerprint();
// Deliberately impossible expected version. This must exercise capture and reject BEFORE insertion;
// do not submit an ordinary save into a user's real review history for a smoke check.
const request = { requestId: randomUUID(), directory, comparison: 'Parent', fileId: file.id,
  expectedVersion: { id: `v1:${'0'.repeat(64)}`, kind: 'ContentFingerprint' }, text: 'Диагностика: устаревшая версия должна быть отклонена' };
assert.notEqual(request.expectedVersion.id, file.version.id);
const started = performance.now();
const response = await fetch(`${base}/api/projects/${projectId}/git/review/comments`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(request) });
const elapsedMs = performance.now() - started, body = await response.text();
assert.equal(response.status, 409, body); assert.match(body, /версия|изменил/);
const after = await get(historyPath); assert.deepEqual(after, before); assert.deepEqual(await fingerprint(), originalGit);
const assemblies = {};
for (const [name, source] of [['GitWorkspaces.dll', 'src/Modules/GitWorkspaces/bin/Release/net10.0/GitWorkspaces.dll'], ['ModuleContracts.dll', 'src/Modules/Contracts/bin/Release/net10.0/ModuleContracts.dll'], ['TodoGraph.Module.dll', 'src/TodoGraph.Api/bin/Release/net10.0/TodoGraph.Module.dll']]) {
  const installed = digest(await readFile(resolve('artifacts/todo-graph', name)));
  const built = digest(await readFile(resolve(source))); assert.equal(installed, built, `${name}: installation differs from final source build`); assemblies[name] = installed;
}
await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, base, projectId, directory, selectedFile: file.path, elapsedMs,
  staleSaveRejected: true, historyUnchanged: true, gitUnchanged: true, assemblies,
  notChecked: 'Successful saves in user history are intentionally not performed; those run in the isolated HTTP/Git/SQLite fixture.' }, null, 2));
console.log(`PASS installed review capture: stale request rejected in ${elapsedMs.toFixed(0)}ms, no history/Git changes, deployed binaries match source; ${output}`);
