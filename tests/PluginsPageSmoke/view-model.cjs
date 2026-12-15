const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');

(async () => {
  const root = path.resolve('src/TodoGraph.WebApp');
  const built = await build({ absWorkingDir: root, bundle: true, write: false, format: 'cjs', platform: 'node',
    stdin: { resolveDir: root, contents: `import '@angular/compiler'; export { signal } from '@angular/core';
      export { PluginsViewModel } from './src/app/pages/plugins-page/entities/plugins.view-model';
      export { PluginSlotViewModel } from './src/app/shared/plugins/plugin-slot/entities/plugin-slot.view-model';` } });
  const module = { exports: {} };
  new Function('module', 'exports', 'require', built.outputFiles[0].text)(module, module.exports, require);
  const { signal, PluginsViewModel, PluginSlotViewModel } = module.exports;
  const catalog = signal({ apiVersion: 1, plugins: [
    { id: 'custom-plugin', name: 'Длинное имя внешнего пакета', version: '2.0.0', contributions: [{ slot: 'external.custom', element: 'custom-plugin', entry: 'main.js', order: 1 }] },
    { id: 'constructor', name: 'Пакет с допустимым ID constructor', version: '1.0.0', ownerProjectId: 'owned-project', ownerProjectName: 'Свой проект', contributions: [
      ...['repository.row-actions', 'worktree.toolbar', 'worktree.tab', 'worktree.tab'].map((slot, index) => ({ slot, element: `owned-${index}`, entry: 'main.js', order: index })),
    ] },
  ], errors: [{ id: 'disabled-package', state: 'Disabled', message: 'disabled' }, { id: 'broken-package', state: 'Failed', message: 'broken' }] });
  let complete;
  const calls = [];
  const service = { catalog, error: signal(null), load: async () => {}, setEnabled: async (id, enabled) => {
    calls.push({ id, enabled }); await new Promise(resolve => complete = resolve);
  } };
  const vm = new PluginsViewModel(service);
  await Promise.resolve(); await Promise.resolve();
  assert.equal(vm.loading(), false);
  assert.equal(vm.total(), 4);
  assert.equal(vm.selected().id, 'custom-plugin');
  assert.deepEqual(vm.selected().interfaceLocations, ['Точка интерфейса «external.custom»']);
  assert.equal(vm.selected().description, null, 'UI locations are not a plugin description');
  assert.equal(vm.selected().scope, 'TodoGraph в целом');
  assert.equal(vm.entries()[1].scope, 'Проект «Свой проект»');
  assert.deepEqual(vm.entries()[1].interfaceLocations, ['Действия в строке worktree', 'Панель действий worktree', 'Вкладка worktree'], 'Distinct locations appear once');
  assert.equal(vm.entries()[2].scope, null, 'Unknown ownership is not presented as global');
  vm.search('Свой проект'); assert.equal(vm.selected().id, 'constructor');
  vm.search('Панель действий worktree'); assert.equal(vm.selected().id, 'constructor');
  vm.resetFilters();
  assert.equal(vm.entries()[1].enabled, true, 'Valid IDs must not inherit Object prototype members');
  assert.equal(vm.entries()[1].pendingLabel, null);
  vm.search('CONSTRUCTOR'); assert.equal(vm.visible().length, 1); assert.equal(vm.selected().id, 'constructor');
  const saving = vm.toggle(vm.selected());
  assert.equal(vm.busy(), 'constructor');
  assert.equal(vm.selected().enabled, true, 'No optimistic state before receipt');
  await vm.toggle(vm.selected()); assert.equal(calls.length, 1, 'Concurrent toggles are guarded');
  complete(); await saving;
  assert.deepEqual(calls, [{ id: 'constructor', enabled: false }]);
  assert.equal(vm.busy(), null);
  assert.equal(vm.selected().enabled, false);
  assert.equal(vm.selected().status, 'Включён', 'Loaded status is not hot-unloaded');
  assert.equal(vm.selected().pendingLabel, 'Отключится после перезапуска');
  vm.resetFilters(); vm.setFilter('failed');
  assert.equal(vm.selected().id, 'broken-package');
  await vm.toggle(vm.selected()); assert.equal(calls.length, 1, 'No enabled request for failed package');
  vm.setFilter('disabled'); assert.equal(vm.selected().version, null);
  vm.search('нет-совпадений'); assert.equal(vm.selected(), null);
  vm.resetFilters(); assert.equal(vm.visible().length, 4);
  const settingsSlot = (element) => ({ slot: 'plugin.settings', element, entry: 'main.js', order: 1 });
  catalog.set({ apiVersion: 1, plugins: [
    { id: 'first', name: 'Первый', version: '1', contributions: [settingsSlot('first-settings')] },
    { id: 'second', name: 'Второй', version: '1', contributions: [settingsSlot('second-settings')] },
    { id: 'owned', name: 'Проектный', version: '1', ownerProjectId: 'owned-project', contributions: [settingsSlot('owned-settings')] },
  ], errors: [{ id: 'off', state: 'Disabled', message: 'disabled' }] });
  assert.equal(vm.entries()[0].hasSettings, true);
  assert.equal(vm.entries()[2].hasSettings, false, 'Project-owned code is not imported in a global settings page');
  assert.equal(vm.entries()[3].hasSettings, false, 'Disabled packages do not mount settings');
  assert.deepEqual(vm.settingsContext, { projectId: '', application: true });
  const slots = new PluginSlotViewModel(service); slots.slot.set('plugin.settings'); slots.context.set(vm.settingsContext); slots.pluginId.set('second');
  assert.deepEqual(slots.contributions().map(item => item.element), ['second-settings'], 'Settings mount only from the selected package');
  slots.pluginId.set('owned'); assert.deepEqual(slots.contributions(), [], 'Generic slot preserves ownership in application scope');
  console.log('PASS plugin page VM: generic slots/IDs, selection/filter, receipt-only switch, busy guard and unchanged live status.');
})().catch(error => { console.error(error); process.exitCode = 1; });
