import assert from 'node:assert/strict';
import { ContributionSlotController } from '../../src/Plugins/UI/contributions.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');

const deferred = () => { let resolve; const promise = new Promise(done => resolve = done); return { promise, resolve }; };
class Element {
  constructor() { this.isConnected = true; this.children = []; }
  append(node) { this.children.push(node); node.isConnected = this.isConnected; }
  remove() { this.isConnected = false; }
}
globalThis.HTMLElement = Element;
const created = [];
globalThis.document = { createElement: name => { const node = new Element(); node.name = name; created.push(node); return node; } };
globalThis.customElements = { get: () => true };
const origin = 'http://127.0.0.1:1234', slot = 'worktree.remarks', context = { projectId: 'project-a', directory: 'C:/fixture', epoch: 1, active: true };
const imports = [], requests = [], mounts = new Map(), unmounts = [], pendingWaits = [];
let gateSlow = true, catalogFails = false, available = true, badEntry = false;
const slow = deferred();
const summary = (id, extra = {}) => ({ id, name: id, version: '1.0.0', ownerProjectId: null, available: true, reason: null, contributionSlots: [slot], ...extra });
const summaries = () => [summary('fixture-fast', { available }), summary('fixture-slow'), summary('fixture-disabled', { available: false, reason: 'Отключён' }),
  summary('fixture-foreign', { ownerProjectId: 'other-project' }), summary('fixture-unrelated', { contributionSlots: ['worktree.tab'] })];
const description = id => ({ ...summary(id, { available: id === 'fixture-fast' ? available : true }), contributions: [{ slot, element: `tg-${id}`, order: 10,
  entry: badEntry && id === 'fixture-fast' ? '/api/plugins/other/assets/main.js' : `/api/plugins/${id}/assets/main.js`, title: id }] });
const controller = new ContributionSlotController({ slot, origin,
  containerFor(record) { let node = mounts.get(record.id); if (!node) { node = new Element(); mounts.set(record.id, node); } return node; },
  async fetch(path, options) {
    assert.equal(this, globalThis, 'Saved browser fetch must receive the global receiver, never the controller');
    assert.equal(options.credentials, 'same-origin'); assert.equal(options.redirect, 'error'); requests.push(path);
    if (path.startsWith('/api/plugin-catalog?')) {
      if (catalogFails) return new Response('{}', { status: 503, headers: { 'Content-Type': 'application/json' } });
      return Response.json({ slots: [{ id: slot }], plugins: summaries() });
    }
    const id = path.split('/').at(-1).split('?')[0];
    assert(['fixture-fast', 'fixture-slow'].includes(id), 'Unknown/foreign/disabled/unrelated never reach detail reads');
    if (id === 'fixture-slow' && gateSlow) await slow.promise;
    return Response.json(description(id));
  },
  importModule: async entry => { imports.push(entry); },
  onUnmount: record => unmounts.push(record.id),
  onChange: records => { for (const wait of [...pendingWaits]) if (wait.predicate(records)) { pendingWaits.splice(pendingWaits.indexOf(wait), 1); wait.resolve(records); } },
});
const waitFor = predicate => predicate(controller.values()) ? Promise.resolve(controller.values()) : new Promise(resolve => pendingWaits.push({ predicate, resolve }));
try {
  controller.setContext(context);
  await waitFor(records => records.some(record => record.pluginId === 'fixture-fast' && record.state === 'ready'));
  assert.equal(controller.values().find(record => record.pluginId === 'fixture-slow')?.state, 'loading', 'Slow description does not block ready neighbour');
  const fast = controller.values().find(record => record.pluginId === 'fixture-fast'), originalNode = fast.elementNode;
  assert(originalNode); assert.equal(originalNode.context.projectId, context.projectId);
  assert.equal(imports.length, 1);
  gateSlow = false; slow.resolve();
  await waitFor(records => records.some(record => record.pluginId === 'fixture-slow' && record.state === 'ready'));
  assert.equal(imports.length, 2);
  assert(controller.values().some(record => record.pluginId === 'fixture-disabled' && record.state === 'unavailable'));
  await controller.refresh();
  assert.equal(controller.values().find(record => record.id === fast.id).elementNode, originalNode, 'Background catalog retains successful DOM');
  const beforeLocalRetry = requests.length; await controller.retry('fixture-fast');
  assert(requests.slice(beforeLocalRetry).every(path => path.startsWith('/api/plugin-catalog/fixture-fast?')), 'Local retry only describes the addressed source');
  catalogFails = true; await controller.refresh(); assert(controller.discovery.error);
  assert.equal(controller.values().find(record => record.id === fast.id).elementNode, originalNode, 'Catalog read failure preserves current success, never empty');
  catalogFails = false; available = false; await controller.refresh();
  assert.equal(originalNode.isConnected, false); assert(unmounts.includes(fast.id));
  assert.equal(controller.values().find(record => record.id === fast.id).state, 'unavailable');
  assert(controller.values().some(record => record.pluginId === 'fixture-slow' && record.elementNode?.isConnected));
  available = true; badEntry = true;
  await controller.retry('fixture-fast');
  assert.equal(controller.values().find(record => record.pluginId === 'fixture-fast').state, 'error');
  assert.equal(imports.length, 2, 'Cross-owner entry is never imported');
  badEntry = false; await controller.retry('fixture-fast');
  await waitFor(records => records.some(record => record.pluginId === 'fixture-fast' && record.state === 'ready'));
  assert.equal(imports.length, 3);
  const beforeUnknown = requests.length; await controller.retry('unknown'); assert.equal(requests.length, beforeUnknown);
  controller.setContext({ ...context, active: false });
  assert(controller.values().filter(record => record.elementNode).every(record => record.elementNode.context.active === false));
  controller.dispose(); assert(created.every(node => !node.isConnected));
  console.log('PASS generic discovery: independent readiness, candidate filtering, exact asset guards, unavailable/error recovery, same DOM background refresh, local retry and disposal. DOM double only.');
} finally { gateSlow = false; slow.resolve(); controller.dispose(); }
