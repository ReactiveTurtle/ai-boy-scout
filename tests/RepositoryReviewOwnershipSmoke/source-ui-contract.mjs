import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { remarkSourceProjection } from '../../src/Plugins/UI/remark-source.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const { build } = await import(pathToFileURL(resolve('src/TodoGraph.WebApp/node_modules/esbuild/lib/main.js')));
const sourceText = await readFile('src/Plugins/GitChanges/Web/remarks-source.mjs', 'utf8');
assert(!sourceText.includes('TodoGraph.WebApp') && !sourceText.includes('@angular/'), 'The owner source does not import host Angular implementations');
const values = new Map(); globalThis.sessionStorage = { getItem: key => values.get(key) ?? null, setItem: (key, value) => values.set(key, value), removeItem: key => values.delete(key) };
const registry = new Map(); globalThis.customElements = { get: key => registry.get(key), define: (key, value) => registry.set(key, value) };
globalThis.document = { createElement: key => new (registry.get(key))() }; globalThis.confirm = () => true;
const bundle = await build({ entryPoints: ['src/Plugins/GitChanges/Web/remarks-source.mjs'], bundle: true, write: false, format: 'esm', platform: 'node',
  nodePaths: [resolve('src/TodoGraph.WebApp/node_modules')], plugins: [{ name: 'contract-dom-double', setup(builder) {
    builder.onResolve({ filter: /^lit$|\/UI\/sdk\.mjs$|\/UI\/markdown\.mjs$|\/UI\/ai-profile\.mjs$|\.scss$/ }, args => ({ path: args.path, namespace: 'double' }));
    builder.onLoad({ filter: /.*/, namespace: 'double' }, args => ({ contents: args.path === 'lit' ? `
      export class LitElement extends EventTarget { constructor(){ super(); this.isConnected=true; } static styles=[]; static properties={}; requestUpdate(){} connectedCallback(){} disconnectedCallback(){} remove(){this.isConnected=false;} }
      export const html=(strings,...values)=>({strings,values}), css=html, unsafeCSS=value=>value;`
      : args.path.endsWith('/sdk.mjs') ? `import {LitElement,html} from 'lit'; export {html}; export const nothing=null, remarkSourceChanged='pluginremarkschange'; export const icon=name=>html\`<span>\${name}</span>\`;
        export class PluginWidget extends LitElement { constructor(){super();this.context={};this.busy=false;} static properties={}; static styles=[];
          get projectId(){return this.context.projectId??'';} get directory(){return this.context.directory??'';}
          url(path){return '/api/plugins/git-changes/projects/'+encodeURIComponent(this.projectId)+'/'+path;}
          request(path,init={}){return globalThis.ownerRequest(path,init);} }`
      : args.path.endsWith('/markdown.mjs') ? 'export const markdown = value => value;'
      : args.path.endsWith('.scss') ? 'export default "";' : '', loader: 'js' }));
  } }] });
const { LocalRemarksSource } = await import('data:text/javascript;base64,' + Buffer.from(bundle.outputFiles[0].text).toString('base64'));
assert.equal(registry.get('tg-local-remarks-source'), LocalRemarksSource);
const scope = { projectId: '11111111-1111-1111-1111-111111111111', directory: 'C:/fixture/work', epoch: 4 };
const id = '22222222-2222-2222-2222-222222222222', requestId = '33333333-3333-3333-3333-333333333333';
const comment = { id, createdAt: '2026-11-25T12:00:00Z', text: '<img onerror=attack()>\nПолный текст человека', resolved: false, revision: 6,
  target: { path: 'example.ts', oldPath: null, comparison: 'Unstaged', line: { side: 'New', number: 17, endNumber: 18, text: 'const first = 1;\nconst second = 2;' } },
  latestReply: { sequence: 7, status: 'Answered', reply: 'Предложение, не исполнение', chatId: '44444444-4444-4444-4444-444444444444' } };
const page = { items: [comment], nextBefore: null, totalCount: 1, openCount: 1, activeJob: null, latestJob: null };
let fail = false; const calls = [];
globalThis.ownerRequest = async (path, init) => {
  calls.push({ path, init }); if (fail) throw new Error('Fixture read failure');
  if (init.method === 'POST') { const request = JSON.parse(init.body); return { requestId: request.requestId, jobId: 'job', commentIds: [id] }; }
  if (path.includes('/discussion?')) return { items: [], runId: null };
  if (path.includes('/review/comments?')) return structuredClone(page);
  return { comment: structuredClone(comment), patch: null };
};
const until = async predicate => { for (let n = 0; n < 100; n++) { if (predicate()) return; await new Promise(resolve => setImmediate(resolve)); } throw new Error('Contract double did not settle'); };
const source = new LocalRemarksSource(); source.context = scope; source.updated(new Map([['context', null]])); await until(() => source.loaded && !source.loading);
const projection = source.readRemarks();
assert.deepEqual(projection.presentation, { kind: 'local', label: 'Локальное', icon: 'sticky_note_2', tone: 'blue' });
assert.deepEqual(remarkSourceProjection(projection, scope).presentation, projection.presentation, 'The public protocol preserves declarative local-source presentation for the generic consumer filter');
assert.deepEqual(projection.scope, scope); assert.equal(projection.items[0].text, comment.text); assert.equal(projection.items[0].createdAt, comment.createdAt);
assert.equal(projection.items[0].code.text, comment.target.line.text); assert.equal(projection.items[0].code.firstLine, 17); assert.equal(projection.items[0].closedLocally, false);
assert(!calls.some(call => call.init.method === 'POST'), 'Source activation is read-only: no AI, accept, resolve or action replay');
assert.throws(() => source.createRemarkCardPanel('foreign', 'answer'));
const oldKey = `todograph:comment-discussion:v1:${scope.projectId}:${scope.directory}:${id}`;
const pending = { kind: 'action', request: { requestId, action: 'Reply', expectedRevision: 6, replySequence: 7, text: 'Исходный вопрос', model: 'original/model', variant: 'original-variant', expectedRunId: null } };
values.set(oldKey + ':draft', 'Несохранённый следующий вопрос'); values.set(oldKey + ':pending', JSON.stringify(pending));
const answer = source.createRemarkCardPanel(id, 'answer'), actions = source.createRemarkCardPanel(id, 'actions');
assert.notEqual(answer, actions); assert.equal(answer.kind, 'answer'); assert.equal(actions.kind, 'actions');
const controller = source.controllers.get(id); await until(() => controller.loaded && !controller.loading);
assert.equal(controller.text, 'Несохранённый следующий вопрос'); assert.deepEqual(controller.pending, pending);
assert.equal(calls.filter(call => call.init.method === 'POST').length, 0, 'Mount/history restore never submits the old pending request');
assert.equal(controller.can('Accept'), false, 'Unconfirmed original action fences a fresh acceptance');
source.profile = { model: 'new/model', variant: 'new', ready: true };
await controller.send(controller.pending);
const sent = calls.find(call => call.init.method === 'POST'); assert(sent);
assert.deepEqual(JSON.parse(sent.init.body), pending.request, 'Explicit replay preserves historical RequestId/model/variant/revision/reply address, not the current selection');
assert.equal(controller.text, 'Несохранённый следующий вопрос', 'A later draft is not cleared by acknowledgement of an earlier request');
assert.equal(values.get(oldKey + ':pending'), undefined);
const successfulTime = source.updatedAt, successfulRows = structuredClone(source.readRemarks().items);
fail = true; await source.refreshRemarks();
assert.equal(source.updatedAt, successfulTime); assert.deepEqual(source.readRemarks().items, successfulRows); assert.match(source.readRemarks().error, /Fixture read failure/);
assert.equal(source.blocked, true, 'Failed refresh retains evidence/time but fences stale mutations');
fail = false;
let release; const gate = new Promise(resolve => release = resolve);
globalThis.ownerRequest = async (path, init) => { if (path.includes(scope.projectId) && path.includes('/review/comments?')) { await gate; return page; } return { ...page, items: [], totalCount: 0, openCount: 0 }; };
const late = source.refreshRemarks();
source.context = { ...scope, projectId: '55555555-5555-5555-5555-555555555555', epoch: 5 }; source.updated(new Map([['context', scope]]));
await until(() => source.loaded && !source.loading); release(); await late;
assert.equal(source.readRemarks().scope.projectId, source.context.projectId); assert.deepEqual(source.readRemarks().items, [], 'Late old-scope answer cannot populate another project');
assert.equal(controller.disposed, true); assert.equal(values.get(oldKey + ':draft'), 'Несохранённый следующий вопрос');
console.log('PASS local source protocol/exact quote and dates/read-only mount/historical intent and draft recovery/stale refresh and scope guards. DOM double, not Chrome/isolated-host proof.');
