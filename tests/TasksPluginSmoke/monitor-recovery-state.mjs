import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const values = new Map();
globalThis.sessionStorage = { getItem: key => values.get(key) ?? null, setItem: (key, value) => values.set(key, value), removeItem: key => values.delete(key) };
globalThis.CustomEvent ??= class { constructor(type) { this.type = type; } };
const html = (strings, ...values) => strings.reduce((result, part, index) => result + part + (Array.isArray(values[index]) ? values[index].join('') : typeof values[index] === 'function' ? '' : values[index] ?? ''), '');
class LitElement { constructor() { this.isConnected = true; this.localName = 'tg-jira-monitor'; this.events = []; } dispatchEvent(event) { this.events.push(event); } }
const sdk = (await readFile('src/Plugins/UI/sdk.mjs', 'utf8')).replace(/^import .*;\r?$/gm, '').replace(/^export \{.*;\r?$/gm, '').replace(/^export (const|class) /gm, '$1 ');
const Widget = new Function('LitElement', 'html', 'css', 'unsafeCSS', 'nothing', 'stylesheet', 'pluginHttpError', sdk + '\nreturn PluginWidget;')(LitElement, html, () => '', value => value, '', '', () => 'fixture error');
const source = (await readFile('src/Plugins/Tasks/Web/monitor.mjs', 'utf8')).replace(/^import .*;\r?$/gm, '').replace(/^customElements\.define.*;\r?$/gm, '');
const Monitor = new Function('PluginWidget', 'html', 'nothing', 'icon', 'uiButton', 'css', 'unsafeCSS', 'styles', 'repeat', 'styleMap', 'sortByStatus', 'statusBadge', 'sprintRows', source + '\nreturn JiraMonitor;')(
  Widget, html, '', () => '', options => `[button:${options.label}]`, () => '', value => value, '', (rows, key, render) => rows.map(render), () => '', rows => rows, () => ({}), () => []);
const original = { path: '/api/plugins/tasks/projects/owned/jira/monitor/reply', body: { requestId: '11111111-1111-1111-1111-111111111111', expectedRevision: 1, decisionId: 7, optionId: 'retry' } };
const snapshot = () => ({ projectId: 'owned', statuses: [], monitor: { revision: 1, enabled: true, items: [], lastReadAt: '2026-12-10T07:18:23Z', problem: { code: 'JiraTasksAccess', decisionId: 7, deliveryError: 'raw AInbox error' } } });
function node() {
  values.clear(); const value = new Monitor(); value.project = 'owned'; value.snapshot = snapshot();
  value.pending = structuredClone(original); value.error = 'Квитанция пока не найдена. RequestId raw technical message';
  sessionStorage.setItem(value.key, JSON.stringify(value.pending)); value.calls = [];
  value.request = async (path, init = {}) => { value.calls.push({ path, init }); const error = new Error('not found'); error.status = 404; throw error; };
  return value;
}
const missing = node();
await missing.reconcile(); assert.equal(missing.pending.body.requestId, original.body.requestId, '404 alone must preserve original pending.');
assert.equal(missing.calls.filter(call => call.init.method === 'POST').length, 0, 'Reconciliation must never auto replay.');
assert.doesNotMatch(missing.render(), /Квитанц|RequestId|AInbox|Проверить квитанцию|Исходный запрос/);
assert.equal((missing.render().match(/<tg-alert /g) ?? []).length, 1, 'One incident must not create several banners.');
missing.openSettings(); assert.equal(missing.events.at(-1).type, 'monitor-settings', 'Settings remain independent of pending.');

const retry = node(); let posts = 0, reads = 0;
retry.request = async (path, init) => { assert.equal(path, original.path); assert.deepEqual(JSON.parse(init.body), original.body); posts++; return { requestId: original.body.requestId, state: 'Completed' }; };
retry.load = async () => { reads++; };
await retry.repeatPending(); assert.equal(posts, 1); assert.equal(retry.pending, null); assert.equal(reads, 2);

const complete = node(); complete.request = async () => ({ requestId: original.body.requestId, state: 'Completed' });
await complete.reconcile(); assert.equal(complete.pending, null); assert.equal(sessionStorage.getItem(complete.key), null);

const superseded = node(); superseded.snapshot.monitor.revision = 2;
await superseded.reconcile(); assert.equal(superseded.pending, null); assert.equal(superseded.notice, '', 'Obsolete does not mean success.');
const history = JSON.parse(sessionStorage.getItem(superseded.key + ':history'));
assert.equal(history[0].body.requestId, original.body.requestId); assert.equal(history[0].outcome, 'superseded');
assert.equal(superseded.calls.length, 1);

const late = node(), deferred = Promise.withResolvers(); late.request = () => deferred.promise;
const checking = late.reconcile(); late.project = 'other'; const other = { ...original, body: { ...original.body, requestId: '22222222-2222-2222-2222-222222222222' } }; late.pending = other;
sessionStorage.setItem(late.key, JSON.stringify(other)); deferred.resolve({ requestId: original.body.requestId, state: 'Completed' }); await checking;
assert.equal(late.pending, other); assert.equal(JSON.parse(sessionStorage.getItem(late.key)).body.requestId, other.body.requestId);

const duplicate = node(), submitted = Promise.withResolvers(); let count = 0;
duplicate.request = async () => { count++; return submitted.promise; }; duplicate.load = async () => {};
const first = duplicate.repeatPending(); await duplicate.repeatPending();
submitted.resolve({ requestId: original.body.requestId, state: 'Completed' }); await first; assert.equal(count, 1);

const saved = sessionStorage.setItem, storageFailure = node(); storageFailure.snapshot.monitor.revision = 2;
sessionStorage.setItem = () => { throw new Error('fixture storage failure'); };
await storageFailure.reconcile(); assert.equal(storageFailure.pending.body.requestId, original.body.requestId);
sessionStorage.setItem = saved;
console.log('PASS actual monitor + SDK class with Lit doubles: one user-facing incident, 404 preserves original/no auto POST, exact replay, duplicate guard, completion, superseded preserves history/no false success, late-project and storage failure. Not browser proof.');
