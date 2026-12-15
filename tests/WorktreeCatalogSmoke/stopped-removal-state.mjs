import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
const require = createRequire(import.meta.url), { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const built = await build({ entryPoints: ['src/Plugins/GitWorktrees/Web/removal-queue.mjs'], bundle: true, write: false, format: 'cjs', platform: 'node', plugins: [{ name: 'stopped-removal-fixture', setup(builder) {
  builder.onResolve({ filter: /(?:sdk\.mjs|\.scss$|^lit$|directory-users\.mjs)$/ }, args => ({ path: args.path, namespace: 'fixture' }));
  builder.onLoad({ filter: /.*/, namespace: 'fixture' }, args => ({ contents:
    args.path.endsWith('sdk.mjs') ? `export class PluginWidget {static styles='';static properties={};constructor(){this.context={};}get projectId(){return this.context.projectId??'';}} export const html=(p,...v)=>p.reduce((s,t,i)=>s+t+(Array.isArray(v[i])?v[i].join(''):v[i]??''),'');export const nothing='';export const icon=()=>'';`
    : args.path === 'lit' ? `export const css=()=>'';export const unsafeCSS=x=>x;`
    : args.path.endsWith('.scss') ? `export default '';` : '' }));
} }] });
const exported = { exports: {} }; new Function('module', 'exports', 'customElements', built.outputFiles[0].text)(exported, exported.exports, { define() {} });
const view = new exported.exports.RemovalQueueWidget();
const job = { requestId: 'original', directory: 'D:/repo/copy', branch: 'feature/example', state: 'AwaitingDecision', message: 'Удалено частично.\nФайл используется: being used by another process', archive: { inboxId: 7, decisionId: 'decision', decisionKind: 'partial', deletionStarted: true, archives: [] } };
const ordinary = view.decisionActions(job);
assert(ordinary.includes('Повторить удаление') && ordinary.includes('папку использовала другая программа'));
for (const removed of ['Отложить', 'Отменить удаление', 'Не продолжать удаление', 'Повторить после исправления', 'Не разрешать', 'Удалить без полного архива…']) assert(!ordinary.includes(removed), removed);
assert(ordinary.includes('сначала сохранит доступные файлы в архив'), 'An archived retry must stay archived');
assert.equal((ordinary.match(/<button/g) ?? []).length, 2, 'Only retry + explicitly labelled technical details');
const risk = view.decisionActions({ ...job, archive: { ...job.archive, decisionKind: 'incomplete' } });
assert(risk.includes('Удалить без полного архива…') && risk.includes('Не разрешать потерю файлов') && risk.includes('не восстановятся'));
const delivery = view.decisionActions({ ...job, state: 'AwaitingDelivery', archive: { ...job.archive, inboxId: null } });
assert(delivery.includes('?disabled=true') && delivery.includes('Ожидаем подтверждения запроса'));
assert(!delivery.includes('Проверить состояние запроса'), 'Normal pending delivery is not another equal-priority action');
const failedDelivery = view.decisionActions({ ...job, state: 'AwaitingDelivery', archive: { ...job.archive, inboxId: null, deliveryError: 'offline' } });
assert(failedDelivery.includes('Проверить состояние запроса') && failedDelivery.includes('offline'));
for (const flag of ['busy', 'pending', 'queueError']) { view[flag] = true; assert(view.decisionActions(job).includes('?disabled=true')); view[flag] = false; }
const calls = [];
view.choose = async (...args) => calls.push(['choice', ...args]); view.resume = async (...args) => calls.push(['resume', ...args]); view.deletePermanently = async (...args) => calls.push(['permanent', ...args]);
await view.retryRemoval(job); assert.deepEqual(calls.pop(), ['choice', job, 'retry']);
const deferred = { ...job, state: 'Deferred' }; await view.retryRemoval(deferred); assert.deepEqual(calls.pop(), ['resume', deferred]);
assert(!view.decisionActions(deferred).includes('Отменить удаление'));
const permanent = { ...job, permanent: true }; await view.retryRemoval(permanent); assert.deepEqual(calls.pop(), ['permanent', permanent]);
view.pending = {}; await view.retryRemoval(job); assert.equal(calls.length, 0); view.pending = null;
const unknown = { ...job, state: 'Unknown' };
assert(view.recoveryActions(unknown).includes('Проверить состояние'));
const recoverable = { ...unknown, recovery: { state: 'AwaitingDecision', inboxId: 11, canContinue: true, message: 'Остатки проверены' } };
const recovery = view.recoveryActions(recoverable);
assert(recovery.includes('Повторить удаление') && recovery.includes('Не разрешать удаление оставшихся файлов'));
for (const removed of ['Отложить', 'Не продолжать удаление', 'Проверить заново']) assert(!recovery.includes(removed), removed);
const repair = view.recoveryActions({ ...recoverable, recovery: { ...recoverable.recovery, canContinue: false } });
assert(repair.includes('Проверить состояние') && !repair.includes('Повторить удаление'));
for (const state of ['Checking', 'ApplyingDecision']) { const working = view.recoveryActions({ ...unknown, recovery: { state } }); assert(!working.includes('Не разрешать') && !working.includes('Отменить')); }
assert(!view.recoveryActions({ ...unknown, recovery: { state: 'Canceled', cancellationPending: true } }).includes('?disabled=false>Проверить состояние'));
console.log('PASS actual stopped-removal presentation and routing: single retry, visible cause, no postpone/cancel for ordinary failure, explicit incomplete-archive consent/refusal, delivery/error/disabled, Deferred resume, preserved archived/permanent mode and Unknown reconciliation. No live mutations; not visual proof.');
