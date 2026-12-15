const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');

(async () => {
  const root = path.resolve('src/TodoGraph.WebApp');
  const built = await build({ absWorkingDir: root, bundle: true, write: false, format: 'cjs', platform: 'node',
    stdin: { resolveDir: root, contents: `import '@angular/compiler';
      export { signal } from '@angular/core';
      export { PluginService } from './src/app/shared/plugins/plugin.service';
      export { ProjectContributionsViewModel } from './src/app/shared/plugins/project-contributions.view-model';
      export { ProjectExtensionViewModel } from './src/app/pages/project-extension-page/entities/project-extension.view-model';
      export { WorktreePluginTabsViewModel } from './src/app/pages/worktree-page/entities/worktree-plugin-tabs.view-model';
      export { comparePluginContributions } from './src/app/shared/plugins/plugin-contribution-order';
      export { readPluginNavigationIntent } from './src/app/shared/plugins/plugin-navigation';
       export { PluginSlotViewModel } from './src/app/shared/plugins/plugin-slot/entities/plugin-slot.view-model';
       export { PluginPageViewModel } from './src/app/pages/plugin-page/entities/plugin.view-model';
      export { ProjectPluginsViewModel } from './src/app/pages/project-settings-page/entities/project-plugins.view-model';` } });
  const module = { exports: {} }; new Function('module', 'exports', 'require', built.outputFiles[0].text)(module, module.exports, require);
   const { signal, PluginService, PluginSlotViewModel, PluginPageViewModel, ProjectPluginsViewModel, ProjectContributionsViewModel, ProjectExtensionViewModel, WorktreePluginTabsViewModel, comparePluginContributions, readPluginNavigationIntent } = module.exports;
  const broadcasts = [];
  global.BroadcastChannel = class { postMessage(value) { broadcasts.push(value); } };
  const first = '00000000-0000-0000-0000-000000000001', second = '00000000-0000-0000-0000-000000000002';
  const catalogs = new Map([first, second].map(projectId => [projectId, { projectId, plugins: [
    { id: 'git-changes', name: 'Изменения', version: '1.0.0', enabled: true, configuredEnabled: true, available: true, reason: null },
  ] }]));
  let deferRead = null, deferSave = null, failRead = false, failSave = false; const writes = [];
  const json = value => new Response(JSON.stringify(value), { headers: { 'Content-Type': 'application/json' } });
  global.fetch = async (url, options) => {
    if (url === '/api/plugins') return json({ apiVersion: 1, plugins: [{ id: 'git-changes', name: 'Изменения', version: '1.0.0',
      contributions: [{ slot: 'worktree.changes', entry: '/api/plugins/git-changes/assets/main.js', element: 'tg-changes', order: 10 }] }], errors: [] });
    const id = url.split('/')[4];
    if (options?.method === 'POST') {
      writes.push({ url, ...JSON.parse(options.body) });
      if (deferSave) await deferSave;
      if (failSave) return new Response('', { status: 503 });
      const enabled = JSON.parse(options.body).enabled;
      const current = catalogs.get(id); const next = { ...current, plugins: current.plugins.map(plugin => ({ ...plugin, configuredEnabled: enabled, enabled, reason: enabled ? null : 'Плагин отключён для этого проекта.' })) };
      catalogs.set(id, next); return json(next);
    }
    const captured = structuredClone(catalogs.get(id));
    if (deferRead) await deferRead;
    return failRead ? new Response('', { status: 503 }) : json(captured);
  };
  const service = new PluginService(), slot = new PluginSlotViewModel(service), other = new PluginSlotViewModel(service);
  slot.slot.set('worktree.changes'); slot.context.set({ projectId: first });
  other.slot.set('worktree.changes'); other.context.set({ projectId: second });
  assert.equal(slot.loading(), true); assert.equal(slot.managed(), true); assert.equal(slot.contributions().length, 0);
  await Promise.all([service.loadProject(first), service.loadProject(second)]);
  assert.equal(slot.loading(), false); assert.equal(slot.contributions().length, 1); assert.equal(other.contributions().length, 1);
  const vm = new ProjectPluginsViewModel(service, first);
  assert.equal(vm.confirmed(), true);
  vm.setQuery('ИЗМЕН'); vm.setFilter('enabled');
  assert.equal(vm.visiblePlugins().length, 1, 'Case-insensitive name search');
  let release; deferSave = new Promise(resolve => release = resolve);
  const saving = vm.toggle(vm.plugins()[0]);
  assert.equal(vm.busy(), 'git-changes'); assert.equal(vm.loading(), true);
  assert.equal(vm.plugins()[0].configuredEnabled, true, 'No optimistic state');
  assert.equal(slot.contributions().length, 0, 'Dependent UI is blocked while saving');
  await vm.toggle(vm.plugins()[0]); assert.equal(writes.length, 1, 'Busy guard');
  release(); await saving; deferSave = null;
  assert.equal(slot.contributions().length, 0); assert.equal(slot.managed(), true, 'Explicit disable must not enable legacy fallback');
  assert.match(slot.disabledReason(), /отключён/); assert.equal(other.contributions().length, 1);
  assert.deepEqual(broadcasts, [first]);
  assert.equal(vm.query(), 'ИЗМЕН'); assert.equal(vm.filter(), 'enabled');
  assert.equal(vm.visiblePlugins().length, 0, 'Confirmed disable updates effective filter');
  // A pre-save GET completing late cannot overwrite the confirmed mutation response.
  let finishRead; deferRead = new Promise(resolve => finishRead = resolve);
  const stale = service.loadProject(first, true); await Promise.resolve(); await Promise.resolve();
  await service.setProjectEnabled(first, 'git-changes', true);
  finishRead(); await stale; deferRead = null;
  assert.equal(slot.contributions().length, 1, 'Stale read undid re-enable');
  failSave = true; await vm.toggle(vm.plugins()[0]); failSave = false;
  assert.match(vm.error(), /подтвердить/); assert.equal(vm.plugins().length, 0); assert.equal(slot.contributions().length, 0); assert.equal(slot.managed(), true);
  await vm.load(); assert.equal(slot.contributions().length, 1);
  const lastReadTime = service.projectStates().get(first).confirmed.updatedAt;
  assert(Number.isSafeInteger(lastReadTime), 'Successful GET must stamp its confirmed availability snapshot');
  failRead = true; await vm.load(); assert.match(vm.error(), /загрузить/); assert.equal(slot.managed(), true); assert.equal(slot.contributions().length, 0);
  assert.equal(service.projectStates().get(first).catalog, null, 'Legacy consumers keep their fail-closed error projection');
  assert.equal(service.projectStates().get(first).confirmed.updatedAt, lastReadTime, 'Failed read advanced last confirmed timestamp');
  assert.equal(service.projectStates().get(first).confirmed.catalog.plugins[0].enabled, true, 'Failed read lost last authoritative availability');
  failRead = false; await vm.load(); assert.equal(slot.contributions().length, 1);
  assert.equal(vm.query(), 'ИЗМЕН', 'Recoverable errors must not discard query');
  assert.equal(vm.filter(), 'enabled', 'Recoverable errors must not discard filter');
  slot.context.set({ projectId: second }); assert.equal(slot.contributions().length, 1, 'Project switch uses the new address');
  slot.context.set({ projectId: '', application: true }); assert.equal(slot.contributions().length, 1, 'Unscoped application contributions remain global');
  const globalCatalog = service.catalog();
  const scoped = { ...globalCatalog.plugins[0], id: 'owned-proof', ownerProjectId: first,
    contributions: [...globalCatalog.plugins[0].contributions, { slot: 'page', entry: '/api/plugins/owned-proof/assets/main.js', element: 'tg-proof-page', order: 10 }] };
  service.catalog.set({ ...globalCatalog, plugins: [...globalCatalog.plugins, scoped] });
  assert.equal(slot.contributions().length, 1, 'Unscoped slots must not import owned contributions');
  slot.context.set({ projectId: second }); assert.equal(slot.contributions().length, 1, 'Foreign slots must not consider owned contributions');
  const ownerCatalog = service.projectStates().get(first);
  service.projectStates.set(new Map(service.projectStates()).set(first, { ...ownerCatalog,
    catalog: { ...ownerCatalog.catalog, plugins: [...ownerCatalog.catalog.plugins, { ...ownerCatalog.catalog.plugins[0], id: 'owned-proof' }] } }));
  slot.context.set({ projectId: first }); assert.equal(slot.contributions().length, 2, 'Owner lost its installed contribution');
  slot.pluginId.set('owned-proof'); slot.context.set({ projectId: second });
  assert.equal(slot.contributions().length, 0); assert.equal(slot.managed(), true, 'Explicit foreign plugin ID must not enable legacy fallback');
  const projectPage = new PluginPageViewModel(service, { paramMap: { subscribe(callback) {
    callback({ get: () => 'owned-proof' }); return { unsubscribe() {} };
  } } });
  assert.equal(projectPage.plugin(), null, 'An owned package cannot become an unscoped extension page');
  projectPage.dispose();
  // New host surfaces discover per contribution identity, not per package; the
  // real PluginSlot remains the final availability/import enforcement boundary.
  const contributions = [
    { slot: 'project.tab', element: 'tg-project-one', entry: '/api/plugins/owned-proof/assets/one.js', title: 'Первый раздел', order: 1 },
    { slot: 'project.tab', element: 'tg-project-two', entry: '/api/plugins/owned-proof/assets/two.js', title: 'Второй раздел', order: 2 },
    { slot: 'worktree.panel', element: 'tg-panel-one', entry: '/api/plugins/owned-proof/assets/panel-one.js', title: 'Первая панель', order: 1 },
    { slot: 'worktree.panel', element: 'tg-panel-two', entry: '/api/plugins/owned-proof/assets/panel-two.js', title: 'Вторая панель', order: 2 },
  ];
  const loads = [], surfaceService = {
    catalog: signal({ apiVersion: 1, errors: [], plugins: [{ id: 'owned-proof', name: 'Пакет проекта', ownerProjectId: first, contributions }] }),
    error: signal(null), projectStates: signal(new Map([[first, { loading: false, error: null,
      catalog: { projectId: first, plugins: [{ id: 'owned-proof', enabled: true, reason: null }] } }],
      [second, { loading: false, error: null, catalog: { projectId: second, plugins: [] } }]])),
    load: async () => {}, loadProject: async (id, refresh) => { loads.push({ id, refresh }); },
  };
  const address = signal(first);
  const links = new ProjectContributionsViewModel(surfaceService, address, 'project.tab');
  const panels = new ProjectContributionsViewModel(surfaceService, address, 'worktree.panel');
  assert.deepEqual(links.available().map(item => item.key), ['owned-proof:tg-project-one', 'owned-proof:tg-project-two']);
  assert.deepEqual(panels.available().map(item => item.element), ['tg-panel-one', 'tg-panel-two']);
  address.set(second); assert.equal(links.entries().length, 0); assert.equal(panels.available().length, 0, 'Foreign project discovers no owned surface');
  address.set(first);
  let paramsChanged, unsubscribed = false, finishProjects;
  const api = { listProjects: () => new Promise(resolve => finishProjects = resolve) };
  const extension = new ProjectExtensionViewModel(api, surfaceService, { paramMap: { subscribe(callback) {
    paramsChanged = callback; callback({ get: key => ({ projectId: first, pluginId: 'owned-proof', element: 'tg-project-one' })[key] });
    return { unsubscribe() { unsubscribed = true; } };
  } } });
  finishProjects([{ id: first, name: 'Первый проект', fullPath: 'D:/fixture/first' }]); await Promise.resolve();
  assert.equal(extension.mounted().length, 1); assert.equal(extension.title(), 'Первый раздел');
  assert.deepEqual(extension.context(), { projectId: first, directory: 'D:/fixture/first', repositoryPath: 'D:/fixture/first', epoch: 1, active: true });
  const firstState = surfaceService.projectStates().get(first);
  const firstConfirmed = { catalog: firstState.catalog, updatedAt: 1000 };
  const panelSlot = new PluginSlotViewModel(surfaceService);
  panelSlot.slot.set('worktree.panel'); panelSlot.pluginId.set('owned-proof'); panelSlot.element.set('tg-panel-one'); panelSlot.context.set({ projectId: first, directory: 'D:/fixture/first' });
  panelSlot.hasMounted.set(true);
  surfaceService.projectStates.set(new Map(surfaceService.projectStates()).set(first, { ...firstState, confirmed: firstConfirmed, loading: true }));
  assert.equal(panels.available().length, 2, 'Background availability read removed discovered panels');
  assert.equal(extension.mounted().length, 1, 'Background availability read unmounted selected project content');
  assert.equal(panelSlot.contributions().length, 1, 'Mounted surface lost its confirmed candidate during background read');
  assert.equal(panelSlot.holdImports(), true, 'A pending availability read must not admit new imports');
  assert.equal(panelSlot.loading(), false, 'Mounted surface must not flash an initial loader during background read');
  surfaceService.projectStates.set(new Map(surfaceService.projectStates()).set(first, { catalog: null, confirmed: firstConfirmed, loading: false, error: 'Не удалось загрузить плагины проекта.' }));
  assert.equal(panels.available().length, 2, 'Failed background read discarded last confirmed panels');
  assert.equal(extension.mounted().length, 1, 'Failed background read discarded selected project content');
  assert.equal(panelSlot.contributions().length, 1); assert.equal(panelSlot.holdImports(), true);
  assert.equal(panels.updatedAt(), 1000, 'Failed read must not advance last successful availability time');
  const unknownSlot = new PluginSlotViewModel(surfaceService);
  unknownSlot.slot.set('worktree.panel'); unknownSlot.pluginId.set('owned-proof'); unknownSlot.context.set({ projectId: second });
  assert.equal(unknownSlot.contributions().length, 0, 'Foreign initial scope admitted a contribution');
  assert.equal(unknownSlot.hasMounted(), false);
  surfaceService.projectStates.set(new Map(surfaceService.projectStates()).set(first, { catalog: null, loading: true, error: null }));
  assert.equal(panels.available().length, 0, 'Unknown first load must remain fail-closed');
  assert.equal(panelSlot.contributions().length, 0);
  surfaceService.projectStates.set(new Map(surfaceService.projectStates()).set(first, firstState));
  surfaceService.projectStates.set(new Map(surfaceService.projectStates()).set(first, { ...firstState,
    catalog: { projectId: first, plugins: [{ id: 'owned-proof', enabled: false, reason: 'Плагин отключён для этого проекта.' }] } }));
  assert.match(extension.unavailable(), /отключён/); assert.equal(extension.mounted().length, 0); assert.equal(extension.title(), 'Первый раздел', 'Disabled selection retains its heading, not another section');
  surfaceService.projectStates.set(new Map(surfaceService.projectStates()).set(first, firstState));
  paramsChanged({ get: key => ({ projectId: first, pluginId: 'owned-proof', element: 'tg-project-two' })[key] });
  const lateProjects = finishProjects;
  paramsChanged({ get: key => ({ projectId: second, pluginId: 'owned-proof', element: 'tg-project-two' })[key] });
  lateProjects([{ id: first, name: 'Старый проект', fullPath: 'D:/fixture/old' }]); await Promise.resolve();
  assert.equal(extension.context().projectId, second); assert.equal(extension.context().directory, undefined, 'Late project metadata crossed route scope');
  assert.equal(extension.mounted().length, 0); assert.match(extension.unavailable(), /принадлежность/);
  extension.dispose(); finishProjects([{ id: second, name: 'Второй проект', fullPath: 'D:/fixture/second' }]); await Promise.resolve();
  assert.equal(unsubscribed, true); assert.equal(extension.context().directory, undefined, 'Disposed route accepted late metadata');
  const priorityEntries = [
    { pluginId: 'alpha-long', slot: 'worktree.tab', element: 'tg-test-z', order: 10 },
    { pluginId: 'alpha', slot: 'worktree.tab', element: 'tg-test-z', order: 10 },
    { pluginId: 'alpha', slot: 'worktree.tab', element: 'tg-test-a', order: 10 },
    { pluginId: 'alpha', slot: 'page', element: 'tg-test-z', order: 10 },
    { pluginId: 'zulu', slot: 'worktree.panel', element: 'tg-test-z', order: 0 },
  ];
  assert.deepEqual([...priorityEntries].sort(comparePluginContributions).map(item => `${item.pluginId}/${item.slot}/${item.element}`), [
    'zulu/worktree.panel/tg-test-z', 'alpha/page/tg-test-z', 'alpha/worktree.tab/tg-test-a', 'alpha/worktree.tab/tg-test-z', 'alpha-long/worktree.tab/tg-test-z'
  ], 'Contribution ordering must use priority then ordinal tuple (including prefix IDs), never locale/load order');
  const requested = signal('compat-view');
  const tabService = { ...surfaceService, catalog: signal({ apiVersion: 1, errors: [], plugins: [] }),
    projectStates: signal(new Map([[first, { catalog: null, loading: true, error: null }]])) };
  const tabs = new WorktreePluginTabsViewModel(tabService, first, requested);
  tabs.visit(requested());
  assert.equal(tabs.resolved(), 'compat-view'); assert.equal(tabs.selected(), true); assert.equal(tabs.unavailable(), null);
  assert.equal(tabs.mounted().length, 0, 'Initial unknown alias availability must not mount a contribution');
  const tabContribution = (element, aliases) => ({ slot: 'worktree.tab', entry: '/fixture/' + element + '.js', element, title: element, order: 10, aliases });
  tabService.catalog.set({ apiVersion: 1, errors: [], plugins: [
    { id: 'alpha-long', name: 'Loaded first', contributions: [tabContribution('tg-test-long', ['collision-view'])] },
    { id: 'foreign-tabs', name: 'Foreign', ownerProjectId: second, contributions: [tabContribution('tg-test-foreign', ['compat-view'])] },
    { id: 'alpha', name: 'Loaded last', contributions: [tabContribution('tg-test-z', ['compat-view', 'collision-view']), tabContribution('tg-test-a', [])] },
  ] });
  assert.equal(tabs.resolved(), 'plugin:alpha:tg-test-z', 'Late discovery lost the requested alias');
  const tabCatalog = { projectId: first, plugins: [{ id: 'alpha', enabled: true }, { id: 'alpha-long', enabled: true }] };
  tabService.projectStates.set(new Map([[first, { catalog: tabCatalog, loading: false, error: null }]]));
  assert.deepEqual(tabs.visible().map(item => item.key), ['plugin:alpha:tg-test-a', 'plugin:alpha:tg-test-z', 'plugin:alpha-long:tg-test-long']);
  assert.deepEqual(tabs.mounted().map(item => item.key), ['plugin:alpha:tg-test-z'], 'Alias resolution must mount only its actual contribution');
  tabs.visit(requested()); requested.set('changes');
  assert.equal(tabs.resolved(), 'changes'); assert.equal(tabs.selected(), false);
  assert.deepEqual(tabs.mounted().map(item => item.key), ['plugin:alpha:tg-test-z'], 'Alias-opened tab draft must survive ordinary switching');
  requested.set('collision-view'); assert.equal(tabs.selectedTab(), null); assert.match(tabs.unavailable(), /неоднозначен/); assert.equal(tabs.resolved(), 'collision-view');
  requested.set('missing-view'); assert.match(tabs.unavailable(), /недоступна/); assert.equal(tabs.resolved(), 'missing-view', 'Unknown alias must not silently select Chat');
  requested.set('compat-view');
  tabService.projectStates.set(new Map([[first, { catalog: { ...tabCatalog, plugins: [{ id: 'alpha', enabled: false, reason: 'Disabled fixture' }, { id: 'alpha-long', enabled: true }] }, loading: false, error: null }]]));
  assert.equal(tabs.resolved(), 'plugin:alpha:tg-test-z'); assert.match(tabs.unavailable(), /Disabled fixture/); assert.equal(tabs.mounted().length, 0);
  assert.equal(WorktreePluginTabsViewModel.parse('compat-view'), 'compat-view');
  assert.equal(WorktreePluginTabsViewModel.parse(null), 'work');
  const navigation = { slot: 'worktree.tab', alias: 'fixture-review', query: { selection: 'unchanged' }, fragment: 'fixture-anchor' };
  const navigationCopy = readPluginNavigationIntent(navigation);
  assert.deepEqual(navigationCopy, navigation); assert.notEqual(navigationCopy, navigation); assert.notEqual(navigationCopy.query, navigation.query);
  for (const intent of [
    { ...navigation, url: '/projects/foreign' }, { ...navigation, projectId: second }, { ...navigation, slot: 'project.tab' },
    { ...navigation, alias: 'work' }, { ...navigation, alias: 'changes' }, { ...navigation, alias: 'plugin:foreign:tg-tab' },
    ...['projectId', 'directory', 'tab', 'root', 'repositoryPath', 'DIRECTORY', 'constructor'].map(key => ({ ...navigation, query: { [key]: 'override' } })),
    { ...navigation, query: { selection: 1 } }, { ...navigation, query: { selection: 'x'.repeat(1025) } },
    { ...navigation, query: Object.fromEntries(Array.from({ length: 17 }, (_, index) => ['key' + index, 'value'])) },
    { ...navigation, query: { one: 'x'.repeat(1024), two: 'x'.repeat(1024), three: 'x'.repeat(1024), four: 'x'.repeat(1024) } },
    { ...navigation, fragment: '\n' }, { ...navigation, fragment: 'x'.repeat(257) }, { ...navigation, [Symbol('unknown')]: true },
  ]) assert.equal(readPluginNavigationIntent(intent), null, 'Host must independently reject malformed or address-changing navigation data');
  const cases = [
    { id: 'alpha', name: 'Первый плагин', version: '2.1.3', enabled: true, configuredEnabled: true, available: true, reason: null },
    { id: 'beta', name: 'Второй плагин', version: '1.0.0', enabled: false, configuredEnabled: true, available: true, reason: 'Зависимость недоступна' },
    { id: 'gamma', name: 'Третий плагин', version: '1.0.0', enabled: false, configuredEnabled: true, available: false, reason: 'Не загружен' },
  ];
  service.projectStates.set(new Map(service.projectStates()).set(second, { loading: false, error: null, catalog: { projectId: second, plugins: cases } }));
  const list = new ProjectPluginsViewModel(service, second);
  assert.deepEqual(list.counts(), { all: 3, enabled: 1, inactive: 2 });
  list.setQuery('  ALPHA  '); assert.equal(list.visiblePlugins()[0].id, 'alpha');
  list.setQuery('2.1'); assert.equal(list.visiblePlugins()[0].id, 'alpha');
  list.setQuery(''); list.setFilter('inactive'); assert.deepEqual(list.visiblePlugins().map(item => item.id), ['beta', 'gamma']);
  assert.equal(list.statusLabel(cases[1]), 'Зависимость недоступна'); assert.equal(list.statusLabel(cases[2]), 'Не загружен');
  list.resetFilters(); assert.equal(list.visiblePlugins().length, 3);
  service.projectStates.set(new Map(service.projectStates()).set(second, { loading: true, error: null, catalog: null }));
  assert.equal(list.confirmed(), false, 'Initial loading has no confirmed counters');
  console.log('PASS project plugins VM/service: loading, receipt-only save, busy guard, project isolation, managed/no fallback, stale GET, failed save/read, recovery and unscoped contributions.');
})().catch(error => { console.error(error); process.exitCode = 1; });
