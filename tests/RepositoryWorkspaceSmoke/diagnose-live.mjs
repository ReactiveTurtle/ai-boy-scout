import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const projects = await (await fetch(base + '/api/projects')).json();
const checks = [];
for (const project of projects) {
  const inventory = await fetch(`${base}/api/projects/${project.id}/git/worktrees`);
  if (!inventory.ok) { checks.push({ project: project.name, inventoryStatus: inventory.status }); continue; }
  const trees = (await inventory.json()).worktrees;
  const primary = trees.find(tree => tree.isMainWorktree);
  if (!primary?.branch) continue;
  for (const tree of trees.filter(tree => tree.exists && !tree.prunable)) {
    const query = new URLSearchParams({ directory: tree.path, baseBranch: primary.branch });
    const response = await fetch(`${base}/api/projects/${project.id}/git/diff?${query}`);
    const snapshot = await response.json();
    checks.push({ projectId: project.id, project: project.name, directory: tree.path, base: primary.branch, status: response.status,
      state: snapshot.state, message: snapshot.message, warning: snapshot.warning, files: snapshot.files?.length });
  }
}
const output = resolve('artifacts/repository-workspace/live'); await mkdir(output, { recursive: true });
await writeFile(resolve(output, 'diff-diagnostics.json'), JSON.stringify(checks, null, 2));
console.log(JSON.stringify(checks, null, 2));
