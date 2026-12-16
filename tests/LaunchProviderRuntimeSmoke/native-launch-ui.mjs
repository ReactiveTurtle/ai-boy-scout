import assert from 'node:assert/strict';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const root = process.argv[2];
const { NativeLaunch } = await import(pathToFileURL(root + '/native-launch.mjs'));
const { ComponentCommands, validateComponentIntents } = await import(pathToFileURL(root + '/component-commands.mjs'));
const { ActionCommands, validateActionIntents, actionKey } = await import(pathToFileURL(root + '/action-commands.mjs'));
const directory = 'C:\\owned\\linked', projectId = crypto.randomUUID();
const at = () => new Date().toISOString();
const host = { directory, providerId: 'service-management-launch', independentComponents: true, profileVersion: 'own-profile', bindingRevision: 1,
  services: ['ExtranetApi', 'ExtranetWeb', 'InternalApi', 'PublicApi', 'nginx'].map(name => ({ name, state: 'NotStarted', canStart: false, canStop: false, processIds: [], output: [], ports: [], actions: [] })) };
const source = { pluginId: host.providerId, available: true, descriptor: { launchCommands: { contract: 'application-launch-commands-v1', actions: [{ component: 'ExtranetWeb', id: 'rebuild-ui', contract: 'sm-ui-build-only-v1', title: 'Пересобрать UI' }] } },
  value: { state: 'ready', complete: true, catalogObservedAt: at(), runs: [] } };
const posts = [], reads = [], saved = [];
const w = { pluginId: host.providerId, projectId, directory, address: 'own-address', hostState: host, intent: {}, isConnected: true, observations: { values: [source], retry: async () => {} },
  requestUpdate() {}, current(address) { return address === this.address; }, save() { saved.push(structuredClone(this.intent)); return true; },
  updateProjection() { this.state = this.native.project(this.hostState); }, readLaunchState: async () => w.native.project(host), load: async () => {},
  startBlock: () => '', async request(path, options) {
    if (options?.method === 'POST') { posts.push({ path, body: JSON.parse(options.body), saved: structuredClone(saved.at(-1)) }); throw Object.assign(new Error('Own lost response after effect'), { status: 409 }); }
    reads.push(path); return this.reply;
  } };
w.native = new NativeLaunch(w); w.componentCommands = new ComponentCommands(w); w.actionCommands = new ActionCommands(w); w.updateProjection();
assert.equal(w.state.services.length, 5); assert(w.state.services.every(service => service.native && service.canStart));
source.value.complete = false; w.updateProjection(); assert(w.state.services.every(service => !service.canStart && !service.canStop)); source.value.complete = true;
source.value.catalogObservedAt = '2000-01-01T00:00:00Z'; w.updateProjection(); assert(w.state.services.every(service => service.state === 'Unknown')); source.value.catalogObservedAt = at();
const runId = crypto.randomUUID();
source.value.runs = [{ component: 'ExtranetWeb', mode: 'standalone', state: 'ready', active: true, runId, observedAt: at(), ownerPid: 123, checking: false }];
w.updateProjection(); let web = w.state.services[1]; assert(web.canStop && !web.canStart && web.instanceId === runId);
source.value.complete = false; w.updateProjection(); assert(w.state.services[1].canStop); assert(!w.state.services[0].canStart); source.value.complete = true;
source.value.runs[0].mode = 'managed'; w.updateProjection(); assert(!w.state.services[1].canStop); source.value.runs[0].mode = 'standalone';
source.value.runs[0].state = 'unreachable'; w.updateProjection(); assert.equal(w.state.services[1].state, 'Unknown'); source.value.runs[0].state = 'ready';
host.services[0].state = 'Unknown'; w.updateProjection(); assert(!w.state.services[0].native); host.services[0].state = 'NotStarted';
await w.componentCommands.send('ExtranetWeb', 'stop');
const pending = w.intent.componentCommands.ExtranetWeb;
assert.equal(posts.length, 1); assert(posts[0].path.endsWith('/launch-ui/stop')); assert.equal(posts[0].body.requestId, runId);
assert.equal(posts[0].saved.componentCommands.ExtranetWeb.body.requestId, runId); assert.equal(pending.mode, 'canonical-v1');
validateComponentIntents(w.intent.componentCommands, directory);
// HTTP409 не снимает намерение; reconciliation — только GET исходного UUID.
w.reply = { controlContract: 'service-management-launch-control-v1', outcome: 'observed', requestId: runId, runId, worktree: directory, component: 'ExtranetWeb', state: 'ready' };
await w.componentCommands.reconcile(); assert.equal(w.intent.componentCommands.ExtranetWeb, pending); assert.equal(posts.length, 1); assert(reads.at(-1).includes(runId));
w.reply.state = 'stopped'; await w.componentCommands.reconcile(); assert(!w.intent.componentCommands.ExtranetWeb); assert.equal(posts.length, 1);
// Build имеет отдельный UUID и не заменяет lifetime; потеря ответа сохраняет исходное намерение.
w.updateProjection(); await w.actionCommands.run('ExtranetWeb', 'rebuild-ui');
const key = actionKey('ExtranetWeb', 'rebuild-ui'), build = w.intent.componentActions[key];
validateActionIntents(w.intent.componentActions, directory);
assert(build && build.body.operationId !== runId); assert(posts.at(-1).path.endsWith('/launch-ui/rebuild-ui')); assert.equal(posts.at(-1).body.requestId, build.body.operationId);
w.reply = { controlContract: 'service-management-launch-control-v1', contract: 'sm-ui-build-only-v1', outcome: 'observed', requestId: build.body.operationId,
  operationId: build.body.operationId, component: 'ExtranetWeb', worktree: directory, state: 'building' };
await w.actionCommands.reconcile(); assert.equal(w.state.services[1].actions[0].operation.state, 'Running'); assert(!w.actionCommands.pending('ExtranetWeb', 'rebuild-ui'));
assert.equal(w.state.services[1].instanceId, runId); assert.equal(w.intent.componentActions[key], build);
w.reply.state = 'succeeded'; await w.actionCommands.reconcile(); assert(!w.intent.componentActions[key]); assert.equal(w.state.services[1].actions[0].operation.state, 'Succeeded');
assert.equal(posts.length, 2);
// Старые browser intents остаются валидны и адресуются прежним host receipt API.
const oldId = crypto.randomUUID();
w.intent.componentCommands.ExtranetApi = { kind: 'start', body: { directory, component: 'ExtranetApi', operationId: oldId, expectedProfileVersion: 'old', expectedBindingRevision: 1 } };
validateComponentIntents(w.intent.componentCommands, directory);
w.reply = { operationId: oldId, component: 'ExtranetApi', state: 'Unknown' }; await w.componentCommands.reconcile();
assert(reads.at(-1).includes('/components/operations/' + oldId)); assert.equal(posts.length, 2);
console.log('PASS project UI: five indicators, stale/unreachable/managed refusal, exact Stop UUID, lost-response GET-only, independent build UUID, legacy intents.');
