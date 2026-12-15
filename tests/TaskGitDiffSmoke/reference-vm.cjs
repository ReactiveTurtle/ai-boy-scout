const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const root = path.resolve('src/TodoGraph.WebApp');
  const result = await build({ absWorkingDir: root, bundle: true, write: false, format: 'cjs', platform: 'node',
    stdin: { resolveDir: root, contents: `import '@angular/compiler'; export { TaskDiffViewModel } from './src/app/pages/task-progress-page/entities/task-diff.view-model';` } });
  const module = { exports: {} }; new Function('module', 'exports', 'require', result.outputFiles[0].text)(module, module.exports, require);
  global.window = { matchMedia: () => ({ matches: true }) };
  global.localStorage = global.sessionStorage = { getItem: () => null, setItem: () => {}, removeItem: () => {} };
  const file = { id: 'a', path: 'src/a.ts', oldPath: null, status: 'Modified', source: 'Tracked', kind: 'Text', message: null, version: { id: 'v1:' + 'A'.repeat(64), kind: 'ContentFingerprint' },
    patch: 'diff --git a/src/a.ts b/src/a.ts\n--- a/src/a.ts\n+++ b/src/a.ts\n@@ -1 +1,2 @@\n-old\n+new\n+next\n' };
  let files = [file, { ...file, id: 'b', path: 'src/b.ts', patch: null, kind: 'Unavailable', message: 'Fixture limit' }];
  const vm = new module.exports.TaskDiffViewModel({ readDiff: async () => ({ state: 'Ready', files, baseRef: 'origin/base', baseCommit: 'a'.repeat(40), capturedAt: new Date().toISOString() }) },
    'project', 'task', () => {}, { list: async () => ({ items: [], nextBefore: null }), add: async (_project, _task, request) => ({
      id: request.requestId, text: request.text, createdAt: new Date().toISOString(), patch: file.patch,
      target: { runId: null, observedAt: new Date().toISOString(), baseRef: 'origin/base', baseCommit: 'a'.repeat(40), snapshotVersion: file.version,
        fileId: file.id, path: file.path, oldPath: null, status: file.status, source: file.source, fileKind: file.kind, limitation: null, fileVersion: file.version } }) });
  vm.setContext('fixture', 'base', null, false); await vm.refresh();
  assert.deepEqual(vm.totals(), { added: 2, deleted: 1, limited: true });
  assert.equal(vm.fileNodes()[0].file, null, 'Tree groups paths');
  vm.fileView.set('list'); assert.equal(vm.fileNodes().length, 2); assert(vm.fileNodes().every(node => node.file));
  vm.setFilter('a.ts'); assert.equal(vm.fileNodes().length, 1); assert.equal(vm.totals().added, 2, 'Overview is snapshot-wide, not the current page or filter');
  vm.showComments(); assert.equal(vm.activeView(), 'comments'); assert.equal(vm.comments.historyOpen(), true);
  vm.showChanges(); assert.equal(vm.activeView(), 'changes'); assert.equal(vm.filter(), 'a.ts');
  files = [{ ...file, patch: file.patch.replace('+next\n', '').replace('+1,2', '+1') }]; await vm.refresh();
  assert.deepEqual(vm.totals(), { added: 1, deleted: 1, limited: false });
  vm.setFilter('not-in-this-batch'); vm.comments.begin(file); vm.comments.edit('Recovered saved note'); await vm.comments.save();
  assert(vm.comments.savedFocusRequest() > 0); vm.revealSavedComment();
  assert.equal(vm.activeView(), 'changes'); assert.equal(vm.cards()[0].file.path, file.path, 'Confirmed recovery reveals the saved note file even outside the old filter/batch');
  files = []; await vm.refresh(); vm.revealSavedComment();
  assert.equal(vm.activeView(), 'comments'); assert.equal(vm.comments.filter(), file.path, 'When the file leaves Diff, the immutable saved note remains reachable in history');
  vm.dispose();
  console.log('PASS reference Diff VM: parsed snapshot-wide counts, explicit limitations, tree/list/filter, view switch preserving state, refreshed counts.');
})().catch(error => { console.error(error); process.exitCode = 1; });
