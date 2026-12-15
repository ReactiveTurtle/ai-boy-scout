import assert from 'node:assert/strict';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const { build } = await import(pathToFileURL(resolve('src/TodoGraph.WebApp/node_modules/esbuild/lib/main.js')));
const bundle = await build({ stdin: { contents: `import '@angular/compiler'; export { signal } from '@angular/core'; export { WorkshopViewModel } from './src/app/pages/workshop-page/entities/workshop.view-model';`, resolveDir: resolve('src/TodoGraph.WebApp') }, bundle: true, write: false, format: 'esm', platform: 'node' });
const { WorkshopViewModel, signal } = await import('data:text/javascript;base64,' + Buffer.from(bundle.outputFiles[0].text).toString('base64'));
const storage = new Map();
globalThis.sessionStorage = { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value), removeItem: key => storage.delete(key) };
const chat = { id: 'chat', projectId: 'project', title: 'Restore fixture', status: null };
const file = new File(['preserved-bytes'], 'preserved.png', { type: 'image/png' });
let failure = new DOMException('Owned IndexedDB read denied', 'SecurityError'), reads = 0, writes = 0, posts = 0;
const drafts = { async read() { reads++; if (failure) throw failure; return [file]; }, async write() { writes++; } };
const attention = { items: signal([]), loading: signal(false), confirmed: signal(true), error: signal(''), lastUpdatedAt: signal(null), async refresh() {} };
const service = { async request(path, body) {
  if (body) { posts++; throw new Error('No HTTP writes in restore test'); }
  if (path === '/api/workshop/chats') return { owners: [{ id: 'project', projectId: 'project' }], items: [chat] };
  if (path === '/api/opencode/models') return [{ id: 'fixture/model', variants: [] }];
  return { chat, sendingUnconfirmed: false, turns: [] };
} };
let vm = new WorkshopViewModel(service, attention, drafts);
try {
  await vm.ready; await vm.selectChat(chat); vm.profile('fixture/model'); vm.draft('Preserved text');
  assert.match(vm.imageError(), /SecurityError: Owned IndexedDB read denied/);
  assert.equal(vm.imageBusy(), false); assert.equal(vm.canSend(), false);
  assert.equal(vm.state().draft, 'Preserved text'); assert.equal(writes, 0); await vm.send(); assert.equal(posts, 0);
  failure = null; await vm.loadImages(); assert.equal(vm.imageError(), ''); assert(vm.canSend()); assert.equal(vm.files()[0], file);
  assert.equal(writes, 0, 'Retry only reads; it never clears a draft');
  vm.dispose();
  const pending = { kind: 'send', selected: 'chat', imageCount: 1, path: '/api/workshop/projects/project/chats/chat/messages', body: { requestId: '99f5ec35-943d-4c65-99b0-6c741b13e2d5', text: 'Original request' } };
  storage.set('todograph:plugin-workshop:v1:project:pending', JSON.stringify(pending));
  failure = new DOMException('Owned database version mismatch', 'VersionError');
  vm = new WorkshopViewModel(service, attention, drafts); await vm.ready;
  assert.match(vm.imageError(), /VersionError: Owned database version mismatch/);
  assert.deepEqual(vm.state().pending, pending); assert(vm.uncertainDelivery()); assert.equal(vm.canSend(), false);
  assert.equal(storage.get('todograph:plugin-workshop:v1:project:pending'), JSON.stringify(pending));
  failure = null; await vm.loadImages(); assert.equal(vm.imageError(), ''); assert.equal(vm.files()[0], file);
  assert.deepEqual(vm.state().pending, pending); assert.equal(vm.canSend(), false, 'Loaded blobs do not release original request fence');
  assert.equal(posts, 0); assert.equal(writes, 0); assert(reads >= 4);
  console.log('PASS restore diagnostics: native error name/message, read-only retry, preserved text/bytes, no HTTP writes, original pending identity/fence retained.');
} finally { vm.dispose(); }
