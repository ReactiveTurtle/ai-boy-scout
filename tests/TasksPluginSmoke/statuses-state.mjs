import assert from 'node:assert/strict';
import vm from 'node:vm';
import { readFile } from 'node:fs/promises';
import { webcrypto } from 'node:crypto';
import { sortByStatus, statusBadge, rebaseStatuses, validStatusColor } from '../../src/Plugins/Tasks/Web/statuses.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const rules = [{ id: '4', name: 'Done', color: '#ffffff', count: 1 }, { id: '3', name: 'Coding', color: '#ff0000', count: 2 }];
const row = (id, status, key) => ({ issue: { id, statusId: status, status: status === '3' ? 'Coding' : 'Done', key } });
const rows = [row('3', '3', 'TEST-10'), row('2', '4', 'TEST-2'), row('1', '3', 'TEST-2')];
assert.deepEqual(sortByStatus(rows, rules).map(row => row.issue.id), ['2', '1', '3']); assert.equal(rows[0].issue.id, '3', 'Sorting mutated snapshot');
assert.deepEqual(sortByStatus(rows, [{ id: '3' }, { id: '4' }]).map(row => row.issue.id), ['1', '3', '2']);
assert.deepEqual(statusBadge('#ffffff'), { backgroundColor: '#ffffff', color: '#000000' });
assert.deepEqual(statusBadge('#000000'), { backgroundColor: '#000000', color: '#ffffff' });
for (const color of ['#ff0000', '#ffff00', '#0000ff', '#64748b', '#00ff00']) {
  const badge = statusBadge(color), values = [1, 3, 5].map(i => parseInt(color.slice(i, i + 2), 16) / 255).map(v => v <= .04045 ? v / 12.92 : ((v + .055) / 1.055) ** 2.4);
  const luminance = values[0] * .2126 + values[1] * .7152 + values[2] * .0722;
  const ratio = badge.color === '#000000' ? (luminance + .05) / .05 : 1.05 / (luminance + .05); assert(ratio >= 4.5, 'Insufficient contrast');
}
assert(!validStatusColor('red; background:url(https://foreign.invalid)')); assert.equal(statusBadge('bad').backgroundColor, '#64748b');
assert.deepEqual(rebaseStatuses(rules, [{ id: '9', name: 'New', color: '#64748b' }, ...rules.slice().reverse()]).map(row => row.id), ['9', '4', '3']);

const data = new Map(), storage = { getItem: key => data.get(key) ?? null, setItem: (key, value) => data.set(key, value), removeItem: key => data.delete(key) };
let Settings;
class Widget { constructor() { this.isConnected = true; this.context = {}; this.busy = false; this.pending = null; } get key() { return 'statuses:' + this.projectId; } url(path) { return '/api/plugins/tasks/projects/' + this.projectId + '/' + path; } disconnectedCallback() {} }
const context = vm.createContext({ PluginWidget: Widget, html: () => '', css: () => '', unsafeCSS: value => value, repeat: () => '', styleMap: value => value, styles: '', icon: () => '', nothing: '',
  rebaseStatuses, statusBadge, validStatusColor, sessionStorage: storage, AbortController, crypto: webcrypto, customElements: { define: (_name, value) => Settings = value } });
vm.runInContext((await readFile('src/Plugins/Tasks/Web/status-settings.mjs', 'utf8')).replace(/^import .*;\r?\n/gm, ''), context);
const project = '11111111-1111-1111-1111-111111111111';
function node() { const n = new Settings(); n.project = project; n.scope = project; n.request = async () => ({ projectId: project, revision: 1, items: structuredClone(rules) }); return n; }
{
  const n = node(); await n.load(); n.move('3', -1); n.color('3', '#0000ff');
  assert.deepEqual(Array.from(n.draft, row => row.id), ['3', '4']); assert(n.dirty); const before = JSON.stringify(n.draft);
  n.request = async () => { throw new Error('Read failed'); }; await n.load(); assert.equal(JSON.stringify(n.draft), before); assert(n.readError);
  n.request = async () => ({ projectId: project, revision: 2, items: [{ id: '9', name: 'New', color: '#64748b', count: 1 }, ...rules] });
  await n.load(); assert(n.conflict); assert.equal(n.draft[0].color, '#0000ff'); n.rebase(); assert(!n.conflict);
  assert.deepEqual(Array.from(n.draft, row => row.id), ['9', '3', '4']); assert.equal(n.draft[1].color, '#0000ff'); n.discard();
}
{
  const n = node(); await n.load(); n.color('4', '#123456'); let requestId, posts = 0;
  n.request = async (_path, init) => { if (init?.method === 'POST') { posts++; requestId = JSON.parse(init.body).requestId; throw new Error('Lost ACK'); } return { projectId: project, revision: 1, items: structuredClone(rules) }; };
  await n.save(); assert.equal(posts, 1); assert.equal(n.pending.body.requestId, requestId); assert(n.dirty);
  n.request = async path => path.includes('/receipts/') ? { requestId, state: 'Completed', statusRevision: 2 } : { projectId: project, revision: 2, items: [{ ...rules[0], color: '#123456' }, rules[1]] };
  await n.reconcile(); assert.equal(posts, 1); assert.equal(n.pending, null); assert(!n.dirty); assert.equal(n.draft[0].color, '#123456');
}
{
  const n = node(); let release; n.request = async () => new Promise(resolve => release = resolve); const pending = n.load();
  n.cancelRead(); n.project = 'other'; n.snapshot = null; release({ projectId: project, revision: 1, items: rules }); await pending; assert.equal(n.snapshot, null);
}
console.log('PASS status order/colors: immutable stable sort, contrast>=4.5, new-first rebase, retained draft/error, lost ACK receipt-only reconciliation, late-project response. Not browser proof.');
