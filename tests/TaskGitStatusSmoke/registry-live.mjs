import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { resolve, normalize } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/task-git-status/registry-live');
await mkdir(output, { recursive: true });
const get = async path => {
  const response = await fetch(base + path);
  assert(response.ok, `${response.status}: ${path}`);
  return { value: await response.json(), headers: response.headers };
};
const git = async (directory, args) => (await promisify(execFile)(process.platform === 'win32' ? 'git.exe' : 'git',
  ['--no-optional-locks', '-C', directory, ...args], { windowsHide: true, maxBuffer: 2 * 1024 * 1024 })).stdout;
const pathKey = value => process.platform === 'win32' ? normalize(value).toUpperCase() : normalize(value);
const projects = (await get('/api/projects')).value;
const skipped = [];
let checked;
for (const project of projects) {
  const tasks = (await get(`/api/projects/${project.id}/tasks`)).value;
  if (!tasks.length) continue;
  const path = `/api/projects/${project.id}/tasks/${tasks[0].id}/git/registry`;
  const response = await fetch(base + path);
  assert(response.status < 500, `Unexpected registry server error ${response.status}: ${path}`);
  if (!response.ok) { skipped.push({ projectId: project.id, status: response.status }); continue; }
  assert.match(response.headers.get('cache-control') ?? '', /no-store/);
  const snapshot = await response.json();
  const branches = (await git(snapshot.repositoryPath, ['for-each-ref', '--format=%(refname)', 'refs/heads/']))
    .trim().split(/\r?\n/).filter(Boolean).map(ref => ref.slice('refs/heads/'.length)).sort();
  const worktrees = (await git(snapshot.repositoryPath, ['worktree', 'list', '--porcelain', '-z']))
    .split('\0').filter(field => field.startsWith('worktree ')).map(field => pathKey(field.slice(9))).sort();
  assert.deepEqual(snapshot.resources.filter(item => item.kind === 'Branch' && item.exists).map(item => item.name).sort(), branches);
  const listedPaths = snapshot.resources.filter(item => item.kind === 'Worktree')
    .map(item => pathKey(item.name));
  assert(worktrees.every(path => listedPaths.includes(path)), 'All actual Git worktrees are visible');
  assert(snapshot.resources.every(item => item.creation ? item.creationOrigin === 'RecordedModuleCreation' &&
    item.creation.creator === 'GitWorkspaces' && /^[0-9a-f]{40}([0-9a-f]{24})?$/.test(item.creation.initialCommit) &&
    item.creation.operationId && item.creation.confirmedAt : item.creationOrigin === 'Unknown'), 'Origin requires a confirmed historical receipt, never a guessed owner');
  assert(snapshot.resources.every(item => !item.connection || item.connection.creationOrigin === 'Unknown' && item.connection.relationship === 'Connected'));
  const history = await get(path + '/history');
  assert.match(history.headers.get('cache-control') ?? '', /no-store/);
  assert(history.value.events.length <= 50);
  assert(history.value.events.every((item, index, list) => item.sequence > (list[index - 1]?.sequence ?? 0)));
  const creations = await get(path.replace(/\/registry$/, '/creations'));
  assert.match(creations.headers.get('cache-control') ?? '', /no-store/);
  assert(creations.value.items.length <= 50);
  assert(creations.value.items.every(item => ['Completed', 'Unconfirmed', 'Uncertain'].includes(item.state) &&
    (item.state === 'Completed' ? item.confirmedAt : item.confirmedAt === null)));
  const foreign = await fetch(base + `/api/projects/00000000-0000-0000-0000-000000000000/tasks/${tasks[0].id}/git/registry`);
  assert.equal(foreign.status, 404);
  const comments = await get(path.replace(/\/registry$/, '/comments'));
  assert.match(comments.headers.get('cache-control') ?? '', /no-store/);
  assert(comments.value.items.length <= 50);
  assert(comments.value.items.every(item => item.id && item.text && item.target?.fileVersion && item.target.path && !('patch' in item)));
  const foreignComments = await fetch(base + `/api/projects/00000000-0000-0000-0000-000000000000/tasks/${tasks[0].id}/git/comments`);
  assert.equal(foreignComments.status, 404);
  checked = { projectId: project.id, taskId: tasks[0].id, snapshot, history: history.value, creations: creations.value, comments: comments.value,
    independentGit: { branches, worktrees }, skipped, methods: ['GET'], checkedAt: new Date().toISOString() };
  break;
}
assert(checked, 'At least one accessible real project/task Git registry is required.');
await writeFile(resolve(output, 'result.json'), JSON.stringify(checked, null, 2));
console.log(`PASS installed Git registry: actual Git branches/worktrees, provenance/creation receipts, file-comment history schema/no-store/ownership; GET only; ${output}`);
