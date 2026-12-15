import assert from 'node:assert/strict';
import { readdir, readFile, mkdir, writeFile } from 'node:fs/promises';
import { join, resolve, relative } from 'node:path';
import { createHash } from 'node:crypto';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [phase, relativeOutput, requestedVersion, requestedPackage, projection = 'full'] = process.argv.slice(2); assert(['before', 'after', 'live-search'].includes(phase) && relativeOutput && ['full', 'paged'].includes(projection));
const expectedVersion = requestedVersion ?? (phase === 'before' ? '0.1.16' : '0.1.17'), candidatePath = requestedPackage ?? 'artifacts/tasks-plugin/prepared-036-7d3e61bf-01/tasks';
const output = resolve(relativeOutput), base = 'http://127.0.0.1:5207', board = '/api/plugins/tasks/board';
const previous = resolve('artifacts/tasks-plugin/prepared-033-7d3e61bf-01/tasks'), prepared = resolve(candidatePath), installed = resolve('artifacts/todo-graph/plugins/tasks');
const project = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const request = async (path, body) => { const response = await fetch(base + path, { method: body ? 'POST' : 'GET', body: body ? JSON.stringify(body) : undefined, headers: body ? { 'Content-Type': 'application/json' } : undefined, redirect: 'error', signal: AbortSignal.timeout(20000) }); const text = await response.text(); let result; try { result = JSON.parse(text); } catch { throw new Error(path + ': HTTP ' + response.status + ', invalid JSON response (' + text.length + ' characters)'); } assert.equal(response.status, 200, path + ': ' + JSON.stringify(result)); return result; };
async function files(root) { const result = []; async function walk(directory) { for (const entry of await readdir(directory, { withFileTypes: true })) { assert(!entry.isSymbolicLink()); const path = join(directory, entry.name); if (entry.isDirectory()) await walk(path); else result.push(relative(root, path)); assert(result.length <= 128); } } await walk(root); return result; }
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
async function match(root) { const names = await files(root); for (const name of names) assert.equal(hash(await readFile(join(root, name))), hash(await readFile(join(installed, name))), 'Installed mismatch: ' + name); return names.length; }
async function monitorSnapshot() {
  if (projection === 'full') return (await request(board + '/jira/monitor')).monitor;
  // Explicit use of the UI's supported owner page API, not an automatic fallback
  // from a failed full read. Read sequentially; reject a changing/mixed snapshot.
  let first, stamp; const items = [], ids = new Set();
  for (const assignment of ['mine', 'previous']) {
    let page = 0, expected;
    do {
      const current = await request(board + `/jira/monitor/page?assignment=${assignment}&page=${page}&size=25`);
      assert(current.monitor); const fingerprint = JSON.stringify([current.monitor.revision, current.monitor.lastReadAt, current.monitor.lastCycleAt,
        current.monitor.account?.key, current.monitor.account?.baseUrl, current.page.mine, current.page.previous]);
      if (!first) { first = current; stamp = fingerprint; } else assert.equal(fingerprint, stamp, 'Snapshot changed between page reads; do not combine it.');
      expected ??= current.page.total; assert.equal(current.page.total, expected); assert.equal(current.page.index, page);
      for (const row of current.monitor.items) { assert(!ids.has(row.issue.id), 'Duplicate observation across pages'); ids.add(row.issue.id); items.push(row); }
      page++;
    } while (page * 25 < expected);
  }
  assert.equal(items.length, first.page.mine + first.page.previous);
  return { ...first.monitor, items };
}
if (phase === 'before') {
  await mkdir(output, { recursive: false }); const plugins = await request('/api/plugins'); assert.equal(plugins.plugins.find(row => row.id === 'tasks')?.version, expectedVersion);
  const managed = await match(requestedPackage ? prepared : previous); const monitor = await monitorSnapshot();
  const originalSearch = expectedVersion === '0.1.16' ? null : (await request(`/api/plugins/tasks/projects/${project}/jira/issues/1205487/search`)).search;
  await writeFile(join(output, 'before.json'), JSON.stringify({ checkedAt: new Date().toISOString(), version: expectedVersion, projection, managed, monitor, originalSearch, jira: await request(board + '/jira'), statuses: await request(board + '/jira/statuses') }, null, 2));
  console.log('Recorded actual original' + expectedVersion + '/managed SHA/history/original search; no mutations.');
} else if (phase === 'after') {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8')); const plugins = await request('/api/plugins'); assert.equal(plugins.plugins.find(row => row.id === 'tasks')?.version, expectedVersion);
  const managed = await match(prepared), snapshot = await monitorSnapshot(); const rows = new Map(snapshot.items.map(row => [row.issue.id, row]));
  if (before.originalSearch) {
    const saved = (await request(`/api/plugins/tasks/projects/${project}/jira/issues/1205487/search/${before.originalSearch.requestId}`)).search;
    for (const field of ['requestId', 'projectId', 'issueId', 'model', 'variant']) assert.equal(saved[field], before.originalSearch[field]);
    if (['Completed', 'Failed', 'Canceled'].includes(before.originalSearch.state)) assert.deepEqual(saved, before.originalSearch);
  }
  for (const old of before.monitor.items) { const now = rows.get(old.issue.id); assert(now); assert.equal(now.firstObservedAt, old.firstObservedAt); assert.equal(now.worktreeRevision, old.worktreeRevision); assert.deepEqual(now.worktree, old.worktree); }
  const { observedAt: oldTime, ...oldJira } = before.jira, { observedAt: newTime, ...newJira } = await request(board + '/jira');
  assert.deepEqual(newJira, oldJira);
  const statuses = await request(board + '/jira/statuses'); const colors = new Map(statuses.items.map(row => [row.id, row.color])); for (const row of before.statuses.items) assert.equal(colors.get(row.id), row.color);
  const mine = snapshot.items.filter(row => row.issue.assigneeKey === snapshot.account.key), first = await request(board + '/jira/monitor/page?size=25');
  assert.equal(first.page.mine, mine.length); assert(first.monitor.items.length <= 25); assert.equal(first.page.previous, snapshot.items.length - mine.length);
  const second = await request(board + '/jira/monitor/page?size=25&page=1');
  assert(first.monitor.items.every(row => !second.monitor.items.some(other => other.issue.id === row.issue.id)));
  const key = second.monitor.items[0]?.issue.key ?? first.monitor.items[0].issue.key;
  const search = await request(board + '/jira/monitor/page?query=' + encodeURIComponent(key)); assert(search.monitor.items.some(row => row.issue.key === key));
  const status = first.page.statuses.find(row => row.count > 0); const filtered = await request(board + '/jira/monitor/page?statusId=' + encodeURIComponent(status.id)); assert(filtered.monitor.items.every(row => row.issue.statusId === status.id));
  assert.equal(filtered.page.total, mine.filter(row => row.issue.statusId === status.id).length);
  const result = { passed: true, checkedAt: new Date().toISOString(), version: expectedVersion, managed, preservedObservations: before.monitor.items.length, settingsColorsLinksFirstSeenPreserved: true, firstPage: first.monitor.items.length, totalMine: first.page.mine, secondPage: second.monitor.items.length, searchOutsideFirstPage: key, statusFilter: status.name, liveAiOrLinkStarted: false };
  await writeFile(join(output, `after-${expectedVersion}.json`), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result, null, 2));
} else {
  // One addressed read-only runtime check using the project's saved model; no link/Git.
  await mkdir(output, { recursive: false });
  const trees = await request(`/api/plugins/tasks/projects/${project}/worktrees`); assert(trees.loaded && !trees.error);
  const monitor = (await request(board + '/jira/monitor')).monitor;
  const selected = monitor.items.find(row => trees.items.some(tree => tree.branch?.toUpperCase().includes(row.issue.key.toUpperCase()))) ?? monitor.items[0];
  const profile = await request(`/api/plugins/tasks/projects/${project}/ai-profiles/find-worktree`); assert(profile.profile?.model, 'Saved model missing; do not substitute another.');
  const path = `/api/plugins/tasks/projects/${project}/jira/issues/${encodeURIComponent(selected.issue.id)}/search`, requestId = crypto.randomUUID();
  await writeFile(join(output, 'intent.json'), JSON.stringify({ projectId: project, issueId: selected.issue.id, key: selected.issue.key, requestId, ...profile.profile }, null, 2));
  let state = await request(path, { requestId, expectedRevision: selected.worktreeRevision, model: profile.profile.model, variant: profile.profile.variant });
  const deadline = Date.now() + 210000;
  while (['Queued', 'Running'].includes(state.search.state) && Date.now() < deadline) { await new Promise(resolve => setTimeout(resolve, 2000)); state = await request(path + '/' + requestId); }
  await writeFile(join(output, 'result.json'), JSON.stringify(state, null, 2));
  assert.equal(state.search.state, 'Completed', 'Original live search not completed; retain intent, do not start a new one.');
  const after = (await request(board + '/jira/monitor')).monitor.items.find(row => row.issue.id === selected.issue.id); assert.equal(after.worktreeRevision, selected.worktreeRevision); assert.deepEqual(after.worktree, selected.worktree);
  console.log(JSON.stringify({ passed: true, liveLlm: true, requestId, key: selected.issue.key, candidates: state.search.candidates.length, noLinkOrGit: true }, null, 2));
}
