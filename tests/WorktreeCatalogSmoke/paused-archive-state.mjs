import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
const require = createRequire(import.meta.url), { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const built = await build({ entryPoints: ['src/Plugins/GitWorktrees/Web/main.mjs'], bundle: true, write: false, format: 'cjs', platform: 'node', plugins: [{ name: 'paused-archive-fixture', setup(builder) {
  builder.onResolve({ filter: /(?:sdk\.mjs|removal-queue\.mjs|create-worktree\.mjs|settings\.mjs|archive-actions\.mjs|catalog\.mjs)$/ }, args => ({ path: args.path.endsWith('sdk.mjs') ? 'sdk.mjs' : args.path, namespace: 'fixture' }));
  builder.onLoad({ filter: /.*/, namespace: 'fixture' }, args => ({ contents:
    args.path === 'sdk.mjs' ? `export class PluginWidget {static properties={};constructor(){this.context={};this.notice='';this.error='';}get projectId(){return this.context.projectId;} }export const html=(p,...v)=>p.reduce((s,t,i)=>s+t+(v[i]??''),'');export const nothing='';export const icon=()=>'';export const uiButton=o=>'<button class="'+(o.className??'')+'" data-color="'+o.color+'">'+(o.busy?'<span class="tg-button-spinner"></span>':'')+(o.busy?o.busyLabel:o.label)+'</button>';`
    : args.path.endsWith('removal-queue.mjs') ? `import {PluginWidget} from './sdk.mjs';export class RemovalQueueWidget extends PluginWidget {sameDirectory(a,b){return a===b;}messages(){return '';}problems(){return '';}decisionActions(){return 'OLD_DECISION';}recoveryActions(){return 'UNKNOWN_RECOVERY';}jobMessage(){return '';} }export const refreshQueue=async()=>{};`
    : args.path.endsWith('create-worktree.mjs') ? `export class CreateWorktree {}` : '' }));
} }] });
const definitions = new Map(); new Function('customElements', built.outputFiles[0].text)({ define: (name, value) => definitions.set(name, value) });
const Remove = definitions.get('tg-worktree-remove'); const view = new Remove();
view.renderRoot = { querySelector: () => ({ close() {}, showModal() {} }) };
view.loadRetention = async () => {};
view.context = { projectId: 'project', tree: { path: 'D:/repo/work', head: 'a'.repeat(40), branch: 'feature/test', available: true, exists: true } };
const job = { requestId: 'original', directory: view.context.tree.path, branch: 'feature/test', head: view.context.tree.head, state: 'AwaitingDecision', archiveWorktree: true, archive: { archives: [], deletionStarted: false, inboxId: 7 }, message: 'Не удалось сохранить данные' };
const body = { directory: view.context.tree.path, expectedHead: view.context.tree.head, expectedBranch: 'feature/test' };
const calls = []; view.mutate = async (path, body) => { calls.push(['mutate', path, body]); return { requestId: 'accepted' }; };
view.cancelJob = async job => { calls.push(['cancel', job.requestId]); view.queueItems = [{ ...job, state: 'Canceled' }]; };
view.queueItems = []; view.retentionDays = 30; view.removalMode = 'archive';
assert(!view.render().includes('branch-delete-choice'), 'Archive must not offer branch deletion');
view.deleteBranch = true; await view.requestRemoval(); assert.deepEqual(calls.pop(), ['mutate', 'worktree-archives', body]); view.acceptedRemoval = null;
view.removalMode = 'permanent'; assert(view.render().includes('branch-delete-choice'));
view.deleteBranch = false; await view.requestRemoval(); assert.deepEqual(calls.pop(), ['mutate', 'removal-queue', { ...body, permanent: true }]); view.acceptedRemoval = null;
view.deleteBranch = true; await view.requestRemoval(); assert.deepEqual(calls.pop(), ['mutate', 'removal-queue', { ...body, deleteBranch: true, permanent: true }]); view.acceptedRemoval = null;
const file = { id: 'zip', path: 'owned.zip', complete: true, createdAt: new Date().toISOString(), availability: { state: 'Present', canDelete: true }, retention: { state: 'Scheduled' }, removalId: 'saved' };
view.queueItems = [{ ...job, requestId: 'saved', state: 'Completed', archive: { archives: [file] } }]; view.context.tree.savedArchives = [file]; view.removalMode = 'archive';
assert(view.render().split('<dialog')[0].includes('tg-worktree-archive-actions'));
await view.openRemoval('archive');
const later = { ...job, requestId: 'later', state: 'Completed', archive: { archives: [{ ...file, id: 'later-zip' }] } };
view.queueItems.push(later);
assert.equal(view.backupReferences.length, 1, 'New ZIP silently joined frozen selection');
assert(view.render().includes('прежние ZIP (1)'), 'Confirmation count did not use frozen selection');
await view.requestRemoval(); assert.deepEqual(calls.pop(), ['mutate', 'worktree-archives', { ...body, replaceArchives: [{ removalId: 'saved', archiveId: 'zip' }] }]); view.acceptedRemoval = null;
await view.openRemoval('archive'); assert.equal(view.backupReferences.length, 2, 'Reopened popup did not read fresh selection'); view.closeRemoval();
view.context.tree.savedArchives = []; view.queueItems = [job];
const rendered = view.render(); for (const label of ['Продолжить архивирование', 'Удалить worktree', 'Отмена']) assert(rendered.split('<dialog')[0].includes(label));
assert(!rendered.includes('row-decision') && !rendered.includes('OLD_DECISION'));
await view.requestRemoval(); assert.deepEqual(calls.splice(0), [['cancel', 'original'], ['mutate', 'worktree-archives', body]], 'Legacy retry must not resume destructive archive mode'); view.acceptedRemoval = null;
for (const state of ['Waiting', 'Running', 'Unknown']) { view.queueItems = [{ ...job, state }]; await view.requestRemoval(); assert.equal(calls.length, 0); }
view.queueItems = [{ ...job, state: 'Unknown', recovery: { state: 'AwaitingDecision', canContinue: true, choiceVersion: 2, canArchiveOnly: true, inboxId: 7 } }];
const unknown = view.render(), entry = unknown.split('<dialog')[0]; assert(entry.includes('Продолжить архивирование…') && entry.includes('Отмена') && !entry.includes('UNKNOWN_RECOVERY') && !entry.includes('row-decision')); assert(unknown.includes('UNKNOWN_RECOVERY'));
view.queueItems = [{ ...job, state: 'Running', archiveOnly: true }]; const running = view.render().split('<dialog')[0]; assert(running.includes('tg-button-spinner') && running.includes('Архивируем…') && running.includes('data-color="yellow"'));
view.removalAccepted('original', 'archive'); view.queueItems = [{ ...job, state: 'Unknown', recovery: { decisionId: 'old' } }]; assert(view.render().split('<dialog')[0].includes('Ожидаем запуска…')); view.acceptedRemoval = null;
view.queueItems = []; view.context.tree.exists = false; view.context.tree.available = false; await view.requestRemoval(); assert.equal(calls.length, 0); assert(!view.render().split('<dialog')[0].includes('>Архивировать<'));
view.context.tree.exists = true; view.context.tree.available = true;
for (const flag of ['busy', 'pending', 'queueError']) { view[flag] = true; await view.requestRemoval(); assert.equal(calls.length, 0); view[flag] = false; }
view.queueItems = [{ ...job, processStops: [{ state: 'Executing' }] }]; await view.requestRemoval(); assert.equal(calls.length, 0);
console.log('PASS actual archive-only UI routing, archive/branch independence, selected replacement IDs, legacy cancel→backup, row actions, progress, missing worktree and command guards. No live mutations; not visual proof.');
