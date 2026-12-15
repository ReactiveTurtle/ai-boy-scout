import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { DatabaseSync } from 'node:sqlite';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION)
  throw new Error('Use invoke-update.ps1: lifecycle then build/test locks.');
const [projectId, directory, evidence] = process.argv.slice(2);
assert(projectId && directory && evidence, 'Pass project ID, registered worktree and a new evidence directory.');
const output = resolve(evidence); await mkdir(output, { recursive: true });
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const db = new DatabaseSync(join(process.env.LOCALAPPDATA, 'todo-graph-v2/todo-graph.db'), { readOnly: true });
function counts() {
  return Object.fromEntries(['project_tasks', 'repository_workspaces', 'process_runs', 'application_launch_attempts']
    .map(table => [table, db.prepare(`SELECT COUNT(*) AS count FROM ${table}`).get().count]));
}
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: HTTP ${response.status}`); return response.json(); }
try {
  const before = counts();
  const identity = {};
  for (const [name, source] of [['TodoGraph.Module.dll', 'src/TodoGraph.Api'], ['TodoGraph.Infrastructure.dll', 'src/TodoGraph.Infrastructure']]) {
    const hash = bytes => createHash('sha256').update(bytes).digest('hex');
    const installed = hash(await readFile(resolve('artifacts/todo-graph', name)));
    assert.equal(installed, hash(await readFile(resolve(source, 'bin/Release/net10.0', name)))); identity[name] = installed;
  }
  const selection = await get(`/api/projects/${projectId}/application-launch-provider`);
  // Never select a provider or start/stop anything in this read-only proof.
  assert.equal(selection.pluginId, null, 'A real binding exists: do not adopt a different operational scope silently.');
  const endpoint = `/api/projects/${projectId}/worktree/application?directory=${encodeURIComponent(directory)}`;
  const first = await get(endpoint), second = await get(endpoint);
  for (const view of [first, second]) {
    assert.equal(resolve(view.directory).toLowerCase(), resolve(directory).toLowerCase());
    assert.equal(view.providerId, selection.pluginId); assert.equal(view.bindingRevision, selection.revision);
    assert.equal(view.canStart, false); assert.equal(view.canStop, false); assert.equal(view.instanceId, null);
    assert(view.startDisabledReason.includes('провайдера')); assert(view.profileVersion);
    assert(!Object.hasOwn(view, 'taskId') && !Object.hasOwn(view, 'profile'));
    for (const service of view.services) assert(!Object.hasOwn(service, 'command') && !Object.hasOwn(service, 'scriptPath'));
  }
  const after = counts(); assert.deepEqual(after, before, 'Read-only worktree preview created a context/task/process/attempt.');
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, readOnly: true, identity, before, after, first, second,
    realBoundLaunchChecked: false, browserChecked: false, packagesOrBindingChanged: false }, null, 2));
  console.log('PASS installed worktree GET: actual Release HTTP, no task/workspace/process/attempt creation, unchanged binding: ' + output);
} finally { db.close(); }
