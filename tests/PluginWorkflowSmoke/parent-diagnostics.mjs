import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', output = resolve(process.env.TODOGRAPH_PARENT_DIAGNOSTICS_OUTPUT ?? 'artifacts/plugin-workflow/itr018-diagnostics');
await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok); return response.json(); }
for (const project of await get('/api/projects')) {
  const inventory = await get(`/api/projects/${project.id}/git/worktrees?details=true`);
  const tree = inventory.worktrees.find(tree => !tree.isMainWorktree && tree.exists && !tree.prunable && tree.summary?.state === 'Ready' && tree.summary?.isDirty === false);
  if (!tree) continue;
  function git(longpaths, ...args) { return execFileSync('git', ['--no-pager', '--no-optional-locks', ...(longpaths ? ['-c', 'core.longpaths=true'] : []), ...args], { cwd: tree.path, encoding: 'utf8', windowsHide: true }); }
  const reference = 'HEAD^1', baseCommit = git(true, 'rev-parse', '--verify', reference).trim();
  const native = {};
  for (const [label, longpaths] of [['explicitLongpaths', true], ['defaultConfig', false]]) {
    const paths = git(longpaths, 'diff', '--no-ext-diff', '--no-textconv', '--name-only', '-z', baseCommit, '--').split('\0').filter(Boolean);
    native[label] = { count: paths.length, paths: paths.slice(0, 20), statusCount: git(longpaths, 'status', '--porcelain=v1', '-z').split('\0').filter(Boolean).length };
  }
  const observed = await get(`/api/plugins/git-changes/projects/${project.id}/parent?${new URLSearchParams({ directory: tree.path })}`);
  await writeFile(join(output, 'result.json'), JSON.stringify({ projectId: project.id, directory: tree.path, reference, baseCommit, native, observed }, null, 2));
  console.log(JSON.stringify({ directory: tree.path, reference, baseCommit, native, observed }, null, 2));
  break;
}
