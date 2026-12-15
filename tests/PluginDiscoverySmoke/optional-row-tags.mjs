import assert from 'node:assert/strict';
import { setTimeout as delay } from 'node:timers/promises';
import { ContributionSlotController } from '../../src/Plugins/UI/contributions.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');

class Element {
  isConnected = true;
  append(node) { node.isConnected = this.isConnected; }
  remove() { this.isConnected = false; }
}
globalThis.HTMLElement = Element;
globalThis.document = { createElement: () => new Element() };
globalThis.customElements = { get: () => true };
const slot = 'repository.row-tags';
const context = { projectId: 'fixture', directory: 'C:/owned-tree', epoch: 1 };
const optional = { slot, element: 'tg-optional', order: 0, entry: '/api/plugins/fixture/assets/optional.js', optionalInformation: true };
const required = { slot, element: 'tg-required', order: 1, entry: '/api/plugins/fixture/assets/required.js' };

function fixture() {
  const state = { available: true, present: true, allOptional: true, declarations: [optional], detailStatus: 200, catalogStatus: 200, assetStatus: 404, assets: [], details: 0, imports: [], mounted: [], importer: async () => {} };
  const summary = () => ({ id: 'fixture', name: 'Owned fixture', available: state.available, contributionSlots: [slot], ...(state.allOptional ? { optionalInformationSlots: [slot] } : {}) });
  const mount = new Element();
  const controller = new ContributionSlotController({ slot, origin: 'http://127.0.0.1:1234', containerFor: () => mount,
    fetch: async (path, options) => {
      assert.equal(options.redirect, 'manual'); assert.equal(options.mode, 'same-origin');
      if (path.startsWith('/api/plugin-catalog?')) return Response.json({ slots: [{ id: slot, context: 'worktree' }], plugins: state.present ? [summary()] : [] }, { status: state.catalogStatus });
      if (path.startsWith('/api/plugin-catalog/')) {
        state.details++;
        return state.detail?.(state.details) ?? Response.json({ ...summary(), contributions: state.declarations }, { status: state.detailStatus });
      }
      state.assets.push(path); return new Response(null, { status: state.assetStatus });
    },
    importModule: async url => { state.imports.push(url); await state.importer(url); },
    onChange: records => { for (const { elementNode } of records) if (elementNode && !state.mounted.includes(elementNode)) state.mounted.push(elementNode); }
  });
  return Object.assign(state, { controller, values: () => controller.values(),
    async start() { controller.setContext(context); await controller.pending; await settle(); },
    async refresh() { await controller.refresh(); await settle(); } });
  async function settle() {
    const deadline = Date.now() + 2000;
    while (controller.operations.size || controller.values().some(r => r.mountAbort && !state.holdImport)) {
      if (Date.now() > deadline) throw new Error('Controller fixture did not settle');
      await delay(1);
    }
  }
}

async function check(name, run) {
  const f = fixture();
  try { await run(f); console.log(`PASS ${name}`); }
  finally { f.controller.dispose(); }
}
function silent(f) { assert.deepEqual(f.values(), []); assert.equal(f.controller.discovery.error, null); }

await check('no contributor, disabled contributor, and missing optional description are silent', async f => {
  f.present = false; await f.start(); silent(f);
  f.present = true; f.available = false; await f.refresh(); silent(f);
  f.available = true; f.detailStatus = 404; await f.refresh(); silent(f);
  assert.deepEqual(f.imports, []);
});

await check('optional import failure hides, successful refresh mounts, disable unmounts', async f => {
  f.importer = async () => { throw new TypeError('Fixture module load failure'); };
  await f.start(); silent(f); assert.equal(f.imports.length, 1);
  assert.deepEqual(f.assets, ['http://127.0.0.1:1234/api/plugins/fixture/assets/optional.js']); assert.equal(f.details, 3);
  f.importer = async () => {}; await f.refresh();
  const node = f.values()[0].elementNode; assert.deepEqual(node.context, context);
  f.available = false; await f.refresh(); silent(f); assert.equal(node.isConnected, false);
});

await check('general catalog failure remains diagnostic and can recover', async f => {
  f.catalogStatus = 503; await f.start();
  assert.match(f.controller.discovery.error, /503/); assert.deepEqual(f.imports, []);
  f.catalogStatus = 200; await f.refresh();
  assert.equal(f.controller.discovery.error, null); assert.equal(f.values()[0].state, 'ready');
});

await check('mixed package retains required import and disabled diagnostics', async f => {
  f.allOptional = false; f.declarations = [optional, required];
  f.importer = async url => { if (url.endsWith('optional.js')) throw new TypeError('Fixture module load failure'); throw new Error('Fixture load failure'); };
  await f.start();
  assert.deepEqual(f.values().map(r => [r.element, r.state, r.error]), [['tg-required', 'error', 'Fixture load failure']]);
  f.available = false; await f.refresh();
  assert.deepEqual(f.values().map(r => [r.element, r.state]), [['tg-required', 'unavailable']]);
});

for (const [error, status, probes] of [[new TypeError('Ambiguous'), 200, 1], [new TypeError('Ambiguous'), 403, 1],
  [new TypeError('Ambiguous'), 500, 1], [new DOMException('Denied', 'SecurityError'), 404, 0],
  [new SyntaxError('Malformed module'), 404, 0], [new Error('Module evaluation failed'), 404, 0]]) {
  await check(`optional ${error.name} with asset status ${status} remains diagnostic`, async f => {
    f.assetStatus = status; f.importer = async () => { throw error; }; await f.start();
    assert.deepEqual(f.values().map(r => [r.state, r.error]), [['error', error.message]]); assert.equal(f.assets.length, probes);
  });
}
await check('410 confirms missing asset; ambiguous catalog transport and parser errors remain diagnostic', async f => {
  f.assetStatus = 410; f.importer = async () => { throw new TypeError('Missing'); }; await f.start(); silent(f);
  f.detail = () => { throw new TypeError('Catalog transport'); }; await f.refresh(); assert.match(f.values()[0].error, /Catalog transport/);
  f.detail = () => new Response('{', { headers: { 'Content-Type': 'application/json' } }); await f.refresh(); assert.equal(f.values()[0].state, 'error');
  f.detailStatus = 500; f.detail = null; await f.refresh(); assert.match(f.values()[0].error, /500/);
});

for (const guard of [2, 3]) {
  await check(`unavailable at ${guard === 2 ? 'pre' : 'post'}-import guard fences the mount`, async f => {
    f.detail = count => count === guard ? Response.json({ id: 'fixture', available: false }) : null;
    await f.start(); silent(f); assert.equal(f.imports.length, guard - 2); assert.equal(f.details, guard); assert.deepEqual(f.mounted, []);
  });
}

for (const declarations of [[{ ...optional, optionalInformation: 'true' }], [required], [optional, optional]]) {
  await check('malformed or inconsistent optional declaration is diagnostic, never imported', async f => {
    f.declarations = declarations; await f.start();
    assert.equal(f.values().length, 1); assert.equal(f.values()[0].state, 'error');
    assert(f.values()[0].error); assert.deepEqual(f.imports, []);
  });
}

await check('late import cannot mount after disable or context switch', async f => {
  for (const cancel of ['disable', 'switch']) {
    const pending = Promise.withResolvers(), started = Promise.withResolvers(); f.holdImport = true;
    f.importer = () => { started.resolve(); return pending.promise; };
    f.available = true;
    if (cancel === 'disable') await f.start(); else await f.refresh();
    await started.promise;
    assert.equal(f.values()[0].state, 'loading'); assert.equal(f.imports.length, cancel === 'disable' ? 1 : 2);
    if (cancel === 'disable') { f.available = false; await f.refresh(); }
    else { f.present = false; f.controller.setContext({ ...context, epoch: 2 }); await f.controller.pending; }
    pending.resolve(); await delay(0); silent(f); assert.deepEqual(f.mounted, []);
  }
});

{
  const rows = [], reads = [], counts = new Map();
  let inflight = 0, peak = 0;
  async function fetch(path, { signal }) {
    const url = new URL(path, 'http://127.0.0.1:1234'), project = url.searchParams.get('projectId');
    const call = { project, signal, ...(Promise.withResolvers()) }; reads.push(call);
    counts.set(project, 1 + (counts.get(project) ?? 0));
    peak = Math.max(peak, ++inflight);
    const cancel = () => call.reject(signal.reason);
    signal.addEventListener('abort', cancel, { once: true });
    try { await call.promise; }
    finally { --inflight; signal.removeEventListener('abort', cancel); }
    const summary = { id: 'fixture', name: 'Owned fixture', available: true, ownerProjectId: project, contributionSlots: [slot], optionalInformationSlots: [slot] };
    return Response.json(url.pathname === '/api/plugin-catalog' ? { plugins: [summary], slots: [{ id: slot }] }
      : { ...summary, contributions: [optional] });
  }
  const start = (projectId, index) => {
    const controller = new ContributionSlotController({ slot, fetch, origin: 'http://127.0.0.1:1234',
      importModule: async () => {}, containerFor: () => new Element() });
    rows.push(controller); controller.setContext({ ...context, projectId, directory: `${context.directory}-${index}` }); return controller;
  };
  const until = async predicate => {
    const deadline = Date.now() + 2000;
    while (!predicate()) { if (Date.now() > deadline) throw new Error('Shared-read fixture timed out'); await delay(1); }
  };
  try {
    const group = Array.from({ length: 32 }, (_, i) => start('main-project', i));
    for (let i = 1; i <= 5; i++) start('other-project-' + i, 0);
    await until(() => reads.length === 4);
    assert.deepEqual(reads.map(r => r.project), ['main-project', 'other-project-1', 'other-project-2', 'other-project-3']);
    group[0].dispose(); assert.equal(reads[0].signal.aborted, false, 'A remaining waiter still owns the request');
    rows[32].dispose(); assert.equal(reads[1].signal.aborted, true, 'Last waiter aborts active read');
    rows[36].dispose(); // Last waiter of a queued-but-not-started read.
    await until(() => reads.some(r => r.project === 'other-project-4'));
    for (let i = 0, next = 0; i < 100 && rows.some(r => !r.disposed && r.values()[0]?.state !== 'ready'); i++) {
      while (next < reads.length) reads[next++].resolve();
      await delay(1);
    }
    assert.equal(peak, 4); assert.deepEqual([...counts], [['main-project', 4], ['other-project-1', 1], ['other-project-2', 4], ['other-project-3', 4], ['other-project-4', 4]]);
    assert(rows.filter(r => !r.disposed).every(r => r.values()[0]?.elementNode.context.projectId === r.context.projectId));
    assert(rows.filter(r => r.disposed).every(r => r.values().length === 0));
    const refreshed = group[1].refresh(); await until(() => counts.get('main-project') === 5);
    reads.at(-1).resolve(); await until(() => group[1].pending === null);
    await refreshed; await until(() => counts.get('main-project') === 6);
    reads.at(-1).resolve(); await until(() => group[1].operations.size === 0);
    assert.equal(counts.get('main-project'), 6, 'Completed guards are not cached across refreshes');
    console.log('PASS 32 rows share four phases per project, four active project reads, FIFO, partial/last/queued abort, and fresh refresh reads');
  } finally { rows.forEach(r => r.dispose()); }
}

{
  const reads = [], imports = [], rows = [];
  const summary = { id: 'fixture', name: 'Owned fixture', available: true, contributionSlots: [slot], optionalInformationSlots: [slot] };
  const described = () => Response.json({ ...summary, contributions: [optional] });
  const fetch = async path => {
    if (path.startsWith('/api/plugin-catalog?')) return Response.json({ plugins: [summary], slots: [{ id: slot }] });
    const read = Promise.withResolvers(); reads.push(read); return read.promise;
  };
  const until = async predicate => {
    const deadline = Date.now() + 2000;
    while (!predicate()) { if (Date.now() > deadline) throw new Error('Staggered import fixture timed out'); await delay(1); }
  };
  try {
    for (let i = 0; i < 2; i++) {
      const importer = Promise.withResolvers();
      const controller = new ContributionSlotController({ slot, fetch, origin: 'http://127.0.0.1:1234',
        importModule: () => { imports[i] = importer; return importer.promise; }, containerFor: () => new Element() });
      rows.push(controller); controller.setContext({ ...context, directory: `${context.directory}-${i}` });
    }
    await until(() => reads.length === 1); reads[0].resolve(described());
    await until(() => reads.length === 2); assert.equal(imports.length, 0); reads[1].resolve(described());
    await until(() => imports.length === 2); imports[0].resolve();
    await until(() => reads.length === 3); imports[1].resolve();
    await until(() => reads.length === 4);
    assert(rows.every(r => !r.values()[0].elementNode));
    reads[2].resolve(described());
    reads[3].resolve(Response.json({ id: 'fixture', available: false, contributionSlots: [slot], optionalInformationSlots: [slot] }));
    await until(() => rows[0].values()[0]?.state === 'ready' && !rows[1].values().length);
    console.log('PASS staggered import cannot reuse an already-started post-import guard');
  } finally { rows.forEach(r => r.dispose()); }
}

{
  const reads = [], imports = [], rows = [];
  const summary = { id: 'fixture', name: 'Owned fixture', available: true, contributionSlots: [slot], optionalInformationSlots: [slot] };
  const described = () => Response.json({ ...summary, contributions: [optional] });
  const fetch = async path => {
    if (path.startsWith('/api/plugin-catalog?')) return Response.json({ plugins: [summary], slots: [{ id: slot }] });
    const read = Promise.withResolvers(); reads.push(read); return read.promise;
  };
  const start = index => {
    const controller = new ContributionSlotController({ slot, fetch, origin: 'http://127.0.0.1:1234',
      importModule: async () => { imports.push(index); }, containerFor: () => new Element() });
    rows.push(controller); controller.setContext({ ...context, directory: `${context.directory}-${index}` }); return controller;
  };
  const until = async (predicate, message) => {
    const deadline = Date.now() + 2000;
    while (!predicate()) { if (Date.now() > deadline) assert.fail(message); await delay(1); }
  };
  try {
    const early = start(0);
    await until(() => reads.length === 1, 'Early description did not start'); reads[0].resolve(described());
    await until(() => reads.length === 2, 'Early pre-import guard did not start');
    const late = start(1);
    await until(() => reads.length === 3, 'Late description did not start'); reads[2].resolve(described());
    await until(() => !late.operations.size, 'Late description did not complete');
    // Disable after the late description, before its guard; keep the old guard in flight.
    await until(() => reads.length === 4, 'Late row reused the already-started pre-import guard');
    assert.deepEqual(imports, []);
    reads[3].resolve(Response.json({ ...summary, available: false }));
    await until(() => !late.values().length, 'Disabled optional row did not clear');
    early.dispose(); reads[1].resolve(described()); // A stale enabled reply must not evaluate either module now.
    await delay(0);
    assert.deepEqual(imports, []); assert.deepEqual(late.values(), []);
    console.log('PASS staggered pre-import guard checks disablement without evaluating the late module');
  } finally { rows.forEach(r => r.dispose()); reads.forEach(r => r.resolve(described())); }
}
