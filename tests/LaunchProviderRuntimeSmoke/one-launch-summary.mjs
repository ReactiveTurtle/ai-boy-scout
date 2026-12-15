import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { smWebFile } from './sm-source.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const require = createRequire(import.meta.url), { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
// Bundle the actual summary/controller. Only the DOM/Lit transport is replaced;
// status projection, discovery, retry, command admission and exact Stop are real.
const result = await build({ entryPoints: [smWebFile('summary.mjs')], bundle: true, write: false, format: 'cjs', platform: 'node',
  plugins: [{ name: 'one-summary-fixture', setup(builder) {
    builder.onResolve({ filter: /^(?:todograph:ui\/|lit$|@floating-ui\/dom$)|\.scss$/ }, args => ({ path: args.path, namespace: 'fixture' }));
    builder.onLoad({ filter: /.*/, namespace: 'fixture' }, args => ({ contents:
      args.path.endsWith('sdk.mjs') ? `export class PluginWidget {static properties={};static styles='';constructor(){this.context={};}get projectId(){return this.context.projectId;}get directory(){return this.context.directory;}requestUpdate(){}} export const html=(parts,...values)=>parts.reduce((s,p,i)=>s+p+(Array.isArray(values[i])?values[i].join(''):values[i]??''),'');export const nothing='';export const icon=()=>'';export const uiButton=o=>'<button>'+(o.busy?o.busyLabel:o.label)+'</button>';`
      : args.path === '@floating-ui/dom' ? `export const autoUpdate=()=>()=>{},computePosition=async()=>({x:0,y:0}),offset=()=>null,flip=()=>null,shift=()=>null;`
      : args.path.endsWith('.scss') ? `export default '';`
      : args.path === 'lit' ? `export const css=()=>'';export const unsafeCSS=x=>x;`
      : `export const navigateContribution=()=>false;` }));
  } }] });
let Summary;
globalThis.window = new EventTarget();
const stored = new Map();
globalThis.localStorage = { getItem: key => stored.get(key) ?? null, setItem: (key, value) => stored.set(key, value) };
new Function('customElements', result.outputFiles[0].text)({ define: (_, value) => { Summary = value; } });
const directory = 'C:/own/worktree', at = '2026-12-10T10:00:00Z';
const service = (extra = {}) => ({ name: 'Api', state: 'NotStarted', processIds: [], ports: [], output: [], canStart: true, canStop: false, ...extra });
const state = (services = [service()]) => ({ directory, providerId: 'fixture', observedAt: at, canStart: true, independentComponents: true, profileVersion: 'fixture', bindingRevision: 1, services });
const snapshot = () => ({ contract: 'application-launch-observation-v1', worktree: directory, state: 'ready', sourceCoverage: 'fixture-only', sequence: 1, complete: true,
  catalogObservedAt: '2026-12-10T12:00:00Z', runs: [{ component: 'Api', manifestPath: 'own/run.json', state: 'ready', active: true, checking: false, observedAt: at, checkedAt: at }] });
function widget() {
  const value = new Summary(); value.context = { projectId: 'p', directory, epoch: 1, tree: { exists: true, available: true } };
  value.address = 'own'; value.isConnected = true; value.observations.reset(); return value;
}
const count = (text, match) => text.split(match).length - 1;
const noExtraSection = text => { for (const removed of ['Подключаем наблюдения', 'compact-source', 'Первое наблюдение', 'Источники фонового состояния', 'В этом реестре записей пока нет.', 'Статусы получены · проверяем управление']) assert(!text.includes(removed), removed); };
const value = widget(); value.reading = true; value.observations.discovering = true;
let view = value.render(); noExtraSection(view);
assert.equal(count(view, 'role="status"'), 2); assert(view.includes('Проверяем состояние приложений'));
assert(!view.includes('Не запущен')); assert(view.includes('aria-busy=true'));
assert(!view.includes('Запуск и диагностика')); assert(!view.includes('summary-link'));
assert(!view.includes('Журнал и инструменты')); assert(!view.includes('<tg-application-launch '));
assert(!view.includes('<dialog')); assert(!view.includes('Проверить исходную квитанцию'));
// Management-first: no barrier waiting for discovery. Its first load stays local.
value.state = state(); value.reading = false;
view = value.render(); noExtraSection(view); assert(view.includes('Запустить Api'));
assert(!view.includes('launch-loading')); assert(view.includes('Проверяем остальные приложения'));
assert(view.includes('aria-busy=false'));
// Observation-first: while management is slow, component data is already usable.
value.state = null; value.reading = true; value.observations.discovering = false; value.observations.discovered = true;
const source = { label: 'Fixture source', names: new Map(), value: snapshot(), error: '', reading: false, available: true };
value.observations.sources.set('owner', source);
view = value.render(); noExtraSection(view); assert(view.includes('Запущен · реестр'));
assert(!view.includes('launch-loading')); assert(!view.includes('Запустить Api')); assert(!view.includes('Остановить Api'));
// Independent failures are shown once, with preserved last-good status/time.
value.reading = false; value.state = state(); value.readError = 'management offline'; source.error = 'source offline';
view = value.render(); noExtraSection(view); assert.equal(count(view, '<tg-alert'), 1);
assert(view.includes('management offline') && view.includes('Fixture source: source offline'));
assert.equal(count(view, 'Статусы на'), 1); assert(view.includes(at)); assert(!view.includes('2026-12-10T12:00:00Z'));
assert.equal(value.componentCommands.can(value.state.services[0], 'start'), false);
// Unknown/unnamed runs remain warnings; an empty registry does not clear host Unknown.
source.error = ''; value.readError = ''; source.value.runs = [{ ...snapshot().runs[0], component: null, active: null, observedAt: null, state: 'unknown' }];
view = value.render(); assert.equal(count(view, '<tg-alert'), 1); assert(view.includes('не установлено имя приложения'));
assert(view.includes('без подтверждённого состояния'));
source.value.runs = []; value.state = state([service({ state: 'Unknown', canStart: false })]);
view = value.render(); noExtraSection(view); assert(view.includes('Проверить'));
assert(!view.includes('Запустить Api')); assert(!value.componentCommands.can(value.state.services[0], 'start'));
// Missing path keeps original Start fence and exact Stop.
value.context.tree = { exists: false, available: false };
const running = service({ state: 'Running', processIds: [17], instanceId: 'exact-owned', canStart: false, canStop: true });
value.state = state([running]); assert(value.componentCommands.can(running, 'stop'));
assert(!value.componentCommands.can(service(), 'start'));
const writes = []; value.save = () => true;
value.request = async (path, init = {}) => { if (init.method === 'POST') writes.push({ path, body: JSON.parse(init.body) }); return value.state; };
await value.componentCommands.send('Api', 'stop');
assert.equal(writes.length, 1); assert(writes[0].path.endsWith('/components/stop'));
assert.deepEqual(writes[0].body, { directory, component: 'Api', expectedInstanceId: 'exact-owned' });
// Actual combined retry uses only GET discovery/management; repeated click coalesces.
const retry = widget(), reads = []; let release;
retry.request = (path, init = {}) => { reads.push({ path, method: init.method ?? 'GET' });
  return path.includes('/worktree/application?') ? new Promise(done => { release = done; }) : Promise.resolve({ plugins: [] }); };
retry.retryReads(); retry.retryReads();
await new Promise(resolve => setImmediate(resolve));
assert.equal(reads.filter(read => read.path.includes('/worktree/application?')).length, 1);
assert.equal(reads.filter(read => read.path.startsWith('/api/plugin-catalog?')).length, 1);
assert(reads.every(read => read.method === 'GET'));
release(state()); await new Promise(resolve => setImmediate(resolve)); assert(retry.state);
// Explicit check is read-only, single-flight, and does not clear an Unknown fence.
const explicit = widget(), checkCalls = []; let resolveCheck;
explicit.state = state([service({ state: 'Unknown', canStart: false, error: 'Prior runtime owns this attempt' })]);
explicit.observations.retry = async () => {};
explicit.request = (path, init = {}) => { checkCalls.push({ path, method: init.method ?? 'GET' }); return new Promise(done => { resolveCheck = done; }); };
const checking = explicit.checkState('Api'); await explicit.checkState('Api');
assert.equal(checkCalls.length, 1); assert.equal(explicit.checking, 'Api'); assert(explicit.render().includes('Проверяем'));
resolveCheck(structuredClone(explicit.state)); await checking;
assert.equal(explicit.checking, ''); assert(checkCalls.every(call => call.method === 'GET'));
assert(explicit.verification.message.includes('по-прежнему не подтверждено')); assert(explicit.verification.message.includes('Prior runtime owns this attempt'));
assert(!explicit.componentCommands.can(explicit.state.services[0], 'start'));
explicit.request = async () => state(); await explicit.checkState('Api');
assert.equal(explicit.verification.message, 'Состояние Api обновлено.'); assert(explicit.componentCommands.can(explicit.state.services[0], 'start'));
assert(!explicit.render().includes('class="component-label"'), 'Ordinary stopped status is absent from visible markup');
explicit.request = async () => { throw new Error('Temporary read failure'); }; await explicit.checkState('Api');
assert.equal(explicit.readError, 'Temporary read failure'); assert.equal(explicit.verification, null); assert.equal(explicit.checking, '');
assert(!explicit.componentCommands.can(explicit.state.services[0], 'start'));
// Replacing a corrupt scope intent releases the local check without trusting its result.
explicit.readError = ''; explicit.request = () => new Promise(done => { resolveCheck = done; });
const replacedCheck = explicit.checkState('Api'); explicit.intent = { invalid: true };
resolveCheck(state()); await replacedCheck; assert.equal(explicit.checking, ''); assert.equal(explicit.verification, null);
explicit.intent = {}; explicit.state = state([service({ state: 'Unknown', canStart: false })]);
explicit.verification = { name: 'Api', message: 'Previous Unknown' }; explicit.request = async () => state();
await explicit.load(true); assert.equal(explicit.verification, null, 'Fresh changed service state clears obsolete check feedback');
explicit.readError = ''; explicit.request = () => new Promise(done => { resolveCheck = done; });
const oldCheck = explicit.checkState('Api'); explicit.address = 'another'; explicit.checking = ''; explicit.verification = null;
resolveCheck(state()); await oldCheck; assert.equal(explicit.verification, null); explicit.observations.dispose();
// Failed source recovery goes through its declared public GET, not a native fallback.
const sourceRetry = widget(), sourceCalls = [];
sourceRetry.readError = 'old management failure';
sourceRetry.observations.error = 'old discovery failure';
const operation = { id: 'snapshot.read', method: 'GET', readOnly: true, context: 'worktree', path: '/projects/{projectId}/snapshot', permissions: [],
  parameters: [{ name: 'directory', location: 'query', schema: { type: 'string' } }],
  responseSchema: { properties: { contract: { enum: ['application-launch-observation-v1'] } } } };
sourceRetry.request = async (path, init = {}) => {
  sourceCalls.push({ path, method: init.method ?? 'GET' });
  if (path.includes('/worktree/application?')) return state();
  if (path.startsWith('/api/plugin-catalog?')) return { plugins: [{ id: 'fixture-source', name: 'Fixture source', contractVersion: '1.0' }] };
  if (path.startsWith('/api/plugin-catalog/')) return { id: 'fixture-source', name: 'Fixture source', available: true, ownerProjectId: 'p', api: { contractVersion: '1.0', operations: [operation] } };
  assert(path.startsWith('/api/plugins/fixture-source/projects/p/snapshot?')); return snapshot();
};
sourceRetry.retryReads(); await new Promise(resolve => setImmediate(resolve));
assert.equal(sourceRetry.readError, ''); assert.equal(sourceRetry.observations.error, '');
assert.equal(sourceRetry.observations.values[0].value.runs[0].observedAt, at);
assert(sourceCalls.every(call => call.method === 'GET')); assert.equal(sourceCalls.length, 4);
sourceRetry.observations.dispose();
// A late management reply cannot leak into a different worktree after navigation.
let lateReply; retry.request = () => new Promise(done => { lateReply = done; });
const late = retry.load(true); retry.address = 'different'; retry.state = null; lateReply(state()); await late;
assert.equal(retry.state, null);
value.observations.dispose(); retry.observations.dispose();
const legacy = widget(); legacy.state = { ...state(), independentComponents: false };
assert(legacy.render().includes('Этот профиль не поддерживает отдельные кнопки запуска'));
assert(!legacy.render().includes('во вкладке «Запуск»'));
const failed = widget(); failed.state = state([service({ state: 'Failed', canStart: false, error: 'Actual service failure' })]);
assert(failed.render().includes('Actual service failure'), 'Removing the tab must not hide service errors');
failed.state.services[0].startDisabledReason = 'Actual service failure';
assert(!failed.render().includes('component-note'), 'Technical failures must not produce long duplicate blocks');
const buildWidget = widget(), action = { id: 'build-assets', title: 'Пересобрать UI', contract: 'fixture-build-v1', canRun: true, operation: null };
buildWidget.state = state([service({ name: 'Web', actions: [action] }), service()]);
view = buildWidget.render(); assert.equal(count(view, 'Пересобрать UI'), 2); assert(!view.includes('Журнал')); assert(!view.includes('<dialog'));
assert(buildWidget.actionCommands.can(buildWidget.state.services[0], action));
buildWidget.state.services[0].actions[0].operation = { state: 'Unknown' };
assert(!buildWidget.actionCommands.can(buildWidget.state.services[0], action)); assert(buildWidget.actionBlocked(buildWidget.state.services[0]));
assert(!buildWidget.actionBlocked(buildWidget.state.services[1])); assert(buildWidget.render().includes('Исход не подтверждён'));
buildWidget.state.services[0].actions[0].operation = { state: 'Reserved' };
view = buildWidget.render(); assert(view.includes('В очереди')); assert(!view.includes('Выполняется действие'));
buildWidget.state.services[0].actions[0].operation = { state: 'Running' };
view = buildWidget.render(); assert(view.includes('Выполняется')); assert(view.includes('Не запущен')); assert(!view.includes('Выполняется действие'));
buildWidget.state.services[0].actions[0].operation = null;
const buildCalls = []; buildWidget.save = () => true;
buildWidget.request = async (path, init = {}) => {
  buildCalls.push({ path, init }); if (!init.method) return structuredClone(buildWidget.state);
  const body = JSON.parse(init.body); return { operationId: body.operationId, component: body.component, actionId: body.actionId, contract: body.expectedContract, state: 'Running' };
};
await buildWidget.actionCommands.run('Web', action.id);
const buildPosts = buildCalls.filter(call => call.init.method === 'POST'); assert.equal(buildPosts.length, 1);
assert(buildPosts[0].path.endsWith('/components/actions/run')); assert(!buildPosts[0].path.endsWith('/components/start'));
assert.equal(JSON.parse(buildPosts[0].init.body).expectedContract, action.contract); buildWidget.observations.dispose();
console.log('PASS actual one-row summary/controller: one loader, independent partial data, unified failures/last-good, empty/unnamed/Unknown, GET-only coalesced retry, unchanged missing-path Start fence/exact Stop and late-response guard. Not visual proof.');
