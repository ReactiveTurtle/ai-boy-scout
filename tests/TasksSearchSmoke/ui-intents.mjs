import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const entries = new Map(), storage = new Map(), buttons = [];
class Widget {
  static styles = []; static properties = {};
  constructor() { this.context = {}; this.isConnected = true; this.pending = null; this.busy = false; this.events = []; }
  dispatchEvent(event) { this.events.push(event); this.listener?.(event); return true; }
  get key() { return 'fixture:' + this.projectId; }
  url(path) { return `/api/plugins/tasks/projects/${this.projectId}/${path}`; }
}
const text = value => Array.isArray(value) ? value.map(text).join('') : value == null ? '' : String(value);
const sandbox = { PluginWidget: Widget, css: () => '', unsafeCSS: value => value, styles: '', html: (strings, ...values) => strings.reduce((all, part, index) => all + part + text(values[index]), ''), nothing: null,
  icon: () => '', uiButton: options => { buttons.push(options); return options.label; }, crypto, AbortController, AbortSignal, CustomEvent, setTimeout, clearTimeout,
  sessionStorage: { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value), removeItem: key => storage.delete(key) },
  customElements: { define: (id, value) => entries.set(id, value) }, document: { createElement: () => ({ replaceChildren() {} }) } };
for (const path of ['src/Plugins/Tasks/Web/worktree-search.mjs', 'src/Plugins/Tasks/Web/jira-worktree.mjs']) {
  const source = (await readFile(path, 'utf8')).replace(/^import .*;\r?\n/gm, '').replace(/^export /gm, '');
  const context = vm.createContext({ ...sandbox }); vm.runInContext(source, context, { filename: path });
  if (path.includes('/worktree-search.')) for (const name of ['searchStateLabel', 'searchDecisionView', 'searchIsActive']) sandbox[name] = vm.runInContext(name, context);
}
const Search = entries.get('tg-worktree-search'), Worktree = entries.get('tg-jira-worktree');
const make = () => { const node = new Search(); node.project = 'project-a'; node.row = { issue: { id: '1' } }; node.load = async () => { clearTimeout(node.timer); }; return node; };
const rejected = make(); rejected.request = async () => { const error = new Error('Profile changed'); error.status = 409; throw error; };
await rejected.send('start', rejected.path, { model: 'fixture/model', expectedRevision: 0 });
assert.equal(rejected.pending, null); assert.equal(storage.has(rejected.key), false); assert.match(rejected.error, /Исправьте условия/);
const uncertain = make(), submitted = []; let fail = true;
uncertain.request = async (path, init) => { const body = JSON.parse(init.body); submitted.push({ path, body }); if (fail) throw new Error('Lost ACK'); return { search: { requestId: body.requestId, projectId: uncertain.project, issueId: '1' } }; };
await uncertain.send('start', uncertain.path, { model: 'fixture/model', expectedRevision: 0 });
assert(uncertain.pending); const original = uncertain.pending.body.requestId; fail = false;
await uncertain.send('', '', {}, true); assert.equal(submitted.length, 2); assert.equal(submitted[1].body.requestId, original); assert.equal(uncertain.pending, null); assert.equal(uncertain.error, '');
const late = make(); let acknowledge; late.request = () => new Promise(resolve => acknowledge = resolve);
const pending = late.send('start', late.path, { model: 'fixture/model', expectedRevision: 0 }); const id = late.pending.body.requestId;
late.project = 'project-b'; late.stop(); acknowledge({ search: { requestId: id, projectId: 'project-a', issueId: '1' } }); await pending;
assert.equal(late.result, null);
const parent = new Worktree(); parent.global = true; parent.creation = { state: 'Running' }; let picked;
parent.selectProject = async mode => picked = mode; await parent.open('search'); assert.equal(picked, 'search');
const owner = new Worktree(); owner.global = true; owner.project = 'project-a'; owner.row = { issue: { id: '1' }, worktreeRevision: 0 }; owner.updateComplete = Promise.resolve();
const dialog = { open: false, modal: false, closes: 0, show() { this.open = true; }, showModal() { this.open = true; this.modal = true; }, close() { this.open = false; this.closes++; } };
let focused = 0; owner.renderRoot = { querySelector: selector => selector === 'dialog' ? dialog : selector === '.search-launch' ? { focus: () => focused++ } : null };
await owner.open('search', true); assert.equal(dialog.modal, false); assert.equal(dialog.open, false); assert.equal(owner.searchHidden, false); assert.equal(owner.searchForm, true);
const delayed = make(); let completePost; delayed.listener = event => owner.searchProgress(event);
delayed.request = (path, init) => { assert.equal(dialog.open, false, 'Form waited for the POST acknowledgement'); assert(JSON.parse(storage.get(delayed.key)).body.requestId); return new Promise(resolve => completePost = resolve); };
const delayedSend = delayed.send('start', delayed.path, { model: 'fixture/model', expectedRevision: 0 });
assert.equal(owner.localSearch.state, 'Submitting'); assert.equal(owner.mode, 'search'); assert(focused > 0);
assert.equal(owner.searchHidden, true); assert.equal(owner.searchForm, false, 'Submitted form stayed visible');
assert.equal(delayed.events.filter(event => event.detail.background).length, 1);
const delayedId = delayed.pending.body.requestId;
completePost({ search: { requestId: delayedId, projectId: 'project-a', issueId: '1', state: 'Queued', candidates: [] } }); await delayedSend;
assert.equal(owner.localSearch.state, 'Queued'); assert.equal(owner.searchBusy, false); assert.equal(dialog.open, false);

const reconciled = make(); reconciled.load = Search.prototype.load; let loseAck; let postCount = 0;
reconciled.request = async (path, init = {}) => {
  if (init.method === 'POST') { postCount++; return new Promise((_, reject) => loseAck = reject); }
  return { search: { requestId: reconciled.pending?.body.requestId ?? reconciled.confirmedRequestId, projectId: 'project-a', issueId: '1', state: 'Queued', candidates: [] } };
};
const uncertainSend = reconciled.send('start', reconciled.path, { model: 'fixture/model', expectedRevision: 0 });
await reconciled.load(); assert.equal(reconciled.pending, null); loseAck(new Error('Lost original ACK after confirmed GET')); await uncertainSend;
assert.equal(reconciled.error, ''); assert.equal(reconciled.result.state, 'Queued'); assert.equal(postCount, 1); reconciled.stop();
const old = make(); const oldId = crypto.randomUUID(), newerId = crypto.randomUUID(); old.pending = { body: { requestId: oldId } };
storage.set(old.key, JSON.stringify({ body: { requestId: newerId } })); old.clearPending(old.key, oldId);
assert.equal(JSON.parse(storage.get(old.key)).body.requestId, newerId, 'Late ACK deleted a newer intent'); storage.clear();
const resultOnly = make(); resultOnly.loaded = true;
resultOnly.result = { requestId: crypto.randomUUID(), projectId: 'project-a', issueId: '1', pluginId: 'git-worktrees', state: 'Completed', expectedRevision: 0, candidates: [{ directory: 'fixture-candidate-directory', branch: 'fixture-branch', reason: 'fixture-candidate-reason' }] };
resultOnly.form = false; buttons.length = 0; let markup = resultOnly.render(); assert(markup.includes('fixture-candidate-directory') && markup.includes('fixture-candidate-reason'));
assert(!markup.includes('<tg-ai-profile') && !markup.includes('Без чтения файлов') && !markup.includes('Найти кандидатов'), 'Result repeated new-search settings');
assert.equal(resultOnly.events.length, 0, 'Rendering linked a candidate automatically');
const bind = buttons.find(button => button.label === 'Привязать'); assert.equal(!!bind.disabled, false); bind.onClick();
assert.equal(resultOnly.events[0].detail.expectedRevision, 0); assert.equal(resultOnly.events[0].detail.worktree.directory, 'fixture-candidate-directory');
resultOnly.row.worktreeRevision = 1; buttons.length = 0; resultOnly.render(); assert(buttons.find(button => button.label === 'Привязать').disabled, 'Changed revision allowed stale Bind');
resultOnly.form = true; markup = resultOnly.render(); assert(markup.includes('<tg-ai-profile')); assert(!markup.includes('fixture-candidate-directory'), 'New search mixed with old candidates');
owner.row.issue.key = 'TASK-1'; owner.searchHidden = false; owner.searchForm = false; owner.renderRoot.querySelector = selector => selector === 'dialog' ? dialog : null;
markup = owner.render(); assert.equal(markup.split('<tg-worktree-search').length - 1, 1); assert(!markup.slice(markup.indexOf('<dialog')).includes('<tg-worktree-search'), 'Search still rendered inside a dialog');
let mounted; const mountedChild = { updateComplete: new Promise(resolve => mounted = resolve) };
owner.renderRoot.querySelector = () => mountedChild;
let opened = false; const opening = owner.openSearchState({ projectId: 'project-a' }).then(() => opened = true);
await Promise.resolve(); await Promise.resolve(); assert.equal(opened, false, 'Command raced child scope initialization'); mounted(); await opening; assert(opened); assert.equal(owner.searchForm, false);
console.log('PASS production UI intent/render methods: inline-only search, result without profile, form without old candidates, mount fence, close-before-POST/progress/original UUID/read reconciliation/late ACK fencing/known rejection/late scope. DOM-double only, not visual/browser proof.');
