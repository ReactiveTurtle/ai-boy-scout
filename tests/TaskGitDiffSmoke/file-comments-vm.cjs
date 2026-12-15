const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
(async () => {
  const root = path.resolve(__dirname, '../../src/TodoGraph.WebApp');
  const bundle = await build({ absWorkingDir: root, bundle: true, write: false, format: 'cjs', platform: 'node',
    stdin: { resolveDir: root, contents: `import '@angular/compiler';
      export { TaskFileCommentsViewModel } from './src/app/pages/task-progress-page/entities/task-file-comments.view-model';
      export { HttpErrorResponse } from '@angular/common/http'; export { signal } from '@angular/core';` } });
  const loaded = { exports: {} }; new Function('module', 'exports', 'require', bundle.outputFiles[0].text)(loaded, loaded.exports, require);
  const { TaskFileCommentsViewModel: VM, HttpErrorResponse, signal } = loaded.exports;
  const version = char => ({ id: 'v1:' + char.repeat(64), kind: 'ContentFingerprint' });
  const file = { id: 'tracked:file.txt', path: 'file.txt', oldPath: null, status: 'Modified', source: 'Tracked', kind: 'Text', message: null, patch: 'patch', version: version('A') };
  const runId = '00000000-0000-0000-0000-000000000001';
  const create = () => {
    const storage = new Map(); let quota = false, fail = null, adds = [], lists = [], records = new Map(), phase = 0;
    global.sessionStorage = { getItem: key => storage.get(key) ?? null, setItem: (key, value) => { if (quota) throw new Error('Fixture quota'); storage.set(key, value); }, removeItem: key => storage.delete(key) };
    const context = signal({ runId, archived: false, ready: true, files: [{ ...file }] });
    const target = request => ({ runId: request.expectedRunId, observedAt: '2026-11-19T10:00:00Z', baseRef: 'origin/base', baseCommit: 'a'.repeat(40),
      snapshotVersion: version('A'), fileId: request.fileId, path: file.path, oldPath: null, status: 'Modified', source: 'Tracked',
      fileKind: 'Text', limitation: null, fileVersion: request.expectedVersion,
      ...(request.line ? { line: { ...request.line, text: 'server-read original line' } } : {}) });
    const item = id => ({ id: String(id), text: 'note ' + id, createdAt: '2026-11-19T10:00:00Z', target: target({ expectedRunId: runId, fileId: file.id, expectedVersion: file.version }) });
    const api = {
      list: async (project, task, before) => { lists.push(before); return phase === 0 ? { items: [], nextBefore: null }
        : before === null ? { items: Array.from({ length: 50 }, (_, i) => item(100 - i)), nextBefore: 51 } : { items: [item(50)], nextBefore: null }; },
      detail: async (project, task, id) => ({ ...item(id), patch: 'original patch' }),
      add: async (project, task, request) => {
        adds.push(structuredClone(request));
        if (fail !== null) throw new HttpErrorResponse({ status: fail, error: { error: 'Fixture rejection' } });
        if (!records.has(request.requestId)) records.set(request.requestId, { id: request.requestId, text: request.text, createdAt: '2026-11-19T10:00:00Z', target: target(request), patch: 'original patch' });
        return records.get(request.requestId);
      },
    };
    let invalidations = 0;
    const make = () => new VM(api, 'project', 'task', () => context(), () => { invalidations++; context.update(value => ({ ...value, ready: false })); });
    return { make, api, context, storage, adds, lists, item, fail: value => fail = value, quota: value => quota = value, phase: value => phase = value,
      invalidations: () => invalidations };
  };
  for (const status of [0, 408, 429, 500, 503]) {
    const f = create(), vm = f.make();
    vm.begin(file); vm.edit(' original text '); f.fail(status); await vm.save();
    assert.equal(vm.uncertain(), true, String(status)); assert.equal(vm.draft().frozen, true); assert.equal(vm.canStart(), false);
    assert.equal(vm.needsAttention(), true, 'Unknown outcome must be visible outside the Diff panel');
    const payload = f.adds[0]; vm.edit('forbidden edit'); assert.equal(vm.draft().text, ' original text ');
    assert.equal(f.storage.size, 1);
    vm.dispose(); const restored = f.make();
    assert.equal(restored.draft().text, 'original text'); assert.equal(f.adds.length, 1, 'Restore is not an automatic POST');
    f.fail(null); await restored.save();
    assert.deepEqual(f.adds[1], payload); assert.equal(f.storage.size, 0); assert.equal(restored.draft(), null);
    assert.equal(restored.needsAttention(), false);
  }
  {
    const f = create(), vm = f.make();
    vm.begin(file); vm.edit('Unknown send cannot be discarded by a rejected recovery lookup'); f.fail(0); await vm.save();
    const original = f.adds[0];
    for (const status of [400, 403, 404]) {
      f.fail(status); await vm.save(); assert.equal(vm.uncertain(), true, 'Recovery rejected before receipt lookup: ' + status);
      assert.deepEqual(f.adds.at(-1), original); assert.equal(f.storage.size, 1); assert.equal(vm.draft().frozen, true);
    }
    f.fail(null); await vm.save(); assert.deepEqual(f.adds.at(-1), original); assert.equal(f.storage.size, 0);
  }
  {
    const f = create(), vm = f.make();
    vm.begin(file); vm.edit('Retain this draft'); f.fail(409); await vm.save();
    assert.equal(vm.uncertain(), false); assert.equal(f.invalidations(), 1); assert.equal(vm.draft().canSave, false);
    const next = { ...file, version: version('B') };
    f.context.set({ runId: 'replacement', archived: false, ready: true, files: [next] });
    assert.equal(vm.draft().canSave, false, 'Refresh alone cannot retarget a draft');
    vm.rebind(); assert.equal(vm.draft().text, 'Retain this draft'); f.fail(null); await vm.save();
    assert.notEqual(f.adds[1].requestId, f.adds[0].requestId); assert.deepEqual(f.adds[1].expectedVersion, next.version); assert.equal(f.adds[1].expectedRunId, 'replacement');
  }
  {
    const f = create(), vm = f.make();
    vm.begin(file); vm.edit('No request until storage works'); f.quota(true); await vm.save();
    assert.equal(f.adds.length, 0); assert.equal(vm.draft().frozen, false); assert.match(vm.error(), /Запрос не отправлен/);
    f.quota(false); vm.cancel(); assert.equal(vm.draft(), null);
    f.storage.set('todograph:file-comment-pending:v1:project:task', '{invalid'); const corrupt = f.make();
    assert.equal(corrupt.recoveryBlocked(), true); assert.equal(corrupt.canStart(), false);
    corrupt.begin(file); assert.equal(corrupt.draft(), null); corrupt.acknowledgeRecovery(); assert.equal(f.storage.size, 0); assert.equal(f.adds.length, 0);
  }
  {
    const f = create(), vm = f.make(); await vm.refreshHistory(); assert.equal(vm.hasMore(), false);
    f.phase(1); await vm.refreshHistory();
    assert.equal(vm.items().length, 50); assert.equal(vm.hasMore(), true, 'Refresh after an empty history must keep a newly returned cursor');
    await vm.more(); assert.equal(vm.items().length, 51); assert.equal(vm.hasMore(), false);
    await vm.refreshHistory(); assert.equal(vm.items().length, 51); assert.equal(new Set(vm.items().map(item => item.id)).size, 51);
    vm.showHistory('not-this-file.txt'); assert.equal(vm.items().length, 0); assert.equal(vm.forFile(file.path).length, 51, 'Under-file notes do not inherit the global history filter');
    vm.begin(file); assert.equal(vm.editorPath(), file.path);
    const sequence = vm.focusRequest(); assert.equal(vm.consumeEditorFocus(sequence), true); assert.equal(vm.consumeEditorFocus(sequence), false, 'Remount does not replay a consumed focus');
    vm.edit('Retained beneath the file'); vm.showHistory(); assert.equal(vm.draft().text, 'Retained beneath the file');
  }
  {
    const f = create(), vm = f.make();
    const weak = { ...file, kind: 'Unavailable', version: { ...version('C'), kind: 'MetadataOnly' }, message: 'Unread content' };
    f.context.update(value => ({ ...value, files: [weak] })); vm.begin(weak); vm.edit('Metadata note'); await vm.save();
    assert.equal(vm.items()[0].versionLabel, 'Содержимое не подтверждено');
    f.context.update(value => ({ ...value, ready: false })); assert.equal(vm.items()[0].versionLabel, 'Актуальность не проверена');
  }
  {
    const f = create(), vm = f.make();
    vm.begin(file, { side: 'Old', number: 1, text: 'preview is not authoritative' }); vm.edit('Inline exact replay'); f.fail(0); await vm.save();
    const original = f.adds[0]; assert.deepEqual(original.line, { side: 'Old', number: 1 }); assert.equal('text' in original.line, false);
    const restored = f.make(); assert.equal(restored.draft().lineLabel, 'Было · строка 1');
    f.fail(null); await restored.save(); assert.deepEqual(f.adds[1], original); assert.equal(restored.items()[0].lineText, 'server-read original line');
    assert.equal(restored.items()[0].lineLabel, 'Было · строка 1');
  }
  {
    const f = create(), vm = f.make(); vm.begin(file, { side: 'New', number: 1, text: 'old edition' }); vm.edit('Preserve inline text'); f.fail(409); await vm.save();
    const original = f.adds[0], next = { ...file, version: version('B') }; f.context.update(value => ({ ...value, ready: true, files: [next] }));
    assert.equal(vm.draft().canSave, false); assert.equal(vm.draft().canRebind, false); vm.rebind(); assert.equal(vm.draft().line.number, 1);
    vm.begin(next, { side: 'New', number: 2, text: 'explicitly selected replacement' });
    assert.equal(vm.draft().text, 'Preserve inline text'); assert.equal(vm.draft().line.number, 2); assert.equal(vm.draft().canSave, true);
    f.fail(null); await vm.save(); assert.notEqual(f.adds[1].requestId, original.requestId); assert.equal(f.adds[1].line.number, 2);
    assert.deepEqual(f.adds[1].expectedVersion, next.version);
  }
  console.log('PASS file-comment VM: exact pending payload survives unknown 0/408/429/5xx and restore; no autosend/edit/new ID; explicit stale rebind, quota/corruption fail-closed, new cursor after empty history and honest metadata-only state. These component tests do not replace real Chrome/Git/API E2E.');
})().catch(error => { console.error(error); process.exitCode = 1; });
