import assert from 'node:assert/strict';
import { setImmediate, setTimeout } from 'node:timers/promises';
import { test } from 'node:test';
import { ContributionSlotController } from '../../src/Plugins/UI/contributions.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');

const tags = 'repository.row-tags', actions = 'repository.row-actions', toolbar = 'worktree.toolbar';
const origin = 'http://127.0.0.1:1234';
const context = { projectId: 'owned-project', directory: 'C:/owned-tree', epoch: 1 };
const bad = 'optional-provider', unknown = 'unknown-provider', independent = 'independent-provider';
const declaration = (id, slot, element, extra = {}) => ({
  slot, element, order: 0, entry: `/api/plugins/${id}/assets/${element}.js`, ...extra
});
const optional = declaration(bad, tags, 'tg-optional-tag', { optionalInformation: true });
const exact = declaration(bad, actions, 'tg-selected-action');
const sibling = declaration(bad, actions, 'tg-sibling-action');
const unknownTag = declaration(unknown, tags, 'tg-unknown-tag');
const rowAction = declaration(independent, actions, 'tg-independent-action');
const tool = declaration(independent, toolbar, 'tg-independent-tool');

class Element {
  isConnected = false;
  append(node) { node.isConnected = this.isConnected; }
  remove() { this.isConnected = false; }
}
globalThis.HTMLElement = Element;

function fixture(t) {
  const slots = [tags, actions, toolbar].map(id => ({ id, context: 'worktree' }));
  const summary = (id, contributionSlots) => ({
    id, name: id, ownerProjectId: context.projectId, available: true, contributionSlots
  });
  const goodSummary = { ...summary(bad, [tags, actions]), optionalInformationSlots: [tags] };
  const details = {
    [bad]: { ...goodSummary, contributions: [optional, exact, sibling] },
    [unknown]: { ...summary(unknown, [tags]), contributions: [unknownTag] },
    [independent]: { ...summary(independent, [actions, toolbar]), contributions: [rowAction, tool] }
  };
  const f = { slots, summary: goodSummary, details, requests: [], imports: [], created: [],
    guard: (_id, detail) => detail, hold: null, requestErrors: [] };
  const slotsByController = [], registered = new Set();
  globalThis.customElements = { get: element => registered.has(element) };
  globalThis.document = { createElement: element => {
    // Unknown stands for a status already projected by a healthy provider, not an SDK state.
    const node = Object.assign(new Element(), { element, ...(element === unknownTag.element ? { textContent: 'Unknown' } : {}) });
    f.created.push(node); return node;
  } };
  t.after(() => { slotsByController.forEach(c => c.dispose()); assert.deepEqual(f.requestErrors, []); });
  f.malform = () => { f.summary = { ...goodSummary, optionalInformationSlots: [tags, tags] }; };
  f.repair = () => { f.summary = goodSummary; };
  f.controller = (slot, selection = null) => {
    const container = Object.assign(new Element(), { isConnected: true });
    const c = new ContributionSlotController({ slot, selection, origin, containerFor: () => container,
      fetch: async (path, { method, mode, redirect }) => {
        const url = new URL(path, origin);
        const id = url.pathname.split('/')[3];
        if (url.origin !== origin || url.searchParams.get('projectId') !== context.projectId ||
            mode !== 'same-origin' || redirect !== 'manual' || (method && method !== 'GET') ||
            !(url.pathname === '/api/plugin-catalog' || (Object.hasOwn(details, id) && url.pathname === `/api/plugin-catalog/${id}`))) {
          f.requestErrors.push(path); throw new Error('Unexpected fixture request');
        }
        f.requests.push(id ?? 'catalog');
        if (!id) return Response.json({ slots: f.slots, plugins: [f.summary, details[unknown], details[independent]] });
        return Response.json(f.guard(id, details[id]));
      },
      importModule: async url => {
        f.imports.push(url);
        if (f.hold?.url === url) await f.hold.promise;
        registered.add(new URL(url).pathname.split('/').pop().slice(0, -3));
      }
    });
    slotsByController.push(c); return c;
  };
  return f;
}

const asset = decl => origin + decl.entry;
const mounted = (c, decl) => c.values().find(r => r.element === decl.element)?.elementNode;
async function until(predicate, message) {
  const deadline = Date.now() + 2000;
  while (!predicate()) { if (Date.now() > deadline) assert.fail(message); await setTimeout(1); }
}
const settle = (...controllers) => until(() => controllers.every(c => !c.pending && !c.operations.size && c.values().every(r => !r.mountAbort)), 'Controller did not settle');
const start = (...controllers) => controllers.forEach(c => c.setContext(context));
function rejected(c) {
  assert.equal(c.discovery.error, null, 'Malformed provider metadata must not become a slot-wide failure');
  const records = c.values().filter(r => r.pluginId === bad);
  assert.deepEqual(records.map(r => [r.state, r.elementNode]), [['error', null]]);
  assert.match(records[0].error, /optionalInformationSlots/);
}
function unaffected(row, act, bar) {
  const nodes = [mounted(row, unknownTag), mounted(act, rowAction), mounted(bar, tool)];
  assert(nodes.every(n => n?.isConnected), 'Unknown tag, row-action and toolbar must all remain mounted');
  assert.equal(nodes[0].textContent, 'Unknown');
  return nodes;
}

test('cold load: malformed row-tags provider is isolated without a description or import', async t => {
  const f = fixture(t); f.malform();
  const row = f.controller(tags), act = f.controller(actions), bar = f.controller(toolbar);
  start(row, act, bar); await settle(row, act, bar);
  assert.deepEqual(f.imports.toSorted(), [unknownTag, rowAction, tool].map(asset).sort());
  assert(!f.requests.includes(bad));
  unaffected(row, act, bar); rejected(row);
});

test('refresh: unmount a live provider, fence its pending import, and retain independent nodes', async t => {
  const f = fixture(t);
  const row = f.controller(tags), act = f.controller(actions), bar = f.controller(toolbar);
  start(row, act, bar); await settle(row, act, bar);
  const unaffectedBefore = unaffected(row, act, bar), prior = mounted(row, optional);
  assert(prior?.isConnected);
  const late = declaration(bad, tags, 'tg-late-tag', { optionalInformation: true });
  const hold = f.hold = { url: asset(late), ...Promise.withResolvers() };
  t.after(() => hold.resolve());
  f.details[bad].contributions.push(late);
  await row.refresh(); await until(() => f.imports.includes(hold.url), 'Late import did not start');
  assert(prior.isConnected, 'Old node must still be mounted when the second import starts');
  const signal = row.values().find(r => r.element === late.element).mountAbort.signal;
  const importsBefore = [...f.imports];
  f.malform(); await Promise.all([row.refresh(), act.refresh(), bar.refresh()]);
  hold.resolve(); await setImmediate(); await settle(row, act, bar);
  assert.equal(prior.isConnected, false);
  assert.equal(signal.aborted, true);
  assert(!f.created.some(n => n.element === late.element));
  assert.deepEqual(f.imports, importsBefore);
  unaffected(row, act, bar).forEach((node, i) => assert.equal(node, unaffectedBefore[i]));
  rejected(row);
});

test('addressed non-row retry rereads the catalog and recovers only the exact element', async t => {
  const f = fixture(t); f.malform();
  // Row-tags retries already reread the catalog; use row-actions to exercise the bypass risk.
  const c = f.controller(actions, { pluginId: bad, element: exact.element });
  start(c); await settle(c); rejected(c);
  await c.retry(bad); await settle(c); rejected(c);
  assert.deepEqual(f.requests, ['catalog', 'catalog']);
  assert.deepEqual(f.imports, []);
  f.repair(); await c.retry(bad); await settle(c);
  assert.deepEqual(f.requests, ['catalog', 'catalog', 'catalog', bad, bad, bad]);
  assert.deepEqual(f.imports, [asset(exact)]);
  assert(mounted(c, exact)?.isConnected);
  f.details[bad].contributions = [optional, sibling];
  const missing = f.controller(actions, { pluginId: bad, element: exact.element });
  start(missing); await settle(missing);
  assert.match(missing.values()[0].error, /не объявлено/);
  f.summary = { ...f.summary, ownerProjectId: 'foreign-project' };
  await c.refresh(); await c.retry(bad); await settle(c);
  assert(c.discovery.error); assert(!mounted(c, exact));
  assert.deepEqual(f.imports, [asset(exact)]);
});

for (const guard of [2, 3]) test(`foreign detail at ${guard === 2 ? 'pre' : 'post'}-import guard cannot mount`, async t => {
  const f = fixture(t); let reads = 0;
  f.guard = (id, detail) => id === bad && ++reads === guard ? { ...detail, ownerProjectId: 'foreign-project' } : detail;
  const c = f.controller(tags, { pluginId: bad, element: optional.element });
  start(c); await settle(c);
  assert.equal(reads, guard);
  assert.equal(f.imports.length, guard - 2);
  assert.deepEqual(f.created, []);
  assert.match(c.values()[0].error, /Принадлежность плагина/);
});

test('invalid root and missing scope retain slot-wide fail-closed behavior', async t => {
  const f = fixture(t), row = f.controller(tags);
  const slots = f.slots;
  f.slots = null; start(row); await settle(row);
  assert(row.discovery.error); assert.deepEqual(f.requests, ['catalog']); assert.deepEqual(f.imports, []);
  f.slots = slots; await row.refresh(); await settle(row);
  const nodes = [mounted(row, optional), mounted(row, unknownTag)];
  assert(nodes.every(n => n?.isConnected));
  f.slots = slots.filter(slot => slot.id !== tags); await row.refresh();
  assert(row.discovery.error); assert(nodes.every(n => !n.isConnected));
});
