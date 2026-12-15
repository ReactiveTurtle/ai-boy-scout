import assert from 'node:assert/strict';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const { build } = await import(pathToFileURL(resolve('src/TodoGraph.WebApp/node_modules/esbuild/lib/main.js')));
const bundle = await build({ stdin: { contents: `import '@angular/compiler'; export { signal } from '@angular/core'; export { WorkshopViewModel } from './src/app/pages/workshop-page/entities/workshop.view-model';`, resolveDir: resolve('src/TodoGraph.WebApp') }, bundle: true, write: false, format: 'esm', platform: 'node' });
const { WorkshopViewModel, signal } = await import('data:text/javascript;base64,' + Buffer.from(bundle.outputFiles[0].text).toString('base64'));
const storage = new Map(), blobs = new Map();
globalThis.sessionStorage = { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value), removeItem: key => storage.delete(key) };
const chat = { id: 'chat', projectId: 'project', title: 'Image fixture', status: null };
let failStore = false, failResponse = true, writes = 0, accepted = null;
const drafts = { async read(key) { return blobs.get(key) ?? []; }, async write(key, files) { if (failStore) throw new Error('Owned IndexedDB failure'); blobs.set(key, [...files]); } };
const attention = { items: signal([]), loading: signal(false), confirmed: signal(true), error: signal(''), lastUpdatedAt: signal(null), async refresh() {} };
const service = { async request(path, body) {
  if (body) {
    writes++; assert(body instanceof FormData); const input = JSON.parse(body.get('payload'));
    assert.equal(body.getAll('images').length, 1); assert.equal(await body.get('images').text(), 'owned-bytes');
    accepted ??= { chat, sendingUnconfirmed: false, turns: [{ input: { ...input, images: [{ name: 'owned.png' }] }, rejection: null, execution: { id: 7, status: 'Completed' } }] };
    assert.equal(input.requestId, accepted.turns[0].input.requestId, 'Reconciliation keeps original request');
    if (failResponse) throw new TypeError('Lost accepted reply');
    return structuredClone(accepted);
  }
  if (path === '/api/workshop/chats') return { owners: [{ id: 'project', projectId: 'project' }], items: [chat] };
  if (path === '/api/opencode/models') return [{ id: 'fixture/model', variants: [] }];
  return structuredClone(accepted ?? { chat, sendingUnconfirmed: false, turns: [] });
} };
let vm = new WorkshopViewModel(service, attention, drafts);
try {
  await vm.ready; await vm.selectChat(chat); vm.profile('fixture/model');
  const file = new File(['owned-bytes'], 'owned.png', { type: 'image/png' });
  await vm.images([file]); assert(vm.canSend(), 'Image-only submission is available');
  failStore = true; await vm.send(); assert.equal(writes, 0, 'No HTTP before durable pending snapshot'); assert.equal(vm.files().length, 1);
  failStore = false; vm.draft('Exact original text'); await vm.send();
  assert.equal(writes, 1); assert(vm.uncertainDelivery()); assert.equal(vm.files().length, 1);
  vm.dispose(); vm = new WorkshopViewModel(service, attention, drafts);
  await vm.ready; vm.profile('fixture/model');
  assert.equal(vm.files()[0].name, 'owned.png', 'Reopened VM restores exact pending Blob snapshot');
  failResponse = false; failStore = true; await vm.replay();
  assert(vm.state().pending, 'Accepted server result does not release replay fence before local draft cleanup');
  failStore = false; vm.draft('Exact original text'); await vm.replay();
  assert.equal(vm.state().pending, null); assert.equal(vm.files().length, 0);
  assert.equal(vm.state().draft, 'Exact original text', 'Reconciliation preserves the current text draft, even when it equals the sent text');
  assert.equal(blobs.get('todograph:plugin-workshop:v1:project:images:' + storage.get('todograph:workshop:image-tab') + ':chat').length, 0);
  assert.equal(blobs.get('todograph:plugin-workshop:v1:project:request-images:' + accepted.turns[0].input.requestId).length, 0);
  console.log('PASS image draft state: no HTTP before durable snapshot, image-only, accepted-reply loss, exact Blob recovery, cleanup failure retains replay fence, confirmed cleanup removes sent draft/snapshot.');
} finally { vm.dispose(); }
