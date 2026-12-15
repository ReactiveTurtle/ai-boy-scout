import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
const require = createRequire(import.meta.url);
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
// Test actual catalog methods without claiming DOM/browser/visual proof.
const result = await build({ entryPoints: [process.env.WORKTREE_SIZE_UI_ENTRY ?? 'src/Plugins/GitWorktrees/Web/catalog.mjs'], bundle: true, write: false, format: 'cjs', platform: 'node',
  plugins: [{ name: 'catalog-method-fixture', setup(builder) {
    builder.onResolve({ filter: /(?:sdk\.mjs|contribution-slot\.mjs|background-watches\.mjs|removal-queue\.mjs|\.scss$|^lit(?:\/|$))/ }, args => ({ path: args.path, namespace: 'fixture' }));
    builder.onLoad({ filter: /.*/, namespace: 'fixture' }, args => ({ contents:
      args.path.endsWith('sdk.mjs') ? `export class PluginWidget {static properties={};static styles='';constructor(){this.context={};this.notice='';this.error='';}get projectId(){return this.context.projectId??'';}requestUpdate(){}} export const html=(parts,...values)=>parts.reduce((s,p,i)=>s+p+(values[i]??''),'');export const nothing='';export const icon=()=>'';`
      : args.path.endsWith('removal-queue.mjs') ? `export const observeQueue=()=>()=>{};export const refreshQueue=async()=>{};`
      : args.path.endsWith('.scss') ? `export default '';`
      : args.path === 'lit' ? `export const css=()=>'';export const unsafeCSS=x=>x;`
      : args.path.includes('repeat.js') ? `export const repeat=()=>'';` : '' }));
  } }] });
let Catalog;
new Function('customElements', result.outputFiles[0].text)({ define: (_, value) => { Catalog = value; } });
assert(Catalog);
const stored = new Map();
globalThis.localStorage = { getItem: key => stored.get(key) ?? null, setItem: (key, value) => stored.set(key, value) };
function instance(project = 'project-a', root = 'D:/repo') {
  const widget = new Catalog(); widget.isConnected = true; widget.context = { projectId: project, repositoryPath: root }; widget.address = project;
  widget.sizeAddress = project + '\n' + root; return widget;
}
const snapshot = (root, bytes, observedAt = '2026-12-07T10:00:00Z') => ({ loaded: true, error: null, storageError: null,
  snapshot: { repositoryPath: root, worktrees: [{ path: root, bytes, observedAt, error: null, skippedLinks: 0 }] } });
const widget = instance();
widget.toggleInformation('D:/repo'); assert(widget.expandedRows.has('D:/repo'));
widget.toggleInformation('D:/repo'); assert(!widget.expandedRows.has('D:/repo'));
widget.toggleInformation('D:/repo');
let finish, calls = [];
widget.request = async path => { calls.push(path); if (path === 'sizes/refresh') return new Promise(resolve => finish = resolve);
  return { loaded: true, snapshot: { repositoryPath: 'D:/repo', worktrees: [] }, observedAt: '2026-12-07T10:01:00Z' }; };
widget.select({ search: 'не терять ввод' });
const measuring = widget.loadSizes(true); await widget.loadSizes(true);
assert.deepEqual(calls, ['sizes/refresh'], 'Duplicate refresh must be guarded');
await widget.load();
assert(widget.loaded && widget.inventory, 'Catalog must become ready before sizes');
assert(widget.expandedRows.has('D:/repo'), 'Background reads must not collapse information');
assert.equal(widget.sizes, undefined); assert.equal(widget.selected.search, 'не терять ввод');
finish(snapshot('D:/repo', 1024)); await measuring;
assert.equal(widget.sizes.worktrees[0].bytes, 1024); assert.equal(widget.sizeRefreshPending, false);
const good = widget.sizes;
widget.request = async () => { throw new Error('fixture offline'); }; await widget.loadSizes();
assert.equal(widget.sizes, good); assert.equal(widget.sizes.worktrees[0].observedAt, '2026-12-07T10:00:00Z');
assert.equal(widget.sizeError, 'fixture offline'); assert.equal(widget.selected.search, 'не терять ввод');
widget.request = async () => snapshot('D:/repo', 0, '2026-12-07T10:02:00Z'); await widget.loadSizes(true);
assert.equal(widget.sizeError, ''); assert.equal(widget.sizes.worktrees[0].bytes, 0);
assert(widget.renderSize({ path: 'D:/repo', exists: true }).includes('0 Б'));
widget.sizes = { repositoryPath: 'D:/repo', worktrees: [
  { path: 'D:/repo', bytes: null, error: null, pending: true },
  { path: 'D:/next', bytes: null, error: null, pending: true }
] };
widget.activeSizePath = 'D:/repo';
assert(widget.renderSize({ path: 'D:/repo', exists: true }).includes('Подсчёт размера worktree'));
const queued = widget.renderSize({ path: 'D:/next', exists: true });
assert(queued.includes('в очереди') && !queued.includes('Подсчёт размера worktree'), 'Waiting rows must not claim to measure simultaneously');
if (process.env.WORKTREE_SIZE_UI_ENTRY?.includes('release-source')) {
  const row = widget.renderRow({ path: 'D:/repo', branch: 'main', branchLabel: 'main', head: 'a'.repeat(40), available: true, exists: true, badges: [], time: Date.parse('2026-12-07T10:00:00Z') });
  assert(row.includes('tree-title') && row.includes('commit-copy') && row.includes('folder-action') && row.includes('repository.row-menu'), 'Isolated repair must retain 2.0.7 visible row controls');
  assert(!row.includes('row-information') && !row.includes('menu-action'), 'New unapproved row layout must not enter the isolated repair');
}

let oldReply, newReply;
const changing = instance();
changing.request = async path => path.startsWith('catalog') ? { loaded: false }
  : new Promise(resolve => { if (changing.projectId === 'project-a') oldReply = resolve; else newReply = resolve; });
const oldRead = changing.loadSizes();
changing.activeSizePath = 'D:/repo';
changing.context = { projectId: 'project-b', repositoryPath: 'D:/other' };
changing.toggleInformation('D:/repo');
changing.willUpdate(new Map([['context', { projectId: 'project-a', repositoryPath: 'D:/repo' }]]));
assert.equal(changing.activeSizePath, null, 'Navigation must clear old active measurement state');
assert.equal(changing.expandedRows.size, 0, 'Disclosure from the previous project must not leak');
changing.updated(new Map([['context', { projectId: 'project-a' }]]));
assert(newReply, 'Navigation must start new sizes even while old request is delayed');
oldReply(snapshot('D:/repo', 999)); await oldRead;
assert.equal(changing.sizes, null, 'Late old project response leaked into new scope');
newReply(snapshot('D:/other', 2048)); await new Promise(resolve => setImmediate(resolve));
assert.equal(changing.sizes.repositoryPath, 'D:/other'); assert.equal(changing.sizes.worktrees[0].bytes, 2048);

const detached = instance(); let detachedReply;
detached.request = async () => new Promise(resolve => detachedReply = resolve);
const detachedRead = detached.loadSizes(); detached.isConnected = false; detachedReply(snapshot('D:/repo', 17)); await detachedRead;
assert.equal(detached.sizes, undefined, 'Detached response applied');
console.log('PASS actual catalog size methods: independent loading, duplicate refresh, last-good/time/input retention, retry/zero, navigation and detached-response fences (not browser proof)');
