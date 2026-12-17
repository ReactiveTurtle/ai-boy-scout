import assert from 'node:assert/strict';
import { contributionProblems } from '../../src/Plugins/UI/contribution-status.mjs';
import { ContributionSlotController } from '../../src/Plugins/UI/contributions.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');

const source = (records = [], discovery = {}) => ({ records, discovery });
const record = (pluginId, extra = {}) => ({ pluginId, pluginName: `Плагин ${pluginId}`, title: 'Не имя владельца', state: 'error', error: 'Failed to fetch', ...extra });
const catalogError = { error: 'Failed to fetch', errorKind: 'catalog', updatedAt: '2026-12-17T10:00:00Z' };
const repeated = Array.from({ length: 25 }, () => source([], catalogError));
const common = contributionProblems(repeated);
assert.equal(common.length, 1); assert.equal(common[0].sources.length, 25);
assert.equal(common[0].heading, 'Не удалось обновить каталог плагинов');
assert(!common[0].message.includes('сохранено'), 'No claim of last-good before any successful mount');
assert(!common[0].message.includes('Failed to fetch')); assert(common[0].diagnostics.has('Failed to fetch'));
const first = source([record('one', { elementNode: {}, updatedAt: '2026-12-17T09:00:00Z' }), record('one')]);
const second = source([record('one'), record('two')]);
const grouped = contributionProblems([first, second]);
assert.equal(grouped.length, 2); assert.equal(grouped[0].sources.length, 2);
assert(grouped[0].heading.includes('Плагин one')); assert(!grouped[0].heading.includes('Не имя владельца'));
assert.equal(grouped[0].updatedAt, '2026-12-17T09:00:00Z'); assert(grouped[0].message.includes('сохранено'));
assert(!grouped[0].message.includes('Failed to fetch'));
assert.equal(contributionProblems([source([record('one')], { error: 'scope mismatch', errorKind: 'context' })]).length, 1);
assert(contributionProblems([source([record('one', { state: 'unavailable' })])])[0].message.includes('отключён'));
assert.equal(contributionProblems([source([{ pluginId: 'healthy', error: null, elementNode: {} }])]).length, 0);

class Element {
  constructor() { this.isConnected = true; }
  append(node) { node.isConnected = true; }
  remove() { this.isConnected = false; }
}
globalThis.HTMLElement = Element;
globalThis.document = { createElement: () => new Element() };
globalThis.customElements = { get: () => true };
const slot = 'repository.toolbar', origin = 'http://127.0.0.1:1234';
const state = { failCatalog: false, failDescription: false, failImport: true, available: true, foreign: false, imports: 0, requests: [] };
const summary = () => ({ id: 'fixture-owner', name: 'Подтверждённое имя', available: state.available, contributionSlots: [slot], ...(state.foreign ? { ownerProjectId: 'foreign-project' } : {}) });
let notify;
const wait = predicate => new Promise((resolve, reject) => {
  const timer = setTimeout(() => reject(new Error('Controller fixture timed out')), 3000);
  notify = () => { if (predicate()) { clearTimeout(timer); notify = null; resolve(); } };
  notify();
});
const controller = new ContributionSlotController({ slot, origin, containerFor: () => new Element(),
  fetch: async (path, init) => {
    state.requests.push({ path, method: init.method ?? 'GET' });
    if (path.startsWith('/api/plugin-catalog?')) {
      if (state.failCatalog) throw new TypeError('Failed to fetch');
      return Response.json({ slots: [{ id: slot, context: 'project' }], plugins: [summary()] });
    }
    if (state.failDescription) throw new TypeError('Failed to fetch');
    return Response.json({ ...summary(), contributions: [{ slot, element: 'tg-fixture-one', title: 'Действие', order: 0,
      entry: '/api/plugins/fixture-owner/assets/main.js' }] });
  },
  importModule: async () => { state.imports++; if (state.failImport) throw new TypeError('Failed to fetch dynamically imported module'); },
  onChange: () => notify?.(),
});
try {
  controller.setContext({ projectId: 'owned-project', epoch: 1 });
  await wait(() => controller.values().some(record => record.error));
  assert.equal(controller.values()[0].pluginName, 'Подтверждённое имя');
  assert.equal(controller.values()[0].title, 'Действие');
  state.failImport = false; await controller.retry('fixture-owner');
  await wait(() => controller.values().some(record => record.elementNode));
  const node = controller.values()[0].elementNode, time = controller.values()[0].updatedAt, catalogTime = controller.discovery.updatedAt;
  state.failDescription = true; await controller.retry('fixture-owner');
  assert.equal(controller.values()[0].elementNode, node); assert.equal(controller.values()[0].updatedAt, time);
  assert.equal(controller.values()[0].pluginName, 'Подтверждённое имя', 'Retry must not replace owner name with contribution title');
  state.failCatalog = true; await controller.refresh();
  assert.equal(controller.discovery.errorKind, 'catalog'); assert.equal(controller.discovery.updatedAt, catalogTime);
  assert.equal(controller.values()[0].elementNode, node);
  state.failCatalog = false; state.failDescription = false; state.foreign = true;
  await controller.retry('fixture-owner'); assert.equal(node.isConnected, false, 'A confirmed foreign owner revokes an already mounted action');
  state.foreign = false; await controller.refresh(); await wait(() => controller.values().some(record => record.elementNode));
  const recoveredNode = controller.values()[0].elementNode;
  state.available = false;
  await controller.refresh(); assert.equal(recoveredNode.isConnected, false);
  const count = state.imports; await controller.retry('fixture-owner'); assert.equal(state.imports, count);
  state.available = true; state.foreign = true; await controller.retry('fixture-owner');
  assert.equal(state.imports, count, 'Foreign ownership cannot be retried into an import');
  state.foreign = false; await controller.refresh();
  await wait(() => controller.values().some(record => record.elementNode));
  assert.equal(controller.discovery.error, null);
  assert(state.requests.every(request => request.method === 'GET'));
} finally { controller.dispose(); }
console.log('PASS grouped source/plugin errors, confirmed names, no invented last-good, isolated mount failure/retry, time/DOM retention, disabled/foreign guards, GET-only recovery. Controller uses a DOM double.');
