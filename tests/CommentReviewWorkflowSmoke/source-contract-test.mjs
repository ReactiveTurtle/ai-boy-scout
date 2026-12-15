import assert from 'node:assert/strict';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { readFile } from 'node:fs/promises';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const { build } = await import(pathToFileURL(resolve('src/TodoGraph.WebApp/node_modules/esbuild/lib/main.js')));
const bundle = await build({ stdin: { contents: `export * from './src/TodoGraph.WebApp/src/app/shared/plugins/remarks/remark-source-projection.ts'; export * from './src/TodoGraph.WebApp/src/app/shared/plugins/remarks/remark-source-connection.ts';`, resolveDir: resolve('.') }, bundle: true, write: false, format: 'esm', platform: 'node' });
const { remarkSourceProjection, RemarkSourceConnection } = await import('data:text/javascript;base64,' + Buffer.from(bundle.outputFiles[0].text).toString('base64'));
const sdk = await readFile('src/Plugins/UI/sdk.mjs', 'utf8'), contract = await readFile('src/TodoGraph.WebApp/src/app/shared/plugins/remarks/remark-source.interface.ts', 'utf8');
assert.equal(sdk.match(/export const remarkSourceChanged = '([^']+)'/)?.[1], 'pluginremarkschange');
assert.equal(contract.match(/export const remarkSourceChanged = '([^']+)'/)?.[1], 'pluginremarkschange', 'The public plugin SDK and host subscribe to the same stable event');
const scope = { projectId: 'project-a', directory: 'C:/work/a', epoch: 3 };
const row = { key: 'subscription:discussion', createdAt: '2026-11-25T12:00:00Z', text: '<img onerror=attack()>\nFull comment, not HTML.', format: 'markdown',
  author: 'Reviewer', path: 'example.ts', lineLabel: 'L17–18', closedLocally: false, status: { label: 'Открыто', tone: 'neutral' },
  externalStatus: 'GitLab: закрыто', hasAnalysis: false, code: { state: 'ready', path: 'old/example.ts', text: 'const first = 1;\nconst second = 2;', firstLine: 17 } };
const snapshot = { scope, loaded: true, loading: false, error: null, updatedAt: '2026-11-25T12:01:00Z', items: [row], hasMore: false };
const parse = value => remarkSourceProjection(value, scope);
assert.deepEqual(parse(snapshot), snapshot);
assert.notEqual(parse(snapshot).items[0], row, 'The host owns its copied read projection');
assert.equal(parse({ ...snapshot, scope: { ...scope, projectId: 'project-b' } }), null);
assert.equal(parse({ ...snapshot, scope: { ...scope, directory: 'C:/work/b' } }), null);
assert.equal(parse({ ...snapshot, scope: { ...scope, epoch: 2 } }), null);
const extra = parse({ ...snapshot, pluginId: 'fake-owner', command: { method: 'POST' }, items: [{ ...row, html: '<script>attack()</script>', command: { action: 'resolve' } }] });
assert.deepEqual(extra, snapshot, 'Unknown identity/commands/HTML are not forwarded into the host view');
assert.equal(extra.items[0].closedLocally, false, 'Remote closure is not local closure');
assert.equal(extra.items[0].text, row.text, 'Unsafe-looking and multiline source remain exact text');
for (const bad of [
  { ...snapshot, items: [row, row] },
  { ...snapshot, items: [{ ...row, createdAt: 'yesterday' }] },
  { ...snapshot, items: [{ ...row, closedLocally: 'true' }] },
  { ...snapshot, items: [{ ...row, status: { label: 'x', tone: 'arbitrary-css' } }] },
  { ...snapshot, items: [{ ...row, status: { label: 'x', tone: { toString: () => 'neutral' } } }] },
  { ...snapshot, items: [{ ...row, code: { ...row.code, firstLine: 0 } }] },
  { ...snapshot, items: [{ ...row, text: 'bad\0text' }] },
  { ...snapshot, loaded: false },
  { ...snapshot, updatedAt: null },
]) assert.throws(() => parse(bad));
assert.deepEqual(parse({ ...snapshot, loaded: false, loading: true, updatedAt: null, items: [] }).items, []);
const failedRead = parse({ ...snapshot, loading: false, error: 'Read failed' });
assert.deepEqual(failedRead.items, snapshot.items);
assert.equal(failedRead.updatedAt, snapshot.updatedAt, 'Read failure retains the confirmed data/time');

// A bounded DOM/lifecycle double; real custom elements/Chrome remain integration checks.
class Element extends EventTarget {
  isConnected = false;
  removed = 0;
  contains() { return false; }
  remove() { this.removed++; this.isConnected = false; }
}
globalThis.HTMLElement = Element;
const source = new Element(); source.isConnected = true; source.context = scope;
let current = snapshot, calls = 0, panels = 0, release;
source.readRemarks = () => current;
source.refreshRemarks = async () => { calls++; await new Promise(resolve => release = resolve); };
source.createRemarkPanel = () => { panels++; return new Element(); };
const updates = [], connection = new RemarkSourceConnection('actual-contribution:element', scope, source, read => updates.push(read));
connection.connect(); connection.connect();
assert.equal(connection.splitPresentation, false);
assert.equal(connection.createPanel(row.key, 'answer'), null, 'Legacy factories do not receive unsupported split panel kinds');
assert.equal(panels, 0);
assert.equal(updates.length, 1, 'Connect is idempotent');
assert.equal(connection.sourceId, 'actual-contribution:element');
assert.equal(connection.createPanel('foreign-key', 'discussion'), null);
assert.equal(panels, 0, 'Unknown keys cannot reach source rendering');
const panel = connection.createPanel(row.key, 'discussion');
assert(panel); connection.releasePanel(panel); connection.releasePanel(panel);
assert.equal(panel.removed, 1, 'Released panels leave the managed set');
current = { ...snapshot, items: [row, row] }; source.dispatchEvent(new Event('pluginremarkschange'));
assert(updates.at(-1).error); assert.deepEqual(updates.at(-1).snapshot, snapshot, 'Malformed update keeps the prior confirmed projection');
const beforeLate = updates.length;
current = { ...snapshot, scope: { ...scope, epoch: 2 } }; source.dispatchEvent(new Event('pluginremarkschange'));
assert.equal(updates.length, beforeLate, 'Late scope snapshot cannot replace current state');
current = snapshot;
source.context = { ...scope, projectId: 'other-project' }; source.dispatchEvent(new Event('pluginremarkschange'));
assert.equal(updates.length, beforeLate, 'A contribution moved to another project is fenced');
assert.equal(connection.createPanel(row.key, 'discussion'), null);
source.context = scope;
source.dispatchEvent(new Event('pluginremarkschange'));
const attached = connection.createPanel(row.key, 'context'); attached.isConnected = true;
const pending = connection.refresh(); await connection.refresh();
assert.equal(calls, 1, 'Duplicate refresh is not submitted');
const beforeDispose = updates.length;
connection.dispose(); connection.dispose();
assert.equal(attached.removed, 1, 'Disposal detaches managed source panels');
release(); await pending; source.dispatchEvent(new Event('pluginremarkschange'));
assert.equal(updates.length, beforeDispose, 'Disposed connection ignores both late completion and events');
assert.equal(connection.createPanel(row.key, 'context'), null);
await connection.refresh(); assert.equal(calls, 1);
const splitSource = new Element(); splitSource.context = scope; splitSource.isConnected = true;
splitSource.readRemarks = () => snapshot; splitSource.refreshRemarks = () => {};
splitSource.createRemarkPanel = () => { throw new Error('Split rendering must not call the legacy factory'); };
const answerPanel = new Element(), actionsPanel = new Element(), factoryCalls = [];
splitSource.createRemarkCardPanel = (key, kind) => { factoryCalls.push({ key, kind }); return kind === 'answer' ? answerPanel : actionsPanel; };
const splitUpdates = [], split = new RemarkSourceConnection('split-source', scope, splitSource, read => splitUpdates.push(read)); split.connect();
assert.equal(split.splitPresentation, true);
assert.equal(split.createPanel('foreign-key', 'answer'), null); assert.deepEqual(factoryCalls, []);
assert.equal(split.createPanel(row.key, 'answer'), answerPanel);
assert.equal(split.createPanel(row.key, 'actions'), actionsPanel);
assert.equal(split.createPanel(row.key, 'answer'), null, 'A source cannot return an already managed panel for another attachment');
assert(splitUpdates.at(-1).error);
splitSource.createRemarkCardPanel = () => { const wrapper = new Element(); wrapper.contains = node => node === answerPanel; return wrapper; };
assert.equal(split.createPanel(row.key, 'actions'), null, 'Split panels must not wrap or steal another managed panel');
splitSource.context = { ...scope, epoch: 4 };
const callsBeforeLate = factoryCalls.length; assert.equal(split.createPanel(row.key, 'actions'), null); assert.equal(factoryCalls.length, callsBeforeLate);
splitSource.context = scope; split.dispose();
assert.equal(answerPanel.removed, 1); assert.equal(actionsPanel.removed, 1);
assert.equal(split.createPanel(row.key, 'answer'), null);
console.log('PASS source contract: exact read projection, scope/epoch, no commands/identity, separate remote closure, whole-update rejection, managed panels/refresh/disposal. DOM double only; Chrome integration is separate.');
