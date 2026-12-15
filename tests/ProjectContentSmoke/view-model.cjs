const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');

(async () => {
  const root = path.resolve('src/TodoGraph.WebApp');
  const built = await build({ absWorkingDir: root, bundle: true, write: false, format: 'cjs', platform: 'node',
    stdin: { resolveDir: root, contents: `import '@angular/compiler';
      export { signal } from '@angular/core';
      export { PluginSlotViewModel } from './src/app/shared/plugins/plugin-slot/entities/plugin-slot.view-model';
      export { ProjectContentViewModel } from './src/app/pages/project-content-page/entities/project-content.view-model';` } });
  const module = { exports: {} }; new Function('module', 'exports', 'require', built.outputFiles[0].text)(module, module.exports, require);
  const { signal, PluginSlotViewModel, ProjectContentViewModel } = module.exports;
  const first = '11111111-1111-1111-1111-111111111111', second = '22222222-2222-2222-2222-222222222222';
  const contribution = { slot: 'project.content', entry: '/api/plugins/screen-proof/assets/main.js', element: 'tg-screen-proof', order: 10 };
  const catalog = { projectId: first, plugins: [{ id: 'screen-proof', enabled: true, reason: null }] };
  const confirmed = { catalog, updatedAt: 1234 };
  const service = { catalog: signal({ apiVersion: 1, errors: [], plugins: [{ id: 'screen-proof', ownerProjectId: first, contributions: [contribution] }] }),
    error: signal(null), projectStates: signal(new Map()), load: async () => {}, loadProject: async () => {} };
  const vm = new PluginSlotViewModel(service); vm.slot.set('project.content'); vm.context.set({ projectId: first, epoch: 1, active: true });
  assert.equal(vm.persistentSurface(), true, 'Project screen must preserve its mounted lifetime across background reads');
  assert.equal(vm.loading(), true); assert.equal(vm.managed(), true); assert.deepEqual(vm.contributions(), []);
  service.projectStates.set(new Map([[first, { catalog, confirmed, loading: false, error: null }]]));
  assert.equal(vm.contributions().length, 1, 'Project screen does not require a fictitious worktree directory');
  vm.hasMounted.set(true);
  service.projectStates.set(new Map([[first, { catalog, confirmed, loading: true, error: null }]]));
  assert.equal(vm.loading(), false); assert.equal(vm.holdImports(), true); assert.equal(vm.contributions().length, 1);
  service.projectStates.set(new Map([[first, { catalog: null, confirmed, loading: false, error: 'Owned read failure' }]]));
  assert.equal(vm.contributions().length, 1); assert.equal(vm.stale(), true); assert.equal(vm.availabilityUpdatedAt(), 1234); assert.equal(vm.holdImports(), true);
  const disabled = { projectId: first, plugins: [{ id: 'screen-proof', enabled: false, reason: 'Плагин отключён для этого проекта.' }] };
  service.projectStates.set(new Map([[first, { catalog: disabled, confirmed: { catalog: disabled, updatedAt: 2345 }, loading: false, error: null }]]));
  assert.deepEqual(vm.contributions(), []); assert.match(vm.disabledReason(), /отключён/); assert.equal(vm.managed(), true, 'Disabled owner cannot select a legacy screen');
  service.projectStates.set(new Map([[first, { catalog, confirmed, loading: false, error: null }], [second, { catalog: { projectId: second, plugins: [] }, loading: false, error: null }]]));
  vm.context.set({ projectId: second, epoch: 2, active: true }); assert.deepEqual(vm.contributions(), [], 'Foreign ownership must be checked before mounting');
  vm.context.set({ projectId: '', application: true }); assert.deepEqual(vm.contributions(), [], 'Project content must never become global');
  vm.context.set({ projectId: first, epoch: 3, active: true }); assert.equal(vm.contributions().length, 1);
  let routeChanged, unsubscribed = false;
  const page = new ProjectContentViewModel({ paramMap: { subscribe(callback) {
    routeChanged = callback; callback({ get: () => first }); return { unsubscribe() { unsubscribed = true; } };
  } } });
  assert.deepEqual(page.context(), { projectId: first, epoch: 1, active: true });
  page.setManaged(false); routeChanged({ get: () => first }); assert.equal(page.managed(), false, 'An unchanged route must not reset content');
  routeChanged({ get: () => second }); assert.equal(page.managed(), true); assert.deepEqual(page.context(), { projectId: second, epoch: 2, active: true });
  page.dispose(); routeChanged({ get: () => first }); page.setManaged(false);
  assert.equal(unsubscribed, true); assert.equal(page.projectId(), second); assert.equal(page.managed(), true, 'Disposed route cannot accept late outputs');
  console.log('PASS project.content VM: project-only ownership, initial loading, persistent background/error/draft lifetime, last confirmed time, disabled/no fallback and re-enable.');
})().catch(error => { console.error(error); process.exitCode = 1; });
