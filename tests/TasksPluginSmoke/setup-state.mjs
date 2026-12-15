import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';
import { webcrypto } from 'node:crypto';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const classes = new Map(), storage = new Map(), writes = [];
const memory = { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value), removeItem: key => storage.delete(key) };
class Widget { constructor() { this.isConnected = true; this.context = {}; } url(path) { return `/api/plugins/tasks/projects/${this.projectId}/${path}`; } disconnectedCallback() {} }
const context = vm.createContext({ console, crypto: webcrypto, TextEncoder, AbortController, CustomEvent: class { constructor(type, options) { this.type = type; Object.assign(this, options); } },
  PluginWidget: Widget, html: () => '', css: () => '', unsafeCSS: value => value, styles: '', repeat: () => '', icon: () => '', nothing: '',
  localStorage: memory, sessionStorage: memory, confirm: () => true, customElements: { define: (name, value) => classes.set(name, value) } });
for (const path of ['src/Plugins/Tasks/Web/main.mjs', 'src/Plugins/Tasks/Web/source.mjs']) {
  const source = (await readFile(path, 'utf8')).replace(/^import .*;\r?\n/gm, '');
  vm.runInContext(`{${source}\n}`, context, { filename: path });
}
const Tasks = classes.get('tg-tasks'), Source = classes.get('tg-jira-source');
const project = '11111111-1111-1111-1111-111111111111';
const jira = { revision: 0, baseUrl: 'https://jira.example.test', tokenConfigured: true, canStoreToken: true, setupCompleted: false, sourceUrl: null };
function main() { const node = new Tasks(); node.view = 'jira'; node.jira = { ...jira }; node.baseDraft = jira.baseUrl; node.request = async () => ({ connected: true, revision: node.jira.revision }); return node; }
const deferred = () => { let resolve; const promise = new Promise(done => resolve = done); return { promise, resolve }; };

{
  const node = new Tasks(); node.selectedProject = project; assert.equal(node.view, 'initial');
  node.request = async () => ({ ...jira }); await node.loadArea('jira'); assert.equal(node.view, 'jira');
  const configured = new Tasks(); configured.selectedProject = project;
  configured.request = async () => ({ ...jira, setupCompleted: true, sourceUrl: jira.baseUrl + '/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451' });
  await configured.loadArea('jira'); assert.equal(configured.view, 'tasks', 'Returning configured project must default to tasks');
  configured.setView('settings'); assert.equal(configured.view, 'settings'); configured.tokenDraft = 'unsaved-replacement'; configured.setView('settings'); assert.equal(configured.tokenDraft, 'unsaved-replacement');
  configured.openSettings('statuses'); assert.equal(configured.settingsSection, 'statuses'); assert.equal(configured.view, 'settings');
  assert.equal(configured.tokenDraft, 'unsaved-replacement', 'Changing settings section must preserve input');
  configured.openSettings('connection'); assert.equal(configured.settingsSection, 'connection');
  const failed = new Tasks(); failed.selectedProject = project; failed.request = async () => { throw new Error('Settings unavailable'); };
  await failed.loadArea('jira'); assert.equal(failed.view, 'initial'); assert.equal(failed.jira, null, 'Failed settings read must not infer initial/complete state');
}

{
  const node = main(); assert.equal(node.view, 'jira'); node.setView('source'); assert.equal(node.view, 'jira');
  node.setView('tasks'); assert.equal(node.view, 'tasks', 'Local tasks cannot require Jira'); node.setView('jira');
  node.request = async (path, options) => { writes.push({ path, method: options?.method }); return { connected: true, revision: 0 }; };
  await node.continueSetup(); assert.equal(node.view, 'source'); assert.equal(writes.length, 1); assert(writes[0].path.endsWith('/jira/check'), 'Configured token was saved/re-entered unnecessarily');
}
{
  const node = main(); node.jiraDirty = true; node.tokenDraft = 'owned-fake-token'; let revision = 0; const paths = [];
  node.request = async (path, options) => {
    paths.push(path.split('/').slice(-2).join('/'));
    if (path.endsWith('/jira/check')) return { connected: true, revision };
    if (options?.method === 'POST') { revision++; return { requestId: JSON.parse(options.body).requestId, state: 'Completed', settingsRevision: revision }; }
    return { ...jira, revision };
  };
  await node.continueSetup(); assert.equal(node.view, 'source'); assert.equal(node.tokenDraft, ''); assert(!node.jiraDirty);
  assert.equal(paths.join(','), 'board/jira,board/jira,jira/check'); assert(![...storage.values()].join('').includes('owned-fake-token'));
}
{
  const node = main(); node.view = 'source'; const url = jira.baseUrl + '/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451';
  node.request = async (path, options) => options?.method === 'POST' ? { requestId: JSON.parse(options.body).requestId, state: 'Completed', settingsRevision: 1 } : { ...jira, revision: 1, setupCompleted: true, sourceUrl: url };
  await node.finishSetup({ detail: { global: true, sourceUrl: url, connectionRevision: 0 } }); assert.equal(node.view, 'tasks'); assert(node.jira.setupCompleted); assert.equal(node.jira.sourceUrl, url);
  node.setView('settings'); assert.equal(node.view, 'settings', 'Settings is separate after setup');
}
{
  const node = main(); node.view = 'source'; const url = jira.baseUrl + '/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451'; let postedId;
  node.request = async (_path, options) => { postedId = JSON.parse(options.body).requestId; throw new Error('Lost setup response'); };
  await node.finishSetup({ detail: { global: true, sourceUrl: url, connectionRevision: 0 } }); assert.equal(node.view, 'source'); assert.equal(node.pendingActions.setup.requestId, postedId);
  const restored = main(); restored.view = 'initial'; restored.pendingActions = JSON.parse(memory.getItem(restored.storage() + ':pending'));
  restored.request = async (path, options) => { assert(!options?.method, 'Reload must not re-post setup'); return path.includes('/receipts/') ? { requestId: postedId, state: 'Completed', settingsRevision: 1 } : { ...jira, revision: 1, setupCompleted: true, sourceUrl: url }; };
  await restored.reconcile('setup'); assert.equal(restored.view, 'tasks'); assert(!restored.pendingActions.setup);
}
{
  const node = main(); node.request = async () => { throw new Error('Old project completion must not send'); };
  await node.finishSetup({ detail: { projectId: 'old-project', sourceUrl: 'https://jira.example.test/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451', connectionRevision: 0 } });
  assert(node.errors.setup.includes('Подключение')); assert(!node.pendingActions.setup);
}
{
  const node = main(); node.request = async () => ({ connected: false, revision: 0, message: 'Denied' });
  await node.continueSetup(); assert.equal(node.view, 'jira'); assert.equal(node.connection.connected, false);
  node.pendingActions = { jira: { requestId: 'original-unknown' } }; node.request = async () => { throw new Error('Unknown save must not resend'); };
  await node.continueSetup(); assert.equal(node.view, 'jira');
}
{
  const node = main(), gate = deferred(); let calls = 0;
  node.request = async () => { calls++; return gate.promise; };
  const first = node.continueSetup(); await node.continueSetup(); assert.equal(calls, 1, 'Duplicate continue sent multiple checks');
  node.setView('tasks'); gate.resolve({ connected: true, revision: 0 }); await first;
  assert.equal(node.view, 'tasks', 'Late check redirected independent navigation');
}
{
  const node = main(), gate = deferred(); node.jiraDirty = true; let checked = false;
  node.saveJira = async () => { await gate.promise; node.jiraDirty = false; };
  node.checkJira = async () => { checked = true; };
  const save = node.continueSetup(); node.setView('tasks'); gate.resolve(); await save; assert(!checked, 'Navigation must not start a later Jira check after save');
}
{
  const node = main(), gate = deferred(); node.request = async () => gate.promise;
  const check = node.continueSetup(); node.epoch++; node.connection = null; node.checking = false;
  gate.resolve({ connected: true, revision: 0 }); await check; assert.equal(node.view, 'jira'); assert.equal(node.connection, null, 'Old project validation leaked');
}
{
  const node = main(), gate = deferred(); node.request = async () => gate.promise;
  const check = node.continueSetup(); node.tokenDraft = 'replacement-draft'; node.jiraDirty = true; node.updated(new Map([['tokenDraft', '']]));
  gate.resolve({ connected: true, revision: 0 }); await check; assert.equal(node.view, 'jira'); assert.equal(node.connection, null); assert.equal(node.tokenDraft, 'replacement-draft');
}
{
  const node = new Source(); node.project = project; node.connection = { ...jira }; node.updated();
  const sourceUrl = jira.baseUrl + '/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451'; node.edit(sourceUrl);
  const calls = [];
  node.request = async path => { calls.push(path); return path.includes('/filter?') ? { projectId: project, connectionRevision: 0, sourceUrl, name: 'Owned filter', jql: 'labels = "owned"', observedAt: '2026-12-08T10:00:00Z' } : { projectId: project, connectionRevision: 0, sourceUrl, items: [], startAt: 0, nextStartAt: null, observedAt: '2026-12-08T10:00:01Z' }; };
  await node.preview(); assert.equal(calls.length, 2); assert(node.currentFilter); assert(node.canSave); assert.equal(node.sprints.items.length, 0);
  const old = node.filter; node.request = async () => { throw new Error('Owned failure'); }; await node.preview(); assert.equal(node.filter, old); assert.equal(node.errors.filter, 'Owned failure'); assert(!node.canSave);
  node.edit(sourceUrl + '&invalid=1'); assert(!node.currentFilter); node.project = 'other'; node.updated(); assert.equal(node.sourceUrl, ''); node.project = project; node.updated(); assert.equal(node.sourceUrl, sourceUrl + '&invalid=1');
}
console.log('PASS Tasks setup state: first-run versus configured reload/tasks/settings, completion and unknown receipt recovery, save/check sequence, environment reuse, scope/navigation/edit, source preview/drafts. Not a browser/visual check.');
