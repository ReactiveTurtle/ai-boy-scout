import assert from 'node:assert/strict';
import { readdir, readFile, mkdir, writeFile } from 'node:fs/promises';
import { join, resolve, relative } from 'node:path';
import { createHash } from 'node:crypto';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [phase, relativeOutput] = process.argv.slice(2); assert(['before', 'after'].includes(phase) && relativeOutput);
const output = resolve(relativeOutput), base = 'http://127.0.0.1:5207', board = '/api/plugins/tasks/board';
const historical = '/api/plugins/tasks/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/jira/monitor';
const previous = resolve('artifacts/tasks-plugin/prepared-030-7d3e61bf-03/tasks');
const prepared = resolve('artifacts/tasks-plugin/prepared-033-7d3e61bf-01/tasks');
const installed = resolve('artifacts/todo-graph/plugins/tasks');
const get = async path => { const response = await fetch(base + path, { signal: AbortSignal.timeout(15000) }); assert.equal(response.status, 200, path); return response.json(); };
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
async function files(root) { const result = []; async function walk(directory) { for (const entry of await readdir(directory, { withFileTypes: true })) { assert(!entry.isSymbolicLink()); const path = join(directory, entry.name); if (entry.isDirectory()) await walk(path); else result.push(relative(root, path)); assert(result.length <= 128); } } await walk(root); return result; }
async function matchPackage(root) { const inventory = await files(root); for (const path of inventory) assert.equal(hash(await readFile(join(root, path))), hash(await readFile(join(installed, path))), 'Installed mismatch: ' + path); return inventory.length; }
const config = row => Object.fromEntries(['baseUrl', 'tokenConfigured', 'revision', 'setupCompleted', 'sourceUrl'].map(key => [key, row[key]]));
if (phase === 'before') {
  await mkdir(output, { recursive: false }); const catalog = await get('/api/plugins');
  assert.equal(catalog.plugins.find(row => row.id === 'tasks')?.version, '0.1.15'); const managedFiles = await matchPackage(previous);
  for (const file of (await files(previous)).filter(path => path.startsWith('ui/') || path.startsWith('ui\\'))) assert.equal(hash(await readFile(join(prepared, file))), hash(await readFile(join(previous, file))), 'Backend-only repair changed UI bytes: ' + file);
  const state = await get(board + '/jira/monitor'); assert.equal(state.monitor.problem?.decisionId, 1183074); assert.equal(state.monitor.problem?.code, 'JiraTasksAccess');
  await writeFile(join(output, 'before.json'), JSON.stringify({ checkedAt: new Date().toISOString(), catalog: catalog.plugins.map(({id,version,ownerProjectId}) => ({id,version,ownerProjectId})), managedFiles,
    monitor: state.monitor, jira: config(await get(board + '/jira')), statuses: await get(board + '/jira/statuses'), historical: (await get(historical)).monitor }, null, 2));
  console.log('Recorded installed0.1.15 original incident/history/baseline. GET only.');
} else {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8')); const began = Date.parse(before.checkedAt);
  const deadline = Date.now() + 180000; let state;
  do {
    state = await get(board + '/jira/monitor');
    if (state.monitor.problem && state.monitor.problem.decisionId !== 1183074) throw new Error('A different Jira incident appeared: ' + JSON.stringify(state.monitor.problem));
    if (!state.monitor.problem && Date.parse(state.monitor.lastCycleAt ?? '') > began) break;
    if (Date.now() >= deadline) throw new Error('Original incident/fresh completed cycle not reconciled in180s: ' + JSON.stringify({ lastReadAt: state.monitor.lastReadAt, lastCycleAt: state.monitor.lastCycleAt, problem: state.monitor.problem }));
    await new Promise(resolve => setTimeout(resolve, 2000));
  } while (true);
  assert.equal(state.projectId, null); assert.equal(state.monitor.enabled, true); assert.equal(state.monitor.problem, null);
  const rows = new Map(state.monitor.items.map(row => [row.issue.id, row]));
  for (const old of before.monitor.items) { const now = rows.get(old.issue.id); assert(now, 'Lost observation ' + old.issue.id); assert.equal(now.firstObservedAt, old.firstObservedAt); assert.deepEqual(now.worktree, old.worktree); assert.equal(now.worktreeRevision, old.worktreeRevision); }
  assert.deepEqual(config(await get(board + '/jira')), before.jira); assert.deepEqual((await get(historical)).monitor, before.historical);
  const statuses = await get(board + '/jira/statuses'), colors = new Map(statuses.items.map(row => [row.id, row.color]));
  for (const row of before.statuses.items) assert.equal(colors.get(row.id), row.color, 'Lost color ' + row.id);
  const catalog = await get('/api/plugins'); assert.equal(catalog.plugins.find(row => row.id === 'tasks')?.version, '0.1.16');
  const managedFiles = await matchPackage(prepared);
  for (const file of (await files(previous)).filter(path => path.startsWith('ui/') || path.startsWith('ui\\'))) assert.equal(hash(await readFile(join(prepared, file))), hash(await readFile(join(previous, file))), 'Backend-only repair changed UI bytes: ' + file);
  const mine = state.monitor.items.filter(row => row.issue.assigneeKey === state.monitor.account.key).length;
  const result = { passed: true, checkedAt: new Date().toISOString(), version: '0.1.16', originalIncidentCleared: true, completedFreshCycle: true, lastReadAt: state.monitor.lastReadAt, lastCycleAt: state.monitor.lastCycleAt,
    totalObserved: state.monitor.items.length, assignedToMe: mine, previousObservationsPreserved: before.monitor.items.length, linksAndFirstSeenPreserved: true, settingsAndColorsPreserved: true, historicalSourceUnchanged: true, uiBytesUnchanged: true, managedFilesMatched: managedFiles, agentSentReplyOrRefresh: false };
  await writeFile(join(output, 'after.json'), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result, null, 2));
}
