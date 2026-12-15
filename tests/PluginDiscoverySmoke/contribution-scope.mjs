import assert from 'node:assert/strict';
import { ContributionSlotController, contributionContext } from '../../src/Plugins/UI/contributions.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');

class Element {
  constructor() { this.isConnected = true; this.children = []; }
  append(node) { this.children.push(node); node.isConnected = this.isConnected; }
  remove() { this.isConnected = false; }
}
globalThis.HTMLElement = Element;
globalThis.document = { createElement: name => Object.assign(new Element(), { name }) };
globalThis.customElements = { get: () => true };
const origin = 'http://127.0.0.1:1234', slot = 'project.tab';
const project = { projectId: 'owned-project', epoch: 1, active: true };
const file = (version = 'v1', path = 'file.txt', comparison = 'Unstaged') => ({ id: 'opaque-file', path, comparison, version: { id: version, kind: 'ContentFingerprint' } });
const tree = { ...project, directory: 'C:/owned-tree' };
const deferred = () => Promise.withResolvers();
function fixture(definition = { id: slot, context: 'project' }, importer = async () => {}, selection = null, extra = false) {
  const state = { definition, available: true, failCatalog: false, descriptions: 0, imports: [], created: [], waits: [], requests: [] };
  const notify = () => { for (const wait of [...state.waits]) if (wait.check()) { state.waits.splice(state.waits.indexOf(wait), 1); clearTimeout(wait.timer); wait.resolve(); } };
  const container = new Element();
  const summary = () => ({ id: 'scope-fixture', name: 'Scope fixture', available: state.available, contributionSlots: [slot] });
  const controller = new ContributionSlotController({ slot, origin, selection,
    containerFor: () => container,
    fetch: async path => {
      state.requests.push(path);
      if (path.startsWith('/api/plugin-catalog?')) return state.failCatalog ? Response.json({}, { status: 503 }) : Response.json({ slots: state.definition ? [state.definition] : [], plugins: [summary()] });
      state.descriptions++;
      return Response.json({ ...summary(), contributions: [{ slot, element: 'tg-scope-fixture', order: 10, entry: '/api/plugins/scope-fixture/assets/main.js' }, ...(extra ? [{ slot, element: 'tg-extra-fixture', order: 20, entry: '/api/plugins/scope-fixture/assets/extra.js' }] : [])] });
    },
    importModule: async entry => { state.imports.push(entry); notify(); await importer(); },
    onChange: records => {
      for (const record of records) if (record.elementNode && !state.created.includes(record.elementNode)) state.created.push(record.elementNode);
      notify();
    } });
  state.controller = controller;
  state.wait = check => check() ? Promise.resolve() : new Promise((resolve, reject) => {
    const wait = { check, resolve, timer: setTimeout(() => reject(new Error('Fixture wait timed out')), 3000) }; state.waits.push(wait);
  });
  state.ready = () => state.wait(() => controller.values().some(record => record.state === 'ready'));
  state.closed = () => { controller.dispose(); for (const wait of state.waits) clearTimeout(wait.timer); };
  return state;
}

const p = fixture();
try {
  p.controller.setContext(project); await p.ready();
  const mounted = p.controller.values()[0].elementNode;
  assert.equal(mounted.context.directory, undefined, 'Project-scoped contribution must not need a made-up worktree');
  p.controller.setContext({ ...project, repositoryPath: 'C:/root', active: false });
  assert.equal(p.controller.values()[0].elementNode, mounted); assert.equal(mounted.context.active, false); assert.equal(mounted.context.repositoryPath, 'C:/root');
  p.failCatalog = true; const updatedAt = p.controller.discovery.updatedAt; await p.controller.refresh();
  assert(p.controller.discovery.error); assert.equal(p.controller.discovery.updatedAt, updatedAt); assert.equal(p.controller.values()[0].elementNode, mounted);
  p.failCatalog = false; p.definition = { id: slot, context: 'worktree' }; await p.controller.refresh();
  assert(p.controller.discovery.error); assert.equal(mounted.isConnected, false, 'Confirmed scope tightening must unmount, not keep a project action active');
  const before = p.imports.length; await p.controller.retry('scope-fixture'); assert.equal(p.imports.length, before, 'Retry cannot bypass required directory');
  p.controller.setContext(tree); await p.ready();
  p.available = false; await p.controller.refresh();
  assert(p.controller.values().every(record => !record.elementNode));
  p.available = true; await p.controller.retry('scope-fixture'); await p.ready();
  p.definition = null; await p.controller.refresh(); assert(p.controller.values().every(record => !record.elementNode), 'Removed slot must not leave live extensions');
} finally { p.closed(); }

for (const definition of [slot, { id: slot }]) {
  const legacy = fixture(definition);
  try {
    legacy.controller.setContext(project); await legacy.controller.pending;
    assert(legacy.controller.discovery.error); assert.equal(legacy.imports.length, 0, 'Legacy descriptors stay worktree-scoped');
    legacy.controller.setContext(tree); await legacy.ready();
  } finally { legacy.closed(); }
}

const gate = deferred(), scoped = fixture({ id: slot, context: 'worktree', requiredContextFields: ['projectId', 'directory', 'file'] }, () => gate.promise);
try {
  scoped.controller.setContext(tree); await scoped.controller.pending;
  assert(scoped.controller.discovery.error); assert.equal(scoped.imports.length, 0, 'A declared selected-file requirement is enforced');
  const original = { ...tree, file: file() };
  scoped.controller.setContext(original); await scoped.wait(() => scoped.imports.length === 1);
  original.file.version.id = 'mutated-by-parent'; assert.equal(scoped.controller.context.file.version.id, 'v1', 'Caller data is detached');
  scoped.controller.setContext({ ...tree, file: file('v2') }); await scoped.wait(() => scoped.imports.length === 2);
  gate.resolve(); await scoped.ready();
  assert.equal(scoped.created.length, 1, 'Old native import must never create a late DOM node');
  assert.equal(scoped.created[0].context.file.version.id, 'v2');
  scoped.created[0].context.file.version.id = 'mutated-by-child'; assert.equal(scoped.controller.context.file.version.id, 'v2', 'Mounted child data is detached');
  for (const next of [file('v3'), file('v3', 'renamed.txt'), file('v3', 'renamed.txt', 'Staged')]) {
    const prior = scoped.controller.values()[0].elementNode;
    scoped.controller.setContext({ ...tree, file: next }); await scoped.ready();
    assert.equal(prior.isConnected, false, 'Version/path/comparison changes end the old lifetime');
    assert.deepEqual(scoped.controller.values()[0].elementNode.context.file, next);
  }
  scoped.controller.setContext({ ...tree, file: { ...file(), version: { id: '', kind: 'ContentFingerprint' } } });
  assert(scoped.controller.discovery.error); assert(scoped.created.every(node => !node.isConnected));
} finally { gate.resolve(); scoped.closed(); }

for (const descriptor of [{ id: slot, context: 'global' }, { id: slot, context: 'unknown' }, { id: slot, context: 'project', requiredContextFields: ['unknown'] },
  { id: slot, context: 'project', requiredContextFields: ['file', 'file'] }]) {
  const invalid = fixture(descriptor);
  try { invalid.controller.setContext(project); await invalid.controller.pending; assert(invalid.controller.discovery.error); assert.equal(invalid.imports.length, 0); }
  finally { invalid.closed(); }
}
for (const value of [null, [], { ...project, epoch: NaN }, { ...project, epoch: Infinity }, { ...project, epoch: -1 }, { ...project, directory: '' },
  { ...project, file: file() }, { ...tree, file: file('v1', 'file.txt', 'invalid\ncomparison') }, { ...project, active: 'true' }, { ...project, payload: 'x'.repeat(131073) }]) assert.throws(() => contributionContext(value));
assert.equal(contributionContext({ ...tree, file: file('v1', 'file.txt', 'owner-defined') }).file.comparison, 'owner-defined', 'Generic SDK does not hardcode a specific viewer comparison protocol');
const circular = { ...project }; circular.self = circular; assert.throws(() => contributionContext(circular));
const late = deferred(), disposed = fixture({ id: slot, context: 'project' }, () => late.promise);
disposed.controller.setContext(project); await disposed.wait(() => disposed.imports.length === 1); disposed.closed(); late.resolve();
await new Promise(resolve => setImmediate(resolve)); assert.equal(disposed.created.length, 0, 'Dispose fences unresolved native imports');
console.log('PASS contribution scopes: catalog-driven project/worktree/file, legacy fail-closed, detached data, required fields, source/time retention on failure, disable/retry, selected version/path/comparison lifetime, late import and disposal. DOM double only.');

const selected = fixture({ id: slot, context: 'project' }, async () => {}, { pluginId: 'scope-fixture', element: 'tg-scope-fixture' }, true);
try {
  selected.controller.setContext(project); await selected.ready();
  assert.equal(selected.created.length, 1); assert.equal(selected.created[0].name, 'tg-scope-fixture');
  assert(selected.imports.every(path => !path.includes('extra.js')), 'Selection must not import or mount sibling actions.');
  selected.available = false; await selected.controller.refresh(); assert(selected.controller.values().every(record => !record.elementNode));
} finally { selected.closed(); }
const missingSelection = fixture({ id: slot, context: 'project' }, async () => {}, { pluginId: 'not-present', element: 'tg-scope-fixture' });
try { missingSelection.controller.setContext(project); await missingSelection.controller.pending; assert(missingSelection.controller.discovery.error); assert.equal(missingSelection.imports.length, 0); }
finally { missingSelection.closed(); }
console.log('PASS addressed contribution selection: declared technical identity only, no sibling mount, missing selection fail-closed, disabled lifecycle.');
