import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import ts from '../../src/TodoGraph.WebApp/node_modules/typescript/lib/typescript.js';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const modules = new Map();
for (const name of ['ai-model-preferences', 'ai-profile-controller']) {
  const text = await readFile(`src/ui/${name}.ts`, 'utf8');
  const js = ts.transpileModule(text, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText;
  const module = { exports: {} }; new Function('require', 'module', 'exports', js)(path => modules.get(path.replace('./', '')), module, module.exports); modules.set(name, module.exports);
}
const { AiProfileController } = modules.get('ai-profile-controller');
const { saveAiModelPreference } = modules.get('ai-model-preferences');
const baseline = { model: 'fixture/fast', variant: 'low' };
const models = [{ id: 'fixture/fast', variants: ['low'] }, { id: 'fixture/deep', variants: ['high'] }];
const storage = new Map(); globalThis.localStorage = { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value) };
let resource = { profile: baseline, source: 'project', revision: 0, hasOverride: false }, failure = false, writes = [];
const api = { async request(path, body) {
  if (path === '/api/opencode/models') return structuredClone(models);
  if (body === undefined) return structuredClone(resource);
  writes.push(structuredClone(body));
  if (failure) throw new Error('Owned save failure');
  if (body.expectedRevision !== resource.revision) throw new Error('Revision conflict');
  resource = { profile: body.profile ?? baseline, source: body.profile ? 'worktree' : 'project', hasOverride: !!body.profile, revision: resource.revision + 1 };
  return structuredClone(resource);
} };
const controllers = [];
function create(address) { const controller = new AiProfileController(address, () => {}, api); controllers.push(controller); return controller; }
try {
  const address = { projectId: 'project', pluginId: 'plugin', purpose: 'review', directory: 'C:/fixture' };
  const controller = create(address); await controller.load();
  assert.equal(writes.length, 0); assert(controller.ready); assert.equal(controller.sourceLabel, 'Из настроек проекта');
  controller.chooseModel('fixture/deep'); assert.equal(controller.state.variant, ''); assert(!controller.ready);
  controller.chooseVariant('high'); failure = true; await controller.save();
  assert.equal(controller.state.model, 'fixture/deep'); assert.equal(controller.state.variant, 'high'); assert(controller.state.error); assert.equal(controller.state.revision, 0);
  failure = false; await controller.save(); assert(controller.ready); assert.equal(controller.state.source, 'worktree'); assert.equal(controller.state.revision, 1);
  controller.chooseModel('fixture/fast'); controller.chooseVariant('low');
  resource = { profile: { model: 'fixture/deep', variant: '' }, source: 'worktree', hasOverride: true, revision: 2 };
  await controller.save(); assert(controller.state.error); await controller.load();
  assert.equal(controller.state.model, 'fixture/fast'); assert.equal(controller.state.variant, 'low'); assert.equal(controller.state.saved.model, 'fixture/deep'); assert.equal(controller.state.revision, 2); assert(controller.state.dirty);
  await controller.save(); assert(controller.ready);
  controller.chooseVariant('unavailable'); assert(controller.invalid); const count = writes.length; await controller.save(); assert.equal(writes.length, count); assert.equal(controller.state.variant, 'unavailable');
  await controller.save(true); assert.equal(controller.state.source, 'project'); assert(!controller.state.hasOverride);

  saveAiModelPreference('chat', 'legacy-project', 'C:/legacy', { model: 'fixture/deep', variant: 'high' });
  resource = { profile: baseline, source: 'project', revision: 0, hasOverride: false };
  const legacyAddress = { projectId: 'legacy-project', pluginId: 'plugin', purpose: 'chat', directory: 'C:/legacy', legacyPurpose: 'chat' };
  const beforeLegacy = writes.length, legacy = create(legacyAddress); await legacy.load();
  assert.equal(writes.length, beforeLegacy); assert.equal(legacy.state.model, 'fixture/deep'); assert(legacy.state.dirty); assert(!legacy.ready); assert.equal(legacy.state.source, 'browser');
  const newWorktree = create({ ...legacyAddress, directory: 'C:/new-worktree' }); await newWorktree.load();
  assert.equal(newWorktree.state.model, 'fixture/fast'); assert(!newWorktree.state.dirty, 'A legacy last-project choice must not mask the common default in a new worktree');
  await legacy.save(true); const restored = create(legacyAddress); await restored.load();
  assert.equal(restored.state.model, 'fixture/fast'); assert(!restored.state.dirty, 'Legacy choice resurrected after explicit reset');

  resource = { profile: { model: 'fixture/absent', variant: 'high' }, source: 'worktree', revision: 7, hasOverride: true };
  const unavailable = create(address); await unavailable.load(); assert(!unavailable.ready); assert(unavailable.invalid); assert.equal(unavailable.state.model, 'fixture/absent'); assert.equal(unavailable.state.variant, 'high');
  let release; const delayed = new Promise(resolve => release = resolve); let calls = 0;
  const disposed = new AiProfileController(address, () => calls++, { async request(path) { await delayed; return path.includes('/models') ? models : resource; } });
  const pending = disposed.load(); disposed.dispose(); const before = calls; release(); await pending; assert.equal(calls, before, 'Late response updated a disposed address');
  const unsupported = new AiProfileController(address, () => {}, { async request(path) { return path.includes('/models') ? models : {}; } }); controllers.push(unsupported);
  await unsupported.load(); assert(!unsupported.state.loaded && !!unsupported.state.error, 'An HTML/empty legacy fallback must not pretend to be an unset profile');
  console.log('PASS AI profile UI controller: no writes on restore, legacy explicit migration/reset, inheritance, atomic pairs, unavailable catalog, save drafts/conflicts and late-response disposal.');
} finally { controllers.forEach(controller => controller.dispose()); delete globalThis.localStorage; }
