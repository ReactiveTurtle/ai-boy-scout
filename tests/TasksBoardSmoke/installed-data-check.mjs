import assert from 'node:assert/strict';
import { readdir, readFile, mkdir, writeFile } from 'node:fs/promises';
import { resolve, join, relative } from 'node:path';
import { createHash } from 'node:crypto';
const [phase, relativeOutput] = process.argv.slice(2); assert(['before', 'after'].includes(phase) && relativeOutput);
const output = resolve(relativeOutput), base = 'http://127.0.0.1:5207', project = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const legacy = `/api/plugins/tasks/projects/${project}`, board = '/api/plugins/tasks/board';
const get = async path => { const response = await fetch(base + path); assert.equal(response.status, 200, path); return response.json(); };
const config = value => Object.fromEntries(['baseUrl', 'tokenConfigured', 'revision', 'setupCompleted', 'sourceUrl'].map(key => [key, value[key]]));
const plugins = await get('/api/plugins');
if (phase === 'before') {
  await mkdir(output, { recursive: false });
  assert.equal(plugins.plugins.find(row => row.id === 'tasks')?.version, '0.1.14');
  const monitor = await get(legacy + '/jira/monitor'); assert.equal(monitor.monitor.items.length, 167);
  await writeFile(join(output, 'before.json'), JSON.stringify({ checkedAt: new Date().toISOString(), project, plugins: plugins.plugins.map(({ id, version, ownerProjectId }) => ({ id, version, ownerProjectId })), monitor: monitor.monitor, creations: monitor.creations, jira: config(await get(legacy + '/jira')), statuses: await get(legacy + '/jira/statuses') }, null, 2));
  console.log('Recorded read-only installed baseline: 0.1.14/167 tasks; no decisions or Jira requests.');
} else {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
  const plugin = plugins.plugins.find(row => row.id === 'tasks'); assert.equal(plugin.version, '0.1.15'); assert.equal(plugin.icon, 'view_kanban'); assert.equal(plugin.name, 'Доска Jira');
  const status = await get(board + '/status'); assert(status.ready); assert.equal(status.legacyProjectId, project);
  const monitor = await get(board + '/jira/monitor');
  assert.equal(monitor.projectId, null); assert.deepEqual(monitor.monitor.items, before.monitor.items);
  for (const key of ['account', 'revision', 'startedAt', 'lastReadAt', 'lastCycleAt']) assert.deepEqual(monitor.monitor[key], before.monitor[key], key);
  assert.equal(monitor.monitor.problem?.decisionId, before.monitor.problem?.decisionId); assert.equal(monitor.monitor.problem?.code, before.monitor.problem?.code);
  assert.deepEqual(config(await get(board + '/jira')), before.jira);
  const statuses = await get(board + '/jira/statuses'); assert.deepEqual(statuses.items, before.statuses.items); assert.equal(statuses.revision, before.statuses.revision);
  const historical = await get(legacy + '/jira/monitor'); assert.deepEqual(historical.monitor, before.monitor);
  const unknown = await fetch(base + legacy + '/receipts/6b51189b-2b91-4f04-87b4-33454d03eafe'); assert.equal(unknown.status, 404, 'Old unknown result must not become a fabricated success');
  const prepared = resolve('artifacts/tasks-plugin/prepared-030-7d3e61bf-03/tasks'), installed = resolve('artifacts/todo-graph/plugins/tasks');
  const managed = [];
  async function walk(directory) { for (const entry of await readdir(directory, { withFileTypes: true })) { const file = join(directory, entry.name); if (entry.isDirectory()) await walk(file); else managed.push(relative(prepared, file)); } }
  await walk(prepared);
  const digest = bytes => createHash('sha256').update(bytes).digest('hex');
  for (const file of managed) assert.equal(digest(await readFile(join(installed, file))), digest(await readFile(join(prepared, file))), file);
  await writeFile(join(output, 'after.json'), JSON.stringify({ passed: true, checkedAt: new Date().toISOString(), plugin, migratedTasks: monitor.monitor.items.length, originalHistoryUnchanged: true, jiraSettingsUnchanged: true, statusesUnchanged: true, pendingDecisionId: monitor.monitor.problem?.decisionId, unknownStill404: true, managedFilesMatched: managed.length, userWorktreeCreated: false, userDecisionAnswered: false }, null, 2));
  console.log('PASS installed board: 167 original tasks/settings/statuses/AInbox address preserved, historical source unchanged, old unknown still404, managed files matched.');
}
