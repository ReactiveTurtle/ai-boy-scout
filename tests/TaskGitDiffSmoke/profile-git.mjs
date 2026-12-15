import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
let taskPath = process.env.DIFF_TASK_PATH;
const output = resolve(process.argv[2] ?? 'artifacts/task-git-diff/git-profile');
await mkdir(output, { recursive: true });
const measurements = [];
const run = promisify(execFile);
const common = ['--no-pager', '--no-optional-locks', '--literal-pathspecs', '-c', 'core.fsmonitor=false', '-c', 'gc.auto=0', '-c', 'maintenance.auto=false', '-c', 'diff.suppressBlankEmpty=false'];
async function git(name, directory, args) {
  const start = performance.now();
  const { stdout } = await run('git.exe', [...common, ...args], { cwd: directory, windowsHide: true, maxBuffer: 16 * 1024 * 1024,
    env: { ...process.env, GIT_TERMINAL_PROMPT: '0', GCM_INTERACTIVE: 'Never', LC_ALL: 'C' } });
  const result = { name, ms: performance.now() - start, bytes: Buffer.byteLength(stdout) };
  measurements.push(result); console.log(JSON.stringify(result));
  return stdout.trimEnd();
}
try {
  if (!taskPath) {
    const projects = await (await fetch(base + '/api/projects')).json();
    for (const project of projects) {
      const tasks = await (await fetch(`${base}/api/projects/${project.id}/tasks`)).json();
      const task = tasks.find(task => !task.isArchived);
      if (task) { taskPath = `/projects/${project.id}/tasks/${task.id}`; break; }
    }
  }
  assert(taskPath, 'Need an existing task; optionally set DIFF_TASK_PATH.');
  const start = performance.now();
  const response = await fetch(base + '/api' + taskPath + '/git');
  assert(response.ok);
  const status = await response.json(); assert.equal(status.state, 'Ready', JSON.stringify(status));
  measurements.push({ name: 'status-api', ms: performance.now() - start });
  const root = status.worktreePath;
  const baseCommit = await git('base', root, ['rev-parse', '--verify', 'refs/remotes/' + status.originBaseRef]);
  for (let sample = 0; sample < 3; sample++) {
    await git('process-start+head', root, ['rev-parse', '--verify', 'HEAD']);
    await git('status', root, ['status', '--porcelain=v1', '-z', '--untracked-files=normal', '--ignore-submodules=none']);
    await git('conflicts', root, ['diff', '--name-only', '--diff-filter=U', '-z', '--ignore-submodules=none']);
    await git('ahead-behind', root, ['rev-list', '--left-right', '--count', baseCommit + '...HEAD']);
    const options = ['--no-abbrev', '--find-renames', '--no-ext-diff', '--no-textconv', '--no-relative', '--submodule=short'];
    await git('raw-diff', root, ['diff', '--raw', '-z', ...options, baseCommit, '--']);
    await git('patch', root, ['diff', '--patch', '--no-color', ...options, '--src-prefix=a/', '--dst-prefix=b/', '--unified=3', baseCommit, '--']);
    await git('untracked', root, ['ls-files', '--others', '--exclude-standard', '-z', '--']);
  }
} finally { await writeFile(resolve(output, 'timing.json'), JSON.stringify(measurements, null, 2)); }
