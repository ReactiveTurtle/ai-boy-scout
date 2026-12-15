import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
const require = createRequire(import.meta.url);
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const built = await build({ entryPoints: ['src/Plugins/GitWorktrees/Web/main.mjs'], bundle: true, write: false, format: 'cjs', platform: 'node', plugins: [{ name: 'removal-presentation-fixture', setup(builder) {
  builder.onResolve({ filter: /(?:sdk\.mjs|removal-queue\.mjs|create-worktree\.mjs|settings\.mjs|contribution-slot\.mjs|background-watches\.mjs|\.scss$|^lit(?:\/|$))/ }, args => ({ path: args.path.endsWith('sdk.mjs') ? 'sdk.mjs' : args.path, namespace: 'fixture' }));
  builder.onLoad({ filter: /.*/, namespace: 'fixture' }, args => ({ contents:
     args.path === 'sdk.mjs' ? `export class PluginWidget extends EventTarget {static properties={};static styles='';constructor(){super();this.context={};this.notice='';this.error='';this.busy=false;this.pending=null;}get projectId(){return this.context.projectId??'';}updated(){}requestUpdate(){}} export const html=(p,...v)=>p.reduce((s,t,i)=>s+t+(v[i]??''),'');export const nothing='';export const icon=()=>'';export const registerTooltip=()=>{};`
    : args.path.endsWith('removal-queue.mjs') ? `import {PluginWidget} from './sdk.mjs';export class RemovalQueueWidget extends PluginWidget {sameDirectory(a,b){return a===b;}}export const refreshQueue=async()=>{};export const observeQueue=()=>()=>{};`
    : args.path.endsWith('create-worktree.mjs') ? `export class CreateWorktree {}`
    : args.path.endsWith('.scss') ? `export default '';`
    : args.path === 'lit' ? `export const css=()=>'';export const unsafeCSS=x=>x;`
    : args.path.includes('repeat.js') ? `export const repeat=()=>'';` : '' }));
} }] });
const definitions = new Map();
new Function('customElements', built.outputFiles[0].text)({ define: (name, value) => definitions.set(name, value) });
const Remove = definitions.get('tg-worktree-remove'), Catalog = definitions.get('tg-worktree-catalog');
assert(Remove && Catalog);
const remove = new Remove(), catalog = new Catalog(), path = 'D:/repo/worktree';
remove.context = { projectId: 'project', tree: { path, branch: 'feature/example', head: 'a'.repeat(40), available: true, exists: true } };
catalog.context = { projectId: 'project', repositoryPath: 'D:/repo' };
let last;
remove.addEventListener('pluginactivity', event => {
  if (event.detail.action !== 'remove-worktree') return;
  last = event.detail;
  catalog.observeActivity({ detail: event.detail, composedPath: () => [{ dataset: { tree: path } }] });
});
function update(key) { remove.updated(new Map([[key, null]])); }
function expectSpace(value) { assert.equal(last.needsRowSpace, value); assert.equal(catalog.removalDetails.has(path), value); }
remove.queueItems = []; update('queueItems'); expectSpace(false);
const idleSet = catalog.removalDetails;
update('queueItems'); assert.equal(catalog.removalDetails, idleSet, 'Unchanged poll must not churn the presentation state');
for (const state of ['Waiting', 'Running', 'AwaitingDecision', 'AwaitingDelivery', 'Unknown', 'Deferred']) {
  remove.queueItems = [{ directory: path, state }]; update('queueItems'); expectSpace(true);
}
remove.queueItems = []; update('queueItems'); expectSpace(false);
for (const [key, value] of [['pending', { path: 'removal-queue' }], ['error', 'Сохранённая ошибка'], ['notice', 'Действие завершено']]) {
  remove[key] = value; update(key); expectSpace(true);
  remove[key] = key === 'pending' ? null : ''; update(key); expectSpace(false);
}
remove.busy = true; update('busy'); assert(catalog.removing.has(path));
remove.busy = false; update('busy'); assert(!catalog.removing.has(path));
remove.error = 'Сохранённая ошибка'; update('error');
const tree = { path, branchLabel: 'feature/example', branch: 'feature/example', badges: [], available: true, exists: true };
catalog.inventory = { canOpenFolder: false, worktrees: [tree] };
const rendered = catalog.renderRow(tree);
assert(rendered.includes('has-action-details'), 'Error/receipt/notice must retain the full-width row even without a queued job');
assert(rendered.includes('class="row-summary"><h3') && rendered.includes('class="row-tags"'), 'The unchanged heading and metadata must share their summary group');
catalog.willUpdate(new Map([['context', { projectId: 'previous', repositoryPath: 'D:/other' }]]));
assert.equal(catalog.removalDetails.size, 0, 'Presentation from a previous project must not leak');
console.log('PASS actual removal/catalog presentation methods: idle, all queued/decision states, pending/error/notice, busy, stable polls and navigation reset. NOT browser/visual proof.');
