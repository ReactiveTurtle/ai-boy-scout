import assert from 'node:assert/strict';
import { readFile, readdir, mkdir, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { resolve, join, relative } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1 for this read-only check; run actual update outside it.');
const [action, outputArg, operationArg] = process.argv.slice(2);
assert(['capture', 'check', 'check-accounted'].includes(action) && outputArg, 'Pass capture|check|check-accounted and a unique evidence directory.');
const output = resolve(outputArg), base = 'http://127.0.0.1:5207';
const roots = {
  'development-chat': 'artifacts/plugin-baselines/development-chat/df33cb853b15cc1b73090e2e1bae6a24388c5a4ab3a08815ab85522db145f49d/package',
  'git-changes': 'artifacts/plugin-baselines/git-changes/4d95ec05f4ccf06165f1bd976fa51ca87eaf8c958d16ca903dbd2c2731a29cef/package',
  'git-commit': 'artifacts/plugin-baselines/git-commit/eba562461ed93d2edcc923b8d5f22526e8ef3cd26be9700e02e66c5c8caac367/package',
  'git-worktrees': 'artifacts/plugin-baselines/git-worktrees/e40438678657d600d0f1829cae4bef8e8a54c27d002c97e04d9facb09a14e494/package',
  'gitlab-comments': 'artifacts/gitlab-isolated-followup-82a4d1f6/gitlab-comments',
  'application-launch': 'artifacts/launch-isolated-migration-82a4d1f6/application-launch',
  'service-management-launch': 'artifacts/launch-isolated-migration-82a4d1f6/service-management-launch',
  'session-manager': 'artifacts/session-manager-package/session-manager',
};
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
async function get(path) {
  const response = await fetch(base + path, { signal: AbortSignal.timeout(30000) });
  assert.equal(response.status, 200, path); assert(response.headers.get('content-type')?.startsWith('application/json'), 'HTML fallback: ' + path);
  return response.json();
}
async function files(root) {
  const result = [];
  async function visit(folder) { for (const entry of await readdir(folder, { withFileTypes: true })) {
    assert(!entry.isSymbolicLink(), 'Unexpected reparse/symlink in fixture baseline');
    const path = join(folder, entry.name); if (entry.isDirectory()) await visit(path); else { assert(entry.isFile()); result.push(path); }
  } }
  await visit(root); return result.sort();
}
async function snapshot() {
  const catalog = await get('/api/plugins'); assert.deepEqual(catalog.errors, []);
  assert.deepEqual(catalog.plugins.map(p => p.id).sort(), Object.keys(roots).sort());
  assert(catalog.plugins.every(p => p.runtimeMode === 'isolated-v1'));
  const managed = {}, markers = {}, projectPreferences = [];
  for (const [id, original] of Object.entries(roots)) {
    const source = resolve(original), installed = resolve('artifacts/todo-graph/plugins', id);
    for (const path of await files(source)) {
      const name = relative(source, path); const actual = hash(await readFile(join(installed, name)));
      assert.equal(actual, hash(await readFile(path)), 'Not exact verified package: ' + id + '/' + name); managed[id + '/' + name] = actual;
    }
    for (const name of ['.todograph-installation.json', 'disabled']) {
      try { markers[id + '/' + name] = hash(await readFile(join(installed, name))); }
      catch (error) { if (error.code !== 'ENOENT') throw error; markers[id + '/' + name] = null; }
    }
  }
  const projects = await get('/api/projects'); assert(Array.isArray(projects));
  for (const project of projects.sort((a, b) => a.id.localeCompare(b.id))) {
    assert(project.id); const settings = await get('/api/plugins/projects/' + project.id);
    assert.equal(settings.projectId, project.id); assert(Array.isArray(settings.plugins));
    projectPreferences.push({ projectId: project.id, plugins: settings.plugins.map(p => ({ id: p.id, configuredEnabled: p.configuredEnabled })).sort((a,b) => a.id.localeCompare(b.id)) });
  }
  const selected = await get('/api/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/application-launch-provider');
  return { catalog, managed, markers, projectPreferences, launchBinding: { pluginId: selected.pluginId, revision: selected.revision }, capturedAt: new Date().toISOString() };
}
let concurrent = null;
if (action === 'check-accounted') {
  assert(operationArg, 'An explicit completed concurrent operation journal is required. Never replace the before capture.');
  const journalPath = resolve(operationArg), journal = JSON.parse(await readFile(journalPath, 'utf8'));
  assert.equal(journal.operationId, '42334892-5073-4d27-a286-b8b669e51326');
  assert.equal(journal.id, 'git-changes'); assert.equal(journal.phase, 'Completed');
  assert.equal(journal.previousVersion, '1.0.2'); assert.equal(journal.version, '1.0.3');
  assert.equal(journal.catalog.toLowerCase(), resolve('artifacts/todo-graph/plugins').toLowerCase());
  const transaction = resolve(journalPath, '..');
  const previous = join(transaction, 'previous-package'), next = join(transaction, 'next-package');
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
  const oldInventory = {};
  for (const path of await files(previous)) oldInventory['git-changes/' + relative(previous, path)] = hash(await readFile(path));
  assert.deepEqual(oldInventory, Object.fromEntries(Object.entries(before.managed).filter(([name]) => name.startsWith('git-changes/'))), 'Concurrent journal original does not match the preserved pre-update capture.');
  const candidate = resolve('artifacts/remarks-ui/prepared/reply-after-correction-1.0.3-6cf21a/git-changes');
  assert.deepEqual((await files(next)).map(path => relative(next, path)), (await files(candidate)).map(path => relative(candidate, path)));
  for (const path of await files(next)) assert.equal(hash(await readFile(path)), hash(await readFile(join(candidate, relative(next, path)))), 'Concurrent next snapshot differs from its explicit prepared package.');
  roots['git-changes'] = next;
  concurrent = { operationId: journal.operationId, journal: journalPath, pluginId: journal.id, from: journal.previousVersion, to: journal.version, phase: journal.phase };
}
const current = await snapshot();
if (action === 'capture') {
  await mkdir(output); await writeFile(join(output, 'before.json'), JSON.stringify(current, null, 2));
  console.log('CAPTURE actual JSON preferences/binding and exact managed inventory/ownership/disabled for all eight installed packages: ' + output);
} else {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
  await writeFile(join(output, concurrent ? 'after-accounted.json' : 'after.json'), JSON.stringify(current, null, 2));
  if (concurrent) {
    const unrelated = map => Object.fromEntries(Object.entries(map).filter(([name]) => !name.startsWith('git-changes/')));
    assert.deepEqual(unrelated(current.managed), unrelated(before.managed), 'Other seven packages changed');
  } else assert.deepEqual(current.managed, before.managed, 'managed');
  for (const key of ['markers', 'projectPreferences', 'launchBinding']) assert.deepEqual(current[key], before[key], key);
  const host = await readFile('artifacts/todo-graph/TodoGraph.Plugins.Host.dll');
  assert(host.includes(Buffer.from('PluginBackendLifecycleRequired', 'utf16le')), 'Installed host lacks the backend-startup cutover diagnostic.');
  assert.equal((await get('/api/health')).status, 'ok');
  assert.deepEqual(current.catalog.plugins.map(p => ({ id:p.id, version:p.version, runtimeMode:p.runtimeMode, ownerProjectId:p.ownerProjectId })).sort((a,b)=>a.id.localeCompare(b.id)),
    before.catalog.plugins.map(p => ({ id:p.id, version:concurrent && p.id === 'git-changes' ? concurrent.to : p.version, runtimeMode:p.runtimeMode, ownerProjectId:p.ownerProjectId })).sort((a,b)=>a.id.localeCompare(b.id)));
  await writeFile(join(output, concurrent ? 'accounted-result.json' : 'result.json'), JSON.stringify({ passed:true, hostOnlyCutover:true, allEightExactPackagesPreserved:!concurrent,
    unchangedPackageCount:concurrent ? 7 : 8, accountedConcurrentUpdate:concurrent, originalStrictCheckPassed:!concurrent,
    projectPreferencesBeforeAfterVerified:true, ownershipDisabledBindingPreserved:true, runtimeDataByteEqualityClaimed:false, noStartStopOrModelWrites:true }, null, 2));
  console.log('PASS installed host cutover: ' + (concurrent ? 'seven unchanged packages + one exact Completed concurrent scoped update' : 'eight unchanged exact packages') + ', ownership/disabled, actual JSON preferences/binding preserved: ' + output);
}
