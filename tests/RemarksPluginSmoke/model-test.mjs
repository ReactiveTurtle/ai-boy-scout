import assert from 'node:assert/strict';
import { remarkSourceProjection, sameRemarkScope, RemarkSourceConnection, remarkProjectionBudget } from '../../src/Plugins/UI/remark-source.mjs';
import { contributionEntry, normalizeContribution, contributionIdentity, compareContributions } from '../../src/Plugins/UI/contributions.mjs';
import { remarkRows, matchesRemark, remarkCounts, sourcePresentation } from '../../src/Plugins/Remarks/Web/model.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const scope = { projectId: 'project-a', directory: 'C:/fixture/a', epoch: 3 };
const row = { key: 'subscription:discussion', createdAt: '2026-11-25T12:00:00Z', text: '<img onerror=attack()>\nПолный исходный текст.', format: 'markdown',
  author: 'Ревьюер', path: 'исходный/файл.ts', lineLabel: 'L17–18', closedLocally: false, status: { label: 'Открыто', tone: 'neutral' },
  externalStatus: 'Внешний сервис: закрыто', hasAnalysis: false, code: { state: 'ready', path: 'old/example.ts', text: 'const first = 1;\n\nconst second = 2;', firstLine: 17 } };
const snapshot = { scope, loaded: true, loading: false, error: null, updatedAt: '2026-11-25T12:01:00Z', items: [row], hasMore: false };
const parse = value => remarkSourceProjection(value, scope);
assert.deepEqual(parse(snapshot), snapshot);
assert.notEqual(parse(snapshot).items[0], row);
for (const changed of [{ projectId: 'b' }, { directory: 'c:/fixture/a' }, { epoch: 2 }]) assert.equal(parse({ ...snapshot, scope: { ...scope, ...changed } }), null, 'Exact scope, including path case');
assert.equal(sameRemarkScope(scope, { ...scope }), true);
assert.deepEqual(parse({ ...snapshot, pluginId: 'fake', command: { method: 'POST' }, items: [{ ...row, html: '<script/>', commands: [] }] }), snapshot);
assert.equal(parse(snapshot).items[0].closedLocally, false, 'External resolution does not imply local closure');
const long = 'Длинное русское замечание.\n'.repeat(60000);
assert.equal(parse({ ...snapshot, items: [{ ...row, text: long }] }).items[0].text, long, 'Full long text survives without truncation');
for (const invalid of [
  { ...snapshot, items: [row, row] }, { ...snapshot, items: [{ ...row, createdAt: 'вчера' }] },
  { ...snapshot, items: [{ ...row, closedLocally: 'true' }] }, { ...snapshot, items: [{ ...row, format: 'html' }] },
  { ...snapshot, items: [{ ...row, status: { label: 'x', tone: 'arbitrary-css' } }] },
  { ...snapshot, items: [{ ...row, code: { ...row.code, firstLine: 0 } }] }, { ...snapshot, updatedAt: null },
  { ...snapshot, loaded: false }, { ...snapshot, items: [{ ...row, text: 'bad\0text' }] },
  { ...snapshot, presentation: { kind: 'local', icon: 'bad icon' } }, { ...snapshot, presentation: { kind: 'unknown' } },
  { ...snapshot, items: [{ ...row, text: 'x'.repeat(remarkProjectionBudget + 1) }] },
]) assert.throws(() => parse(invalid));
assert.deepEqual(parse({ ...snapshot, presentation: { kind: 'local', label: 'Локальные', tone: 'blue', icon: 'sticky_note_2', html: 'not forwarded' } }).presentation,
  { kind: 'local', label: 'Локальные', tone: 'blue', icon: 'sticky_note_2' });

const origin = 'http://127.0.0.1:1234';
assert.equal(contributionEntry('/api/plugins/fixture/assets/ui/main.js?v=1', 'fixture', origin), origin + '/api/plugins/fixture/assets/ui/main.js?v=1');
for (const entry of ['https://evil.invalid/api/plugins/fixture/assets/main.js', '/api/plugins/other/assets/main.js', '/api/plugins/fixture/assets/../main.js',
  '/api/plugins/fixture/assets/%2e%2e/main.js', '/api/plugins/fixture/assets/a%2fb.js', '/api/plugins/fixture/assets/main.js#x', '/api/plugins/fixture/assets/a\\b.js',
  'data:text/javascript,alert(1)', '//evil.invalid/api/plugins/fixture/assets/main.js']) assert.throws(() => contributionEntry(entry, 'fixture', origin));
const contribution = normalizeContribution({ slot: 'worktree.remarks', entry: '/api/plugins/fixture/assets/main.js', element: 'tg-fixture', order: 10, title: 'Источник' }, 'fixture', 'worktree.remarks', origin);
assert.equal(contribution.id, contributionIdentity(contribution));
const ordered = [{ pluginId: 'z', slot: 'x', element: 'tg-x', order: 0 }, { pluginId: 'a', slot: 'x', element: 'tg-z', order: 10 },
  { pluginId: 'a', slot: 'x', element: 'tg-a', order: 10 }, { pluginId: 'b', slot: 'x', element: 'tg-x', order: 10 }].sort(compareContributions);
assert.deepEqual(ordered.map(value => value.pluginId + ':' + value.element), ['z:tg-x', 'a:tg-a', 'a:tg-z', 'b:tg-x']);
const prefixKeys = [
  { pluginId: 'aa-bb', slot: 'worktree.remarks', element: 'tg-a', order: 10 },
  { pluginId: 'aa', slot: 'worktree.remarks', element: 'tg-z', order: 10 },
  { pluginId: 'aa', slot: 'worktree.panel-extra', element: 'tg-a', order: 10 },
  { pluginId: 'aa', slot: 'worktree.panel', element: 'tg-z', order: 10 },
].sort(compareContributions);
assert.deepEqual(prefixKeys.map(value => [value.pluginId, value.slot, value.element]), [
  ['aa', 'worktree.panel', 'tg-z'], ['aa', 'worktree.panel-extra', 'tg-a'],
  ['aa', 'worktree.remarks', 'tg-z'], ['aa-bb', 'worktree.remarks', 'tg-a'],
], 'Equal-priority keys use ordinal tuple fields, not delimiter-concatenated strings');

// Bounded DOM double for connection ownership/lifetime. Chrome is a separate script.
class Element extends EventTarget {
  isConnected = false; parentNode = null; removed = 0;
  contains() { return false; }
  remove() { this.removed++; this.isConnected = false; }
}
globalThis.HTMLElement = Element;
const source = new Element(); source.isConnected = true; source.context = scope;
let current = snapshot, writes = 0, calls = 0, release;
source.readRemarks = () => current;
source.refreshRemarks = async () => { calls++; await new Promise(resolve => release = resolve); };
source.createRemarkPanel = () => new Element();
source.createRemarkCardPanel = () => new Element();
const updates = [], connection = new RemarkSourceConnection('actual-identity', scope, source, read => updates.push(read));
connection.connect(); connection.connect(); assert.equal(updates.length, 1);
assert.equal(connection.splitPresentation, true);
assert.equal(connection.createPanel('foreign-key', 'answer'), null);
const panel = connection.createPanel(row.key, 'answer'); assert(panel);
source.createRemarkCardPanel = () => panel;
assert.equal(connection.createPanel(row.key, 'actions'), null, 'Panels cannot be reused');
current = { ...snapshot, items: [row, row] }; source.dispatchEvent(new Event('pluginremarkschange'));
assert(updates.at(-1).error); assert.deepEqual(updates.at(-1).snapshot, snapshot);
current = { ...snapshot, loaded: false, items: [], updatedAt: null, error: 'Read failed' }; source.dispatchEvent(new Event('pluginremarkschange'));
assert.deepEqual(updates.at(-1).snapshot.items, snapshot.items); assert.equal(updates.at(-1).snapshot.updatedAt, snapshot.updatedAt);
const beforeLate = updates.length; current = { ...snapshot, scope: { ...scope, epoch: 2 } }; source.dispatchEvent(new Event('pluginremarkschange'));
assert.equal(updates.length, beforeLate);
current = snapshot; const pending = connection.refresh(); await connection.refresh(); assert.equal(calls, 1);
const beforeDispose = updates.length; connection.dispose(); connection.dispose(); release(); await pending;
assert.equal(panel.removed, 1); source.dispatchEvent(new Event('pluginremarkschange')); assert.equal(updates.length, beforeDispose);
assert.equal(connection.createPanel(row.key, 'answer'), null); assert.equal(writes, 0);

const localSource = { id: 'id-local', title: 'Первый', connection: {}, snapshot: { ...snapshot, presentation: { kind: 'local' } } };
const externalSource = { id: 'id-other', title: 'Второй', connection: {}, snapshot: { ...snapshot, items: [{ ...row, key: 'newer', createdAt: '2026-11-26T12:00:00Z' }] } };
const rows = remarkRows([localSource, externalSource]); assert.deepEqual(rows.map(value => value.item.key), ['newer', row.key]);
assert.equal(matchesRemark(rows[1], 'all', false), false); assert.equal(matchesRemark(rows[0], 'open', false), true);
assert.equal(sourcePresentation(externalSource).kind, 'other', 'No kind inferred from ID, title or external status');
const records = [localSource, externalSource].map(value => ({ id: value.id, state: 'ready', error: null })), discovery = { loaded: true, error: null };
assert.deepEqual(remarkCounts(records, [localSource, externalSource], discovery, true), { known: true, total: 2, open: 2, closed: 0 });
assert.equal(remarkCounts([...records, { id: 'disabled', state: 'unavailable' }], [localSource, externalSource], discovery, true).known, false);
console.log('PASS Remarks SDK/models: exact bounded projection, safe entry, ordinal priority, ownership/lifetime, full text, optional local presentation and truthful counts. DOM double only.');
