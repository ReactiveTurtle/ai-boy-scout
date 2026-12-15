import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
const require = createRequire(import.meta.url);
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
// Actual renderer and actual pin/size/model source, with Lit/DOM transport replaced
// only for a deterministic template test. No claim about browser geometry or pins lifecycle.
const result = await build({ entryPoints: ['src/Plugins/GitWorktrees/Web/catalog.mjs'], bundle: true, write: false, format: 'cjs', platform: 'node',
  plugins: [{ name: 'hierarchy-render-fixture', setup(builder) {
    builder.onResolve({ filter: /(?:sdk\.mjs|contribution-slot\.mjs|background-watches\.mjs|removal-queue\.mjs|\.scss$|^lit(?:\/|$))/ }, args => ({ path: args.path, namespace: 'fixture' }));
    builder.onLoad({ filter: /.*/, namespace: 'fixture' }, args => ({ contents:
      args.path.endsWith('sdk.mjs') ? `export class PluginWidget {static properties={};static styles='';constructor(){this.context={};}get projectId(){return this.context.projectId??'';}} export const html=(parts,...values)=>parts.reduce((s,p,i)=>s+p+(values[i]??''),'');export const nothing='';export const icon=()=>'';`
      : args.path.endsWith('removal-queue.mjs') ? `export const observeQueue=()=>()=>{};export const refreshQueue=async()=>{};`
      : args.path.endsWith('.scss') ? `export default '';`
      : args.path === 'lit' ? `export const css=()=>'';export const unsafeCSS=x=>x;`
      : args.path.includes('repeat.js') ? `export const repeat=(items,key,render)=>items.map(render).join('');` : '' }));
  } }] });
let Catalog;
new Function('customElements', result.outputFiles[0].text)({ define: (_, value) => { Catalog = value; } });
const view = new Catalog(); view.context = { projectId: 'owned-project', repositoryPath: 'D:/repo' };
view.inventory = { canOpenFolder: true, worktrees: [] }; view.pinState = { loaded: true, pinned: new Set() };
const tree = { path: 'D:/repo/папка с пробелами', branch: 'feature/длинная-ветка', branchLabel: 'feature/длинная-ветка', head: 'a'.repeat(40), available: true, exists: true, badges: [], time: Date.parse('2026-12-07T10:00:00Z') };
const closed = view.renderRow(tree);
assert(closed.includes('button open-action') && closed.includes('information-action'));
assert(closed.includes('repository.row-actions') && closed.includes('repository.row-tags') && closed.includes('repository.row-menu'));
assert(!closed.includes('<dl'), 'Technical information is not expanded by default');
assert(closed.includes('pin-action'), 'Preserve the concurrent pin action');
view.toggleInformation(tree.path);
const opened = view.renderRow(tree);
for (const label of ['Ветка', 'Путь', 'Коммит', 'Дата коммита']) assert(opened.includes('<dt>' + label + '</dt>'), label);
assert(opened.includes('<dl class="information-values">') && opened.includes(tree.head) && opened.includes(tree.path));
assert(opened.includes('repository.row-details') && opened.includes('repository.row-actions'), 'Details must not replace the visible operation slot');
assert(opened.includes('aria-controls=info-' + encodeURIComponent(tree.path)));
view.toggleInformation(tree.path); assert(!view.renderRow(tree).includes('<dl'));
view.sizes = { worktrees: [{ path: tree.path, bytes: 1024, observedAt: '2026-12-07T10:00:00Z', pending: true, error: 'old timeout' }] };
view.activeSizePath = tree.path;
for (const unavailable of [{ exists: false }, { available: false }, { prunable: true }]) {
  const size = view.renderSize({ ...tree, ...unavailable });
  assert(size.includes('Размер недоступен') && size.includes('Последний замер: 1 КиБ'));
  assert(size.includes('2026-12-07T10:00:00Z'), 'Path loss must not rewrite a successful timestamp');
  for (const wrong of ['в очереди', 'Подсчёт размера', 'Повторить замер', 'old timeout']) assert(!size.includes(wrong), wrong);
}
assert(view.renderSize(tree).includes('Размер: 1 КиБ'), 'Restored path must regain the ordinary size view');
view.sizes = null;
const unknownSize = view.renderSize({ ...tree, available: false });
assert(unknownSize.includes('Размер недоступен') && !unknownSize.includes('Последний замер'));
assert(!unknownSize.includes('в очереди') && !unknownSize.includes('Подсчёт размера'));
console.log('PASS actual hierarchy renderer: exact addressed information, semantic labels/full values, stable operation slots, native menu and pin preserved (not visual proof)');
console.log('PASS unavailable size renderer: missing/prunable/inaccessible precede cached pending/active bytes; last-good value/time retained separately; restored path and no measurement');
