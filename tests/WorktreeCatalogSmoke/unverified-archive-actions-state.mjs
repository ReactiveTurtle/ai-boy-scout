import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
const require = createRequire(import.meta.url), { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const built = await build({ entryPoints: ['src/Plugins/GitWorktrees/Web/archive-actions.mjs'], bundle: true, write: false, format: 'cjs', platform: 'node', plugins: [{ name: 'unverified-actions-fixture', setup(builder) {
  builder.onResolve({ filter: /(?:sdk\.mjs|removal-queue\.mjs)$/ }, args => ({ path: args.path.endsWith('sdk.mjs') ? 'sdk.mjs' : args.path, namespace: 'fixture' }));
  builder.onLoad({ filter: /.*/, namespace: 'fixture' }, args => ({ contents: args.path === 'sdk.mjs'
    ? `export const html=(p,...v)=>p.reduce((s,t,i)=>s+t+(v[i]??''),'');export const nothing='';export const icon=()=>'';`
    : `export class RemovalQueueWidget {static properties={};constructor(){this.context={};}messages(){return '';}}export const refreshQueue=async()=>{};` }));
} }] });
let Actions; new Function('customElements', built.outputFiles[0].text)({ define: (_, value) => { Actions = value; } });
const view = new Actions(); const calls = [];
view.context = { removalId: 'original', archiveId: 'archive' }; view.renderRoot = { querySelector: () => ({ showModal() {}, close() {} }) };
const file = { id: 'archive', complete: false, warnings: ['historical'], retention: { state: 'Scheduled' }, availability: { state: 'Unverified', canDelete: true, canRestore: false, deleteCurrentVersion: 'selected-v1', restoreDisabledReason: 'Исходная контрольная сумма ZIP не сохранена. Автоматическое разархивирование недоступно.' } };
view.queueItems = [{ requestId: 'original', state: 'Completed', archive: { archives: [file] } }];
view.mutate = async (path, body) => { calls.push({ path, body }); return null; };
assert(view.canDelete && !view.canRestore); await view.confirmAction('delete');
assert(!view.render().includes(file.availability.restoreDisabledReason), 'Do not repeat an unavailable action description next to the available button');
assert(view.render().includes('Исходная контрольная сумма не сохранена'));
await view.submit(); assert.deepEqual(calls.pop(), { path: 'removal-queue/original/archives/archive/delete', body: { deleteCurrentVersion: 'selected-v1' } });
file.availability.deleteCurrentVersion = 'changed-v2'; await view.submit(); assert.equal(calls.length, 0); assert.match(view.error, /ZIP изменился/);
assert(view.render().includes('Файл или состояние архива изменились'));
view.closeConfirmation(); assert.equal(view.deleteCurrentVersion, null);
file.availability = { state: 'Present', canDelete: true, canRestore: false }; await view.confirmAction('delete'); await view.submit();
assert.deepEqual(calls.pop().body, {}, 'Known archive must not silently switch to current-file delete');
view.closeConfirmation(); file.availability = { state: 'Missing', canDelete: false, canRestore: false }; await view.confirmAction('delete'); assert.equal(view.confirmation, null);
console.log('PASS actual unverified delete UI version binding/payload/stale selection/visible modal error/Missing guard/known archive unchanged. No native deletion, not visual proof.');
