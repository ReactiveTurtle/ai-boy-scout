import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, output, directory, requestId, cleanDirectory, branch, cleanBranch] = process.argv.slice(2);
assert.equal(new URL(base).hostname, '127.0.0.1'); assert.notEqual(new URL(base).port, '5207');
const owned = resolve('artifacts/worktree-removal-queue').toLowerCase();
assert(resolve(directory).toLowerCase().startsWith(owned) && resolve(cleanDirectory).toLowerCase().startsWith(owned), 'Owned fixture paths only.');
async function get(path) { const response = await fetch(base + path, { signal: AbortSignal.timeout(10000) }); assert(response.ok); return response.json(); }
const writesBefore = (await get('/fixture/api-writes')).items.length;
const requestsBefore = (await get('/fixture/ui-requests')).items.length;
const before = (await get(`/api/plugins/git-worktrees/projects/${projectId}/removal-queue`)).items.find(job => job.requestId === requestId);
const args = ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', resolve('tests/WorktreeRemovalQueueSmoke/chrome-window.ps1'), '-Url', `${base}/projects/${projectId}`, '-OutputDirectory', output, '-WaitForUserFocus'];
const result = { browserPassed: false, cdp: false, method: 'Windows UI Automation / visible Google Chrome', directory, requestId };
console.log('Native GUI fixture: ' + output);
let launched = false;
try {
  result.http = [];
  async function staticRead(path, expectedType) {
    const response = await fetch(base + path, { signal: AbortSignal.timeout(10000) });
    const text = await response.text(), type = response.headers.get('content-type') ?? '';
    result.http.push({ path, status: response.status, type, bytes: Buffer.byteLength(text) });
    assert(response.ok && type.includes(expectedType), `Fixture HTTP failed: ${path}, ${response.status}, ${type}`);
    return text;
  }
  const document = await staticRead(`/projects/${projectId}`, 'text/html');
  assert(document.includes('<app-root>') && document.includes('<title>TodoGraph</title>'));
  const assets = [...document.matchAll(/(?:src|href)="([^"?#]+\.(?:js|css))[^\"]*"/g)].map(match => new URL(match[1], base + '/').pathname);
  assert(assets.length > 0);
  for (const asset of [...new Set(assets)]) await staticRead(asset, asset.endsWith('.js') ? 'javascript' : 'text/css');
  const catalog = await get('/api/plugins');
  assert.equal(catalog.plugins.find(plugin => plugin.id === 'git-worktrees')?.version, '2.0.12');
  const configured = await get(`/api/plugins/projects/${projectId}`);
  assert(configured.plugins.some(plugin => plugin.id === 'git-worktrees' && plugin.enabled));
  result.httpPassed = true;
  if (process.argv.includes('--http-only')) {
    console.log('PASS fixture HTTP preflight only: actual host document/static assets, plugin catalog and enabled project. No browser/visual claim.');
  } else {
  launched = true;
  const child = spawn('powershell.exe', [...args, '-BlockedDirectory', directory, '-CleanDirectory', cleanDirectory, '-BlockedBranch', branch, '-CleanBranch', cleanBranch], { stdio: 'inherit', windowsHide: true, timeout: 180000 });
  const code = await new Promise((done, reject) => { child.once('error', reject); child.once('close', done); });
  result.childCode = code; result.childSignal = child.signalCode;
  assert.equal(code, 0, 'Native visible-Chrome actual UI sequence failed.');
  const queue = await get(`/api/plugins/git-worktrees/projects/${projectId}/removal-queue`);
  assert.deepEqual(queue.items.find(job => job.requestId === requestId), before, 'Inspection continued the blocked fixture without consent.');
  const completed = queue.items.find(job => job.directory === cleanDirectory);
  assert.equal(completed.state, 'Completed'); assert.equal(completed.permanent, true);
  assert.equal(completed.archive.archives.length, 0);
  result.writes = (await get('/fixture/api-writes')).items.slice(writesBefore);
  assert.deepEqual(result.writes, [`POST /api/plugins/git-worktrees/projects/${projectId}/removal-queue`]);
  result.browserPassed = true;
  console.log('PASS actual UI in ordinary visible Chrome/native input: compact partial state, addressed diagnostics, wide/narrow/zoom, one confirmation, completed own deletion without ZIP; blocked fixture unchanged.');
  }
} catch (error) { result.error = error.message; throw error; }
finally {
  try { result.requests = (await get('/fixture/ui-requests')).items.slice(requestsBefore); } catch (error) { result.requestLogError = error.message; }
  if (launched) {
    const cleanup = spawn('powershell.exe', [...args, '-CloseOnly'], { stdio: 'inherit', windowsHide: true, timeout: 20000 });
    result.cleanupCode = await new Promise((done, reject) => { cleanup.once('error', reject); cleanup.once('close', done); });
  }
  await writeFile(join(output, 'gui-permanent-result.json'), JSON.stringify(result, null, 2));
  if (launched) assert.equal(result.cleanupCode, 0, 'Owned Chrome cleanup needs inspection; no force applied.');
}
