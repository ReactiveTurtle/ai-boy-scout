import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { webcrypto } from 'node:crypto';
import { importBoardIntent } from '../../src/Plugins/Tasks/Web/board-intents.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const values = new Map();
globalThis.sessionStorage = { getItem: key => values.get(key) ?? null, setItem: (key, value) => values.set(key, value), removeItem: key => values.delete(key) };
globalThis.document = { createElement: () => ({ replaceChildren() {} }) };
globalThis.crypto ??= webcrypto;
const project = '11111111-1111-1111-1111-111111111111', other = '22222222-2222-2222-2222-222222222222';
const pending = { path: `/api/plugins/tasks/projects/${project}/jira/monitor/reply`, body: { requestId: other, expectedRevision: 7, decisionId: 1183074, optionId: 'retry' } };
sessionStorage.setItem('old', JSON.stringify(pending)); sessionStorage.setItem('old:draft', JSON.stringify({ revision: 1, rules: [] }));
importBoardIntent('board', 'old', new Map([[pending.path, '/api/plugins/tasks/board/jira/monitor/reply']]));
assert.deepEqual(JSON.parse(sessionStorage.getItem('board')), { ...pending, originalPath: pending.path, path: '/api/plugins/tasks/board/jira/monitor/reply' });
assert.deepEqual(JSON.parse(sessionStorage.getItem('old')), pending, 'Original intent/address changed');
sessionStorage.removeItem('board'); importBoardIntent('board', 'old', new Map()); assert.equal(sessionStorage.getItem('board'), null, 'Retired pending was resurrected');
sessionStorage.setItem('foreign', JSON.stringify({ ...pending, path: `/api/plugins/tasks/projects/${other}/jira/monitor/reply` }));
assert.throws(() => importBoardIntent('foreign-board', 'foreign', new Map([[pending.path, '/board']]))); assert.equal(sessionStorage.getItem('foreign-board'), null);
class Widget {
  static styles = []; constructor() { this.isConnected = true; this.context = {}; this.updateComplete = Promise.resolve(); this.busy = false; this.pending = null; this.localName = 'tg-jira-worktree'; this.dialog = { open: false, close() { this.open = false; }, showModal() { this.open = true; } }; this.renderRoot = { querySelector: () => this.dialog }; }
  get key() { return `todograph:plugin-intent:v1:tasks:${this.localName}:${this.projectId}:`; }
  url(path) { return `/api/plugins/tasks/projects/${this.projectId}/${path}`; }
  disconnectedCallback() {} dispatchEvent() {}
}
const raw = (await readFile('src/Plugins/Tasks/Web/jira-worktree.mjs', 'utf8')).replace(/^import .*;\r?$/gm, '').replace(/^customElements\.define.*;\r?$/gm, '');
const Worktree = new Function('PluginWidget', 'html', 'nothing', 'icon', 'uiButton', 'css', 'unsafeCSS', 'styles', 'ContributionSlotController', 'importBoardIntent', raw + '\nreturn JiraWorktree;')(
  Widget, () => '', '', () => '', () => '', () => '', value => value, '', class {}, importBoardIntent);
values.clear(); const node = new Worktree(); node.global = true; node.row = { issue: { id: '9001', key: 'MONITOR-9001' }, worktreeRevision: 0 }; node.request = () => { throw new Error('List mount must not fetch projects or Git'); };
node.updated(); assert.equal(node.project, ''); assert.equal(node.mode, '');
const calls = []; node.request = async path => { calls.push(path); return [{ id: project, name: 'Repository' }]; };
await node.open('link'); assert.deepEqual(calls, ['/api/projects']); assert.equal(node.mode, 'project'); assert.equal(node.project, '');
node.projectChoice = project; node.request = async path => { calls.push(path); return { loaded: true, items: [] }; };
await node.continueProject(); await Promise.resolve(); assert.equal(node.project, project); assert.equal(node.mode, 'link'); assert.equal(calls.at(-1), `/api/plugins/tasks/projects/${project}/worktrees`);
const delayed = Promise.withResolvers(); node.reading = false; node.catalog = null; node.request = async () => delayed.promise;
const reading = node.loadCatalog(); node.cancelRead(); node.project = other; node.reading = false; delayed.resolve({ loaded: true, items: [{ directory: 'old-project-path' }] }); await reading;
assert.equal(node.catalog, null, 'Late catalog crossed selected project');
values.clear(); const legacy = new Worktree(); legacy.global = true; legacy.legacyProject = project; legacy.row = { issue: { id: '9001', key: 'MONITOR-9001' }, worktreeRevision: 0 };
const linkIntent = { path: `/api/plugins/tasks/projects/${project}/jira/issues/9001/worktree`, kind: 'link', body: { requestId: other, expectedRevision: 0, worktree: null } };
sessionStorage.setItem(`todograph:plugin-intent:v1:tasks:tg-jira-worktree:${project}::9001`, JSON.stringify(linkIntent));
sessionStorage.setItem(`todograph:plugin-intent:v1:tasks:tg-jira-worktree:${project}::9001:draft`, JSON.stringify({ selected: '', expectedRevision: 0 }));
let reads = 0; legacy.request = async (path, init) => { assert(!init?.method); reads++; const error = new Error('Not found'); error.status = 404; throw error; };
legacy.updated(); await Promise.resolve(); await Promise.resolve(); assert.equal(legacy.project, project); assert.equal(legacy.pending.body.requestId, other); assert.equal(legacy.pending.path, linkIntent.path); assert.equal(reads, 1, 'Import should only read original receipt');
console.log('PASS board browser-state migration: exact address provenance, one-time import, no auto replay, lazy native project selection, late catalog guard, legacy native receipt-only recovery. Lit doubles, not Chrome proof.');
