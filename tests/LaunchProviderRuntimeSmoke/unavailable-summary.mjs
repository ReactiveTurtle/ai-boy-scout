import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { importSmWeb, smWebFile } from './sm-source.mjs';
const { shouldReadSummary, worktreeUnavailable } = await importSmWeb('summary-state.mjs');
const require = createRequire(import.meta.url);
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const result = await build({ entryPoints: [smWebFile('summary.mjs')], bundle: true, write: false, format: 'cjs', platform: 'node',
  plugins: [{ name: 'summary-fixture', setup(builder) {
    builder.onResolve({ filter: /^(?:todograph:ui\/|lit$|@floating-ui\/dom$)|\.scss$/ }, args => ({ path: args.path, namespace: 'fixture' }));
    builder.onLoad({ filter: /.*/, namespace: 'fixture' }, args => ({ contents:
      args.path.endsWith('sdk.mjs') ? `export class PluginWidget {static properties={};static styles='';constructor(){this.context={};}get projectId(){return this.context.projectId;}get directory(){return this.context.directory;}requestUpdate(){}} export const html=(parts,...values)=>parts.reduce((s,p,i)=>s+p+(Array.isArray(values[i])?values[i].join(''):values[i]??''),'');export const nothing='';export const icon=()=>'';export const uiButton=o=>'<button>'+(o.busy?o.busyLabel:o.label)+'</button>';`
      : args.path === '@floating-ui/dom' ? `export const autoUpdate=()=>()=>{},computePosition=async()=>({x:0,y:0}),offset=()=>null,flip=()=>null,shift=()=>null;`
      : args.path.endsWith('.scss') ? `export default '';`
      : args.path === 'lit' ? `export const css=()=>'';export const unsafeCSS=x=>x;`
      : `export const navigateContribution=()=>false;` }));
  } }] });
let Summary;
// Explicit browser transport fixture; production storage lifecycle remains bundled.
globalThis.window = new EventTarget();
const stored = new Map();
globalThis.localStorage = { getItem: key => stored.get(key) ?? null, setItem: (key, value) => stored.set(key, value) };
new Function('customElements', result.outputFiles[0].text)({ define: (_, value) => { Summary = value; } });
const directory = 'D:/fixture/missing';
const service = (extra = {}) => ({ name: 'Api', state: 'NotStarted', processIds: [], ports: [], output: [], canStart: true, canStop: false, ...extra });
const state = (extra = {}) => ({ directory, providerId: 'fixture', observedAt: '2026-12-08T10:00:00Z', canStart: true, independentComponents: true, services: [service()], ...extra });
function widget(tree = { available: false, exists: false }) {
  const value = new Summary(); value.isConnected = true; value.address = 'owned'; value.context = { projectId: 'project', directory, tree }; return value;
}
const missing = widget(); let reads = 0;
missing.request = async () => { reads++; return state({ canStart: false, startDisabledReason: 'Путь недоступен', services: [service({ canStart: false })] }); };
await missing.load(); assert.equal(reads, 0, 'Known missing path must not enter automatic management timeout');
const initial = missing.render();
assert(initial.includes('Проверить процессы'));
assert(missing.startBlock(service()).includes('Путь worktree недоступен'));
assert(!initial.includes('Загрузка состояний приложений') && !initial.includes('Статус неизвестен'));
await missing.load(true); assert.equal(reads, 1, 'Explicit management read remains available');
assert.equal(missing.state.observedAt, '2026-12-08T10:00:00Z');
assert(!missing.render().includes('provider-setup'), 'Path problem must not become a provider-setup question');
await missing.load(); assert.equal(reads, 1, 'Confirmed idle missing path must not resume useless polling');
missing.request = async () => { throw Object.assign(new Error('timeout'), { name: 'TimeoutError' }); };
await missing.load(true); assert(missing.readError.includes('15 секунд'));
assert.equal(missing.state.observedAt, '2026-12-08T10:00:00Z', 'Failed read must retain last-good timestamp');
missing.readError = ''; missing.state = state();
assert.equal(missing.componentCommands.can(missing.state.services[0], 'start'), false, 'Stale canStart cannot override unavailable path');
const running = service({ state: 'Running', processIds: [17], instanceId: 'exact-instance', canStart: false, canStop: true });
missing.state = state({ canStart: false, canStop: true, services: [running] });
assert(shouldReadSummary(missing)); assert(missing.componentCommands.can(running, 'stop'), 'Exact Stop must survive path loss');
assert(missing.render().includes('Остановить Api'));
const stopping = widget(); stopping.state = state({ canStart: false, canStop: true, profileVersion: 'fixture', bindingRevision: 1, services: [running] });
const commands = []; stopping.save = () => true;
stopping.request = async (path, init = {}) => { if (init.method === 'POST') commands.push({ path, body: JSON.parse(init.body) }); return stopping.state; };
await stopping.componentCommands.send('Api', 'start'); assert.equal(commands.length, 0);
await stopping.componentCommands.send('Api', 'stop');
assert.equal(commands.length, 1); assert(commands[0].path.endsWith('/components/stop'));
assert.deepEqual(commands[0].body, { directory, component: 'Api', expectedInstanceId: 'exact-instance' });
missing.state = null; missing.intent = { componentCommands: { Api: { kind: 'stop', body: { expectedInstanceId: 'original' } } } };
assert(shouldReadSummary(missing)); assert(missing.render().includes('Проверить'));
assert.equal(missing.intent.componentCommands.Api.body.expectedInstanceId, 'original');
missing.intent = { componentActions: { original: { operationId: 'original-action' } } }; assert(shouldReadSummary(missing));
for (const status of ['Unknown', 'Starting', 'Stopping']) {
  missing.intent = {}; missing.state = state({ services: [service({ state: status })] }); assert(shouldReadSummary(missing), status);
}
missing.state = null; missing.observations.sources.set('owner', { value: { runs: [{ active: true }] } });
assert(shouldReadSummary(missing), 'Independent active evidence must still permit management reads');
assert(worktreeUnavailable({ exists: true, prunable: true }));
assert(!worktreeUnavailable(undefined));
const restored = widget({ exists: true, available: true }); restored.request = async () => state();
await restored.load(); assert(restored.state, 'Restored and toolbar contexts retain ordinary reads');
assert(restored.componentCommands.can(restored.state.services[0], 'start'));
const late = widget({ exists: true, available: true }); let reply;
late.request = () => new Promise(resolve => { reply = resolve; }); const read = late.load();
late.context = { ...late.context, directory: directory + '-other' }; late.address = 'new-address';
reply(state()); await read; assert.equal(late.state, null, 'Old-address reply must not apply');
console.log('PASS actual unavailable summary renderer/lifecycle and command guards: no automatic missing-path read, explicit retry, last-good, Start blocked, exact Stop/receipts retained, restoration and late response fences (not visual proof)');
