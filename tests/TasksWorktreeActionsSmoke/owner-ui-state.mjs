import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const values = new Map();
globalThis.sessionStorage = { getItem: key => values.get(key) ?? null, setItem: (key, value) => values.set(key, value), removeItem: key => values.delete(key) };
globalThis.CustomEvent ??= class { constructor(type, options) { this.type = type; this.detail = options?.detail; } };
class Widget {
  static styles = [];
  constructor() { this.context = { projectId: 'owned-project' }; this.busy = false; this.pending = null; this.isConnected = false; this.calls = []; this.events = []; this.ack = true; this.error = ''; this.closed = 0; this.updateComplete = Promise.resolve(); this.dialog = { open: false, close: () => { this.closed++; this.dialog.open = false; }, showModal: () => this.dialog.open = true }; this.renderRoot = { querySelector: name => name === 'dialog' ? this.dialog : null }; }
  get projectId() { return this.context.projectId; }
  get key() { return 'owned:' + this.projectId; }
  url(path) { return `/api/plugins/git-worktrees/projects/${this.projectId}/${path}`; }
  dispatchEvent(event) { this.events.push(event); }
  async request(path, init = {}) {
    this.calls.push({ path, init });
    if (path.endsWith('/branches')) return [{ reference: 'refs/heads/main', name: 'main', commit: 'a'.repeat(40), local: true }];
    if (path.endsWith('/creation-ui/track')) { const input = JSON.parse(init.body); return { statusCode: this.ack ? 200 : 409, body: { requestId: input.tracking.requestId, state: this.ack ? 'Completed' : 'Rejected', error: 'tracking rejected' } }; }
    if (this.failNative) { const error = new Error('Native response rejected'); error.status = 409; throw error; }
    return { requestId: JSON.parse(init.body).requestId, state: 'Completed', result: { kind: 'Question', question: 'База?', model: 'fixture/model', variant: null, history: [] } };
  }
}
const source = (await readFile('src/Plugins/GitWorktrees/Web/create-worktree.mjs', 'utf8')).replace(/^import .*;\r?$/gm, '').replace('export class CreateWorktree', 'class CreateWorktree');
const CreateWorktree = new Function('PluginWidget', 'html', 'nothing', 'icon', 'css', 'unsafeCSS', 'styles', source + '\nreturn CreateWorktree;')(Widget, () => '', null, () => '', () => '', value => value, '');
const binding = { bindingId: '11111111-1111-1111-1111-111111111111', consumerId: 'tasks', consumerContract: '1.0', description: 'MONITOR-9030: owned fixture' };
const native = '22222222-2222-2222-2222-222222222222';
const input = { requestId: native, description: 'only worktree', model: 'fixture/model', variant: null, previousRequestId: null };
const options = { method: 'POST', body: JSON.stringify(input) };

const denied = new CreateWorktree(); denied.context.creationBinding = binding; denied.ack = false;
await assert.rejects(denied.request(denied.url('create-ai'), options), /tracking rejected/);
assert.equal(denied.calls.length, 1, 'A rejected tracking ACK must prevent native submission.');

const allowed = new CreateWorktree(); allowed.context.creationBinding = binding;
await allowed.request(allowed.url('create-ai'), options);
assert.deepEqual(allowed.calls.map(call => call.path.split('/').slice(-2).join('/')), ['creation-ui/track', 'owned-project/create-ai']);
assert.equal(JSON.parse(allowed.calls[0].init.body).tracking.requestId, native);
assert.equal(allowed.events[0].detail.bindingId, binding.bindingId, 'UI event only addresses the original binding.');

const uncertain = new CreateWorktree(); uncertain.context.creationBinding = binding; uncertain.failNative = true;
await assert.rejects(uncertain.request(uncertain.url('create-ai'), options), error => error.receipt?.requestId === native && error.receipt.state === 'Unknown');

const closing = new CreateWorktree(); closing.context.creationBinding = binding; closing.busy = true; closing.pending = { body: input };
closing.closeDialog(); assert.equal(closing.closed, 1); assert.equal(closing.pending.body.requestId, native); assert.equal(closing.calls.length, 0, 'Closing a bound dialog must neither cancel nor replay creation.');
const standalone = new CreateWorktree(); standalone.busy = true; let prevented = false;
standalone.closeDialog({ preventDefault: () => prevented = true }); assert(prevented && !standalone.closed, 'Existing standalone lifecycle was not changed.');

const opening = new CreateWorktree();
await opening.openWorktreeCreation(binding); await new Promise(resolve => setImmediate(resolve));
assert.equal(opening.description, binding.description);
assert(opening.calls.every(call => !call.init.method || call.init.method === 'GET'), 'Opening a form must never execute tracking/Git/AI.');
console.log('PASS actual owner UI class with Lit/DOM doubles: original tracking before native, failed ACK prevents submit, native error keeps original ID, safe bound close, unchanged standalone, open does not execute. Not browser proof.');

globalThis.document = { createElement: () => ({ replaceChildren() {} }) };
const taskSource = (await readFile('src/Plugins/Tasks/Web/jira-worktree.mjs', 'utf8')).replace(/^import .*;\r?$/gm, '').replace(/^customElements\.define.*;\r?$/gm, '');
const text = (strings, ...values) => strings.reduce((result, part, index) => result + part + (Array.isArray(values[index]) ? values[index].join('') : typeof values[index] === 'function' ? '' : values[index] ?? ''), '');
const TaskWorktree = new Function('PluginWidget', 'html', 'nothing', 'icon', 'css', 'unsafeCSS', 'styles', 'ContributionSlotController', taskSource + '\nreturn JiraWorktree;')(Widget, text, '', () => '', () => '', value => value, '', class {});
const task = new TaskWorktree(); task.row = { issue: { id: '9030', key: 'MONITOR-9030', title: 'Owned fixture' }, worktreeRevision: 0 };
task.creation = { requestId: native, state: 'Unknown', ownerUi: false };
assert.match(task.render(), /Повторить исходный запрос владельцу/);
task.creation = { requestId: native, state: 'Queued', ownerUi: false };
assert.match(task.render(), /Запросить остановку прежнего создания/);
task.creation = { requestId: native, state: 'Unknown', ownerUi: true };
assert.doesNotMatch(task.render(), /Повторить исходный запрос владельцу/);
assert.doesNotMatch(task.render(), /Описание создания worktree/);
console.log('PASS actual Tasks template: legacy recovery/cancel retained, owner UI not given legacy controls, duplicate composer absent. DOM double only.');
