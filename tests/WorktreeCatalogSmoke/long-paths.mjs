import { spawnSync } from 'node:child_process';
import { readFile, writeFile } from 'node:fs/promises';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const previous = JSON.parse(await readFile('artifacts/worktree-catalog/installed/browser-result.json', 'utf8'));
function count(raw) { const records = raw.split('\0'); let result = 0; for (let i = 0; i < records.length; i++) { if (/^[1?u] /.test(records[i])) result++; else if (records[i].startsWith('2 ')) { result++; i++; } } return result; }
const results = previous.native.map(row => {
  const run = longPaths => {
    const result = spawnSync('git', ['--no-optional-locks', '-c', 'core.fsmonitor=false', ...(longPaths ? ['-c', 'core.longpaths=true'] : []), '-C', row.path,
      'status', '--porcelain=v2', '--branch', '--ahead-behind', '-z', '--untracked-files=all', '--ignore-submodules=none', '--renames'], { encoding: 'utf8', timeout: 20000 });
    if (result.error) throw result.error;
    return { exitCode: result.status, files: count(result.stdout), stderr: result.stderr };
  };
  return { path: row.path, normal: run(false), longPaths: run(true) };
});
const projects = await (await fetch('http://127.0.0.1:5207/api/projects')).json();
const project = projects.find(project => project.fullPath.replaceAll('\\', '/').toLowerCase() === 'c:/projects/service-management');
if (project) for (const row of results.filter(row => row.normal.stderr)) {
  const url = new URL(`http://127.0.0.1:5207/api/projects/${project.id}/git/status`); url.searchParams.set('directory', row.path);
  const response = await fetch(url); row.existingWorktreeStatus = { status: response.status, body: await response.json() };
}
await writeFile('artifacts/worktree-catalog/installed/long-paths.json', JSON.stringify(results, null, 2));
console.log(JSON.stringify(results.filter(row => row.normal.stderr || row.longPaths.stderr || row.normal.files !== row.longPaths.files), null, 2));
