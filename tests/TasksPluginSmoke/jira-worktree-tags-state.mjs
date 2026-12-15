import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { setImmediate } from 'node:timers/promises';
import vm from 'node:vm';
import { test } from 'node:test';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const modulePath = 'src/Plugins/Tasks/Web/jira-worktree-tags.mjs';
// Same source-module/Lit-double approach as setup-state.mjs; actual tag lifecycle and template.
const source = (await readFile(modulePath, 'utf8')).replace(/^import .*;\r?\n/gm, '');
const events = (await readFile('src/Plugins/Tasks/Web/jira-tag-invalidation.mjs', 'utf8')).replace(/^export /gm, '');
const mutations = (await readFile('src/Plugins/Tasks/Web/jira-worktree.mjs', 'utf8')).replace(/^import .*;\r?\n/gm, '');
const first = '11111111-1111-1111-1111-111111111111', second = '22222222-2222-2222-2222-222222222222';
const path = 'C:/owned/feature-1';
const branch = 'feature/FAKE-42', wallStart = Date.UTC(2026, 11, 14);
const release = row => { row.isConnected = false; row.disconnectedCallback(); };

function fixture() {
  let time = 0, id = 0;
  const timers = new Map(), calls = [], classes = new Map(), window = new EventTarget();
  const document = Object.assign(new EventTarget(), { visibilityState: 'visible' });
  const nothing = Symbol('nothing');
  const channels = new Set(), broadcasts = [];
  class Channel {
    constructor(name) { this.name = name; channels.add(this); }
    postMessage(data) {
      broadcasts.push(data);
      // Exclude the sending object, not its tab. A second channel in the
      // same document receives the broadcast, even when the sender closes.
      for (const peer of channels) if (peer !== this && peer.name === this.name) {
        setImmediate().then(() => { if (channels.has(peer)) peer.onmessage?.({ data }); });
      }
    }
    close() { channels.delete(this); }
  }
  class Clock extends Date { static now() { return wallStart + time; } }
  const seen = (age = 0) => new Date(Clock.now() - age).toISOString();
  const template = (strings, ...values) => String.raw({ raw: strings }, ...values);
  class LitElement {
    connectedCallback() {}
    disconnectedCallback() {}
    requestUpdate() {
      if (this.pending) return;
      this.pending = true;
      queueMicrotask(() => { this.willUpdate(); this.pending = false; });
    }
  }
  const ctx = vm.createContext({ LitElement, PluginWidget: LitElement, html: template, css: template, unsafeCSS: x => x, styles: '', nothing,
    BroadcastChannel: Channel, EventTarget, Event, Date: Clock, sessionStorage: { removeItem() {} },
    document, window, AbortSignal, AbortController, URL, performance: { now: () => time },
    customElements: { get: key => classes.get(key), define: (key, value) => classes.set(key, value) },
    setTimeout: (callback, delay) => { timers.set(++id, { time: time + delay, callback }); return id; },
    clearTimeout: handle => timers.delete(handle),
    fetch: (url, options) => { const result = Promise.withResolvers(); calls.push({ url, options, ...result }); return result.promise; }
  });
  vm.runInContext(events, ctx, { filename: 'jira-tag-invalidation.mjs' });
  vm.runInContext(source, ctx, { filename: modulePath });
  const remote = vm.runInNewContext(events + '\n({ invalidateJiraTags, watchJiraTags })', { BroadcastChannel: Channel, EventTarget, Event });
  const Tags = classes.get('tg-jira-worktree-tags');
  return { calls, window, document, nothing, seen, broadcasts, remote: remote.invalidateJiraTags, remoteWatch: remote.watchJiraTags,
    watch: vm.runInContext('watchJiraTags', ctx), invalidate: vm.runInContext('invalidateJiraTags', ctx),
    worktreeClass() { vm.runInContext(mutations, ctx, { filename: 'jira-worktree.mjs' }); return classes.get('tg-jira-worktree'); },
    row(directory = path, extra = {}) {
      const row = new Tags(); row.context = { projectId: first, epoch: 1, repositoryPath: 'C:/owned', directory,
        tree: { exists: true, path: directory, branch }, worktreeObservedAt: seen(), ...extra };
      row.isConnected = true; row.connectedCallback(); return row;
    },
    tick(ms) {
      const until = time + ms;
      for (;;) {
        const next = [...timers].filter(([, value]) => value.time <= until).sort((a, b) => a[1].time - b[1].time)[0];
        if (!next) break;
        timers.delete(next[0]); time = next[1].time; next[1].callback();
      }
      time = until;
    }
  };
}

for (const state of ['cached', 'in-flight']) {
  test(`unlink invalidates a ${state} retained snapshot while all rows are detached`, async () => {
    const f = fixture(), row = f.row(); await setImmediate();
    const observation = row.context.worktreeObservedAt;
    assert.equal(f.calls.length, 1);
    if (state === 'cached') {
      f.calls[0].resolve(snapshot([link(path)])); await setImmediate(); shown(row);
    } else hidden(f, row);
    release(row); f.tick(100); // Still inside the owned 300 ms retention window.
    f.invalidate(); await setImmediate();
    assert.equal(f.calls.length, 1, 'An idle scope must not issue a GET on invalidation');
    assert.equal(f.calls[0].options.signal.aborted, false, 'Retention window has not evicted the scope');
    if (state === 'in-flight') {
      f.calls[0].resolve(snapshot([link(path)])); await setImmediate(); // Read taken before unlink.
    }
    row.isConnected = true; row.connectedCallback(); await setImmediate();
    assert.equal(row.context.worktreeObservedAt, observation);
    assert.equal(f.calls.length, 1, 'Same observation reattaches before the read throttle expires');
    assert.equal(row.hidden, true, 'An unlinked tag must not reappear after reattachment'); hidden(f, row);
    f.tick(1900); await setImmediate(); assert.equal(f.calls.length, 2);
    f.calls[1].resolve(snapshot([])); await setImmediate(); hidden(f, row);
    release(row); f.tick(300);
  });
}

test('one local delivery and reread; another tab receives exactly one broadcast', async () => {
  const f = fixture(), row = f.row(); await setImmediate();
  let local = 0, remote = 0;
  const stopLocal = f.watch(() => local++), stopRemote = f.remoteWatch(() => remote++);
  try {
    f.calls[0].resolve(snapshot([link(path)])); await setImmediate(); shown(row);
    f.tick(2000); // First invalidation can start its read immediately, so an echo could supersede it.
    f.invalidate();
    assert.equal(local, 1, 'Same-document notification is synchronous'); assert.equal(remote, 0);
    await setImmediate();
    assert.deepEqual({ local, remote }, { local: 1, remote: 1 }, 'No echo through a second channel in the sending document');
    assert.deepEqual(f.broadcasts, ['invalidate']); hidden(f, row); assert.equal(f.calls.length, 2);
    f.calls[1].resolve(snapshot([link(path, 'OWNED-2')])); await setImmediate(); shown(row, 'OWNED-2');
    f.tick(2000); await setImmediate(); assert.equal(f.calls.length, 2, 'No extra read caused by a local echo');
  } finally { stopLocal(); stopRemote(); release(row); f.tick(300); }
});
const link = (directory, key = 'OWNED-1', url = `https://jira.example.test/jira/browse/${key}`, ref = branch) => ({ directory, branch: ref, key, url });
const snapshot = (links, projectId = first, windowsPaths = true) => Response.json({ projectId, windowsPaths, links });
function hidden(f, row) { assert.equal(row.hidden, true); assert.equal(row.render(), f.nothing); }
function shown(row, key = 'OWNED-1') {
  assert.equal(row.hidden, false);
  assert.deepEqual(Array.from(row.render()), [`<a href=https://jira.example.test/jira/browse/${key} target="_blank" rel="noopener noreferrer">Jira · ${key}</a>`]);
}

{
  const f = fixture(), exact = f.row(), same = f.row('c:\\OWNED\\Feature-1\\');
  const detached = f.row(path, { tree: { exists: true, path, branch: null } });
  const neighbours = [f.row(path + '0'), f.row(path + '/child'), f.row('C:/other/feature-1'), f.row('C:/owned/./feature-1'),
    f.row(path, { tree: { exists: true, path, branch: branch.toLowerCase() } }), f.row(path, { tree: { exists: true, path } }),
    f.row(path, { active: false }), f.row(path, { tree: { exists: false, path } }), f.row(path, { tree: { exists: true, path: path + '0' } })];
  await setImmediate();
  assert.equal(f.calls.length, 1);
  const [{ url, options }] = f.calls;
  assert.equal(url, `/api/plugins/tasks/projects/${first}/jira/worktree-tags`);
  assert.equal(options.method ?? 'GET', 'GET'); assert.equal(options.credentials, 'same-origin'); assert.equal(options.redirect, 'error');
  hidden(f, exact);
  f.calls[0].resolve(snapshot([link(path), link(path), link(path, 'BAD-2', 'http://jira.example.test/browse/BAD-2'),
    link(path, 'BAD-3', 'https://jira.example.test/jira/browse/BAD-3?query=1'), link(path, 'bad-4'), link(path, 'DETACHED-2', undefined, null),
    { ...link(path, 'NOREF-3'), branch: undefined }]));
  await setImmediate(); shown(exact); shown(same); shown(detached, 'DETACHED-2'); neighbours.forEach(row => hidden(f, row));
  const lateJoin = f.row(); await setImmediate(); shown(lateJoin); assert.equal(f.calls.length, 1);
  console.log('PASS one project GET, exact Windows matching, link sanitization and shared snapshot');
}

for (const [label, observation] of [['old', f => f.seen(332_858)], ['missing', () => undefined]]) {
  test(`saved tag renders with a ${label} Git observation`, async () => {
    const f = fixture();
    const worktreeObservedAt = observation(f);
    const row = f.row(path, { worktreeObservedAt });
    const other = f.row(path, { worktreeObservedAt, tree: { exists: true, path, branch: branch.toLowerCase() } });
    await setImmediate();
    assert.equal(f.calls.length, 1, 'Exactly one owner GET even without fresh Git evidence');
    hidden(f, row); hidden(f, other);
    f.calls[0].resolve(snapshot([link(path)])); await setImmediate(); shown(row); hidden(f, other);
    release(row); release(other); f.tick(300);
  });
}

test('one revalidation per visible active scope at snapshot TTL; focus respects cooldown', async () => {
  const f = fixture(), a = f.row(), b = f.row(); await setImmediate();
  f.tick(1000); f.calls[0].resolve(snapshot([link(path)])); await setImmediate(); shown(a); shown(b);
  f.tick(999); f.window.dispatchEvent(new Event('focus')); await setImmediate();
  assert.equal(f.calls.length, 1); shown(a);
  f.tick(179_000); await setImmediate(); assert.equal(f.calls.length, 1); shown(a);
  f.tick(1); await setImmediate(); assert.equal(f.calls.length, 2); hidden(f, a); hidden(f, b);
  f.window.dispatchEvent(new Event('focus')); f.window.dispatchEvent(new Event('online'));
  await setImmediate(); assert.equal(f.calls.length, 2, 'No duplicates while revalidation is in flight');
  f.calls[1].resolve(snapshot([])); await setImmediate(); hidden(f, a); hidden(f, b);
  release(a); release(b); f.tick(300);
  f.tick(180_000); await setImmediate(); assert.equal(f.calls.length, 2, 'No revalidation after the final row is detached');
});

test('snapshot expiry while hidden clears the tag without starting a GET', async () => {
  const f = fixture(), row = f.row(); await setImmediate();
  f.calls[0].resolve(snapshot([link(path)])); await setImmediate(); shown(row);
  f.document.visibilityState = 'hidden'; f.document.dispatchEvent(new Event('visibilitychange'));
  f.tick(360_000); f.window.dispatchEvent(new Event('online')); await setImmediate();
  assert.equal(f.calls.length, 1); hidden(f, row);
  f.document.visibilityState = 'visible'; f.document.dispatchEvent(new Event('visibilitychange'));
  await setImmediate(); assert.equal(f.calls.length, 2);
  f.calls[1].resolve(Response.json({}, { status: 503 })); await setImmediate(); hidden(f, row);
  f.tick(360_000); await setImmediate(); assert.equal(f.calls.length, 2, 'Failed revalidation has no automatic retry');
  release(row); f.tick(300);
});

{
  const f = fixture(), row = f.row(), other = f.row(path, { projectId: second }); await setImmediate();
  assert.equal(f.calls.length, 2);
  f.calls[0].resolve(snapshot([link(path)])); await setImmediate(); shown(row);
  f.invalidate(); await setImmediate(); hidden(f, row);
  f.calls[1].resolve(snapshot([link(path)], second)); await setImmediate(); hidden(f, other);
  f.tick(2000); await setImmediate(); assert.equal(f.calls.length, 4);
  for (const request of f.calls.slice(2)) request.resolve(snapshot([link(path)], request.url.includes(second) ? second : first));
  await setImmediate(); shown(row); shown(other);
  f.remote(); await setImmediate(); hidden(f, row); hidden(f, other);
  assert.deepEqual(f.broadcasts, ['invalidate', 'invalidate']);
  f.tick(2000); await setImmediate(); assert.equal(f.calls.length, 6);
  for (const request of f.calls.slice(4)) request.resolve(snapshot([], request.url.includes(second) ? second : first));
  await setImmediate(); hidden(f, row); hidden(f, other);
  console.log('PASS same-document and simulated cross-tab invalidation fences a pending GET, with one refreshed GET per project');
}

{
  const f = fixture(), row = f.row(); await setImmediate(); f.calls[0].resolve(snapshot([link(path)])); await setImmediate();
  const Worktree = f.worktreeClass();
  // Address the actual receipt handler with an owned, detached widget (no UI callbacks needed).
  const widget = Object.assign(Object.create(Worktree.prototype), { row: { issue: { id: '9101' } }, url: x => x });
  const receipt = { requestId: 'original', state: 'Completed', jiraWorktree: { issueId: '9101' } };
  for (const bad of [{ ...receipt, requestId: 'other' }, { ...receipt, state: 'Rejected' }, { ...receipt, jiraWorktree: { issueId: 'other' } }]) {
    widget.pending = { kind: 'link', body: { requestId: 'original' } }; widget.request = async () => bad;
    await widget.reconcileLink(); shown(row); assert.equal(f.broadcasts.length, 0);
  }
  widget.request = async () => receipt;
  await widget.reconcileLink(); await setImmediate(); hidden(f, row); assert.deepEqual(f.broadcasts, ['invalidate']);
  console.log('PASS actual link receipt handler invalidates only on matching completed receipt');
}
{
  const f = fixture(), exact = f.row('/owned/feature-1'), differentCase = f.row('/Owned/feature-1');
  await setImmediate(); f.calls[0].resolve(snapshot([link('/owned/feature-1')], first, false));
  await setImmediate(); shown(exact); hidden(f, differentCase);
  console.log('PASS POSIX case-sensitive path matching');
}
for (const outcome of [Response.json({}, { status: 403 }), Response.json({}, { status: 404 }), Response.json({}, { status: 503 }),
  snapshot([link(path)], second), new Response('not json'), new Response('{', { headers: { 'Content-Type': 'application/json' } }), new TypeError('Fixture offline')]) {
  const f = fixture(), row = f.row(); await setImmediate();
  if (outcome instanceof Error) f.calls[0].reject(outcome); else f.calls[0].resolve(outcome);
  await setImmediate(); hidden(f, row);
  f.tick(10_000); await setImmediate(); assert.equal(f.calls.length, 1, 'No automatic retry for a failed read');
}
console.log('PASS disabled, missing, failed, malformed, and cross-project responses are silent');

{
  const f = fixture(), row = f.row(); await setImmediate();
  row.context = { ...row.context, projectId: second, epoch: 2 }; row.requestUpdate(); await setImmediate();
  assert.equal(f.calls.length, 2); assert(f.calls[1].url.includes(`/${second}/`)); hidden(f, row);
  f.calls[0].resolve(snapshot([link(path)])); await setImmediate(); hidden(f, row);
  release(row); f.tick(300); assert.equal(f.calls[1].options.signal.aborted, true);
  f.calls[1].resolve(snapshot([link(path)], second)); await setImmediate();
  row.isConnected = true; row.connectedCallback(); await setImmediate();
  assert.equal(f.calls.length, 3); hidden(f, row);
  f.calls[2].resolve(snapshot([link(path)], second)); await setImmediate(); shown(row);
  console.log('PASS context-switch fence, final-row abort, and fresh read on reconnect');
}
