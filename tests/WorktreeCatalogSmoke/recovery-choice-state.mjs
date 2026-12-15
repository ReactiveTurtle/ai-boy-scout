import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
const require = createRequire(import.meta.url), { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const built = await build({ entryPoints: ['src/Plugins/GitWorktrees/Web/removal-queue.mjs'], bundle: true, write: false, format: 'cjs', platform: 'node', plugins: [{ name: 'recovery-choice-fixture', setup(builder) {
  builder.onResolve({ filter: /(?:sdk\.mjs|directory-users\.mjs|\.scss$|^lit$)/ }, args => ({ path: args.path.endsWith('sdk.mjs') ? 'sdk.mjs' : args.path, namespace: 'fixture' }));
  builder.onLoad({ filter: /.*/, namespace: 'fixture' }, args => ({ contents:
    args.path === 'sdk.mjs' ? `export class PluginWidget {static properties={};static styles='';constructor(){this.context={};this.notice='';this.error='';}get projectId(){return this.context.projectId;} }export const html=(p,...v)=>p.reduce((s,t,i)=>s+t+(v[i]??''),'');export const nothing='';export const icon=()=>'';export const uiButton=o=>'<button>'+o.label+'</button>';`
    : args.path === 'lit' ? `export const css=()=>'';export const unsafeCSS=x=>x;`
    : args.path.endsWith('.scss') ? `export default '';` : '' }));
} }] });
const module = { exports: {} }; new Function('module', 'exports', 'customElements', built.outputFiles[0].text)(module, module.exports, { define() {} });
const view = new module.exports.RemovalQueueWidget(); view.context = { projectId: 'fixture' };
const job = { requestId: 'original', state: 'Unknown', recovery: { decisionId: 'decision', state: 'AwaitingDecision', inboxId: 7, canContinue: true, canDeleteBranch: true, deleteBranch: false } };
let closed = 0, calls = [], success = true, accepted;
view.removalAccepted = (id, mode) => { accepted = { id, mode }; };
view.closeRemoval = () => closed++; view.mutate = async (path, body) => { calls.push({ path, body }); return success ? {} : null; };
assert.equal(view.recoveryDeleteBranch(job), false);
await view.chooseRecovery(job, 'continue');
assert.deepEqual(calls.pop().body, { decisionId: 'decision', optionId: 'continue', deleteBranch: false }); assert.equal(view.notice, ''); assert.equal(closed, 1);
assert.deepEqual(accepted, { id: 'original', mode: 'continue' });
view.recoveryBranchChoices.set(view.recoveryChoiceKey(job), true);
await view.chooseRecovery(job, 'continue'); assert.equal(calls.pop().body.deleteBranch, true);
await view.chooseRecovery({ ...job, recovery: { ...job.recovery, canDeletePermanently: true } }, 'permanent'); assert.equal(calls.pop().body.deleteBranch, true);
const compact = view.recoveryActions(job, { showAuxiliary: false });
for (const label of ['Отложить', 'Отменить продолжение', 'Подробности предыдущей попытки']) assert(!compact.includes(label));
assert.equal(view.recoveryDeleteBranch({ ...job, recovery: { ...job.recovery, decisionId: 'new' } }), false, 'Selection leaked into a different assessment');
const metadata = { ...job, recovery: { ...job.recovery, canDeleteBranch: false } };
assert.equal(view.recoveryBranchChoice(metadata, false), '');
await view.chooseRecovery(metadata, 'continue'); assert(!Object.hasOwn(calls.pop().body, 'deleteBranch'));
await view.chooseRecovery(job, 'defer'); assert(!Object.hasOwn(calls.pop().body, 'deleteBranch'));
for (const key of ['busy', 'pending', 'queueError']) { view[key] = true; await view.chooseRecovery(job, 'continue'); assert.equal(calls.length, 0); view[key] = false; }
success = false; const previous = closed; await view.chooseRecovery(job, 'continue'); assert.equal(closed, previous); calls.pop();
for (const state of ['Checking', 'AwaitingDelivery', 'ApplyingDecision', 'Deferred', 'Canceled']) {
  const text = view.recoveryActions({ ...job, recovery: { ...job.recovery, state, deliveryError: state === 'AwaitingDelivery' ? 'AInbox unavailable' : null } });
  assert(text.includes('Прежняя операция прервана'));
  if (state === 'AwaitingDelivery') assert(text.includes('AInbox unavailable') && text.includes('Проверить состояние запроса') && text.includes('Отменить продолжение'));
}
console.log('PASS actual recovery choice projection/routing/default-off/assessment isolation/guards/failure stays open. No live mutations; not visual proof.');
