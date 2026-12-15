import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = 'http://127.0.0.1:5207', projectId = '37db93da-0111-4b8f-ba22-db7b003d91bb', requestId = 'f0f84b3f-6611-4c41-8e67-fd29ce60794d';
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
async function get(path) { const response = await fetch(base + path, { signal: AbortSignal.timeout(15000) }); assert(response.ok); return response.json(); }
const plugins = await get('/api/plugins'); assert.equal(plugins.plugins.find(plugin => plugin.id === 'git-worktrees')?.version, '2.0.12');
const queue = `/api/plugins/git-worktrees/projects/${projectId}/removal-queue`;
const before = (await get(queue)).items.find(job => job.requestId === requestId);
assert.equal(before?.state, 'AwaitingDecision', 'Never resume or fabricate an actual decision for verification.');
const args = ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', resolve('tests/WorktreeRemovalQueueSmoke/chrome-window.ps1'), '-Url', `${base}/projects/${projectId}`, '-OutputDirectory', output, '-ReadOnly', '-WaitForUserFocus'];
const result = { browserPassed: false, cdp: false, method: 'Windows UI Automation / visible Google Chrome', requestId, directory: before.directory, destructiveActions: 0 };
try {
  const child = spawn('powershell.exe', [...args, '-BlockedDirectory', before.directory, '-BlockedBranch', before.branch], { stdio: 'inherit', windowsHide: true, timeout: 180000 });
  const code = await new Promise((done, reject) => { child.once('error', reject); child.once('close', done); });
  assert.equal(code, 0, 'Installed visible Chrome read-only sequence failed.');
  const address = job => ({ requestId: job.requestId, directory: job.directory, branch: job.branch, state: job.state,
    decisionId: job.archive?.decisionId, inboxId: job.archive?.inboxId, mutationId: job.archive?.mutationId,
    archives: job.archive?.archives.map(file => ({ id: file.id, path: file.path, keepUntil: file.keepUntil })) });
  assert.deepEqual(address((await get(queue)).items.find(job => job.requestId === requestId)), address(before));
  result.browserPassed = true;
  console.log('PASS installed actual UI via native visible Chrome: original decision untouched, same permanent action, wide/narrow/zoom and final PNG; no delete/stop/decision actions invoked.');
} catch (error) { result.error = error.message; throw error; }
finally {
  const cleanup = spawn('powershell.exe', [...args, '-CloseOnly'], { stdio: 'inherit', windowsHide: true, timeout: 20000 });
  result.cleanupCode = await new Promise((done, reject) => { cleanup.once('error', reject); cleanup.once('close', done); });
  await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
  assert.equal(result.cleanupCode, 0, 'Owned Chrome cleanup needs inspection; no force applied.');
}
