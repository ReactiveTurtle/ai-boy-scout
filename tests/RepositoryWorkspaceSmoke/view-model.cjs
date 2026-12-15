const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const root = path.resolve('src/TodoGraph.WebApp');
  const built = await build({ absWorkingDir: root, bundle: true, write: false, format: 'cjs', platform: 'node', stdin: { resolveDir: root,
    contents: `import '@angular/compiler'; export { BehaviorSubject } from 'rxjs';
       export { signal } from '@angular/core';
        export { WorktreeViewModel } from './src/app/pages/worktree-page/entities/worktree.view-model';
       export { PluginSlotViewModel } from './src/app/shared/plugins/plugin-slot/entities/plugin-slot.view-model';
       export { RepositoryViewModel } from './src/app/pages/repository-page/entities/repository.view-model';` } });
  const module = { exports: {} }; new Function('module', 'exports', 'require', built.outputFiles[0].text)(module, module.exports, require);
   const { BehaviorSubject, signal, WorktreeViewModel, RepositoryViewModel, PluginSlotViewModel } = module.exports;
   global.window = { matchMedia: () => ({ matches: true }), setTimeout, clearTimeout };
   global.localStorage = { getItem: () => null, setItem: () => {}, removeItem: () => {} };
   global.sessionStorage = global.localStorage;
  const params = values => ({ get: key => values[key] ?? null });
  let queryValues = { directory: 'repo/worktree', tab: 'changes' };
  const query = new BehaviorSubject(params(queryValues));
  const setQuery = values => { queryValues = { ...values }; route.snapshot.queryParamMap = params(queryValues); query.next(params(queryValues)); };
  const route = { snapshot: { paramMap: params({ projectId: 'repo' }), queryParamMap: query.value }, queryParamMap: query };
  const project = { id: 'repo', name: 'Repository', fullPath: 'repo' };
  const calls = [], navigations = [];
  let hold = null;
  const status = { state: 'Ready', branch: 'feature', worktreePath: 'repo/worktree', detached: false, isDirty: true, hasConflicts: false,
    operation: null, ahead: 0, behind: 0, originFetchedAt: null, originError: null, observedAt: new Date().toISOString() };
  const git = { status: async (_id, directory, base) => { calls.push(['status', directory, base]); return status; },
     changes: async (_id, directory, comparison) => { calls.push(['changes', directory, comparison]); if (hold) await hold.promise;
       return { state: 'Ready', comparison, files: [], baseRef: comparison, baseCommit: null, capturedAt: new Date().toISOString() }; },
    worktrees: async () => ({ repositoryPath: 'repo', observedAt: new Date().toISOString(), worktrees: [] }) };
  const router = { navigate: async (target, options) => {
    navigations.push([target, options]);
    const values = options.queryParamsHandling === 'merge' ? { ...queryValues, ...options.queryParams } : { ...options.queryParams };
    setQuery(Object.fromEntries(Object.entries(values).filter(([, value]) => value !== null && value !== undefined)));
    return true;
  } };
  const api = { listProjects: async () => [project] }; // Deliberately no task or process methods.
  const pluginReads = [], workReads = [];
  const plugins = {
    catalog: signal({ apiVersion: 1, plugins: [], errors: [] }), error: signal(null),
    projectStates: signal(new Map([['repo', { loading: false, error: null, catalog: { projectId: 'repo', plugins: [] } }]])),
    load: async () => {}, loadProject: async (projectId, refresh) => { pluginReads.push({ projectId, refresh }); },
  };
  const work = { read: async (projectId, directory) => { workReads.push({ projectId, directory }); return { context: null, run: null, legacyHistory: [] }; } };
  const vm = new WorktreeViewModel(api, git, route, router, work, plugins);
  const viewer = new PluginSlotViewModel(plugins); viewer.slot.set('worktree.changes'); viewer.context.set(vm.pluginContext());
  assert.equal(viewer.managed(), false, 'Raw viewer is allowed only when no installed contribution claims the slot');
  vm.setPluginChangesManaged(viewer.managed()); // The actual page forwards this host loader output.
   await vm.load(); assert(vm.ready());
   const until = async predicate => { for (let i = 0; i < 200; i++) { if (predicate()) return; await new Promise(resolve => setImmediate(resolve)); } throw new Error('VM did not settle'); };
   await until(() => vm.diff.loaded());
   assert.equal(vm.comparison(), 'Unstaged'); assert(vm.diff.localChanges());
   await vm.selectComparison('Staged'); await until(() => vm.diff.loaded() && !vm.diff.busy());
   assert.equal(vm.diff.base().reference, 'Staged');
   assert.equal(navigations[0][1].queryParams.directory, 'repo/worktree');
   assert.equal(navigations[0][1].queryParams.changes, 'staged');
   assert(calls.filter(call => call[0] === 'status').every(call => call[2] === null), 'No origin base is passed');
  let release; hold = { promise: new Promise(resolve => release = resolve) };
  const previous = vm.diff.refresh(); await until(() => vm.diff.busy());
   setQuery({ directory: 'repo/other-worktree', tab: 'changes', changes: 'unstaged', base: 'ignored-legacy-base' });
  await until(() => vm.directory() === 'repo/other-worktree' && vm.ready());
  assert.equal(vm.diff.loaded(), false, 'Old worktree snapshot is cleared before the new response');
  hold = null; release(); await previous; await until(() => vm.diff.loaded() && !vm.diff.busy());
    assert.equal(vm.diff.base().reference, 'Unstaged', 'Late old response cannot overwrite current worktree/comparison');
    assert(calls.some(call => call[0] === 'changes' && call[1] === 'repo/other-worktree' && call[2] === 'Unstaged'));
  assert(workReads.some(read => read.projectId === 'repo' && read.directory === 'repo/other-worktree'), 'Work context still follows the selected worktree');

  // Host no longer owns a comment/review composition. Any extension can declare
  // a tab alias, independently of a concrete provider name or implementation.
  assert.equal('reviews' in vm, false); assert.equal('remarks' in vm, false);
  const extension = { id: 'fixture-extension', name: 'Fixture extension', version: '1.0.0', ownerProjectId: 'repo', contributions: [
    { slot: 'worktree.tab', entry: '/api/plugins/fixture-extension/assets/second.js', element: 'tg-fixture-second', title: 'Second extension tab', order: 10 },
    { slot: 'worktree.tab', entry: '/api/plugins/fixture-extension/assets/first.js', element: 'tg-fixture-first', title: 'First extension tab', order: 10, aliases: ['inspection-view'] },
    { slot: 'worktree.changes', entry: '/api/plugins/fixture-extension/assets/viewer.js', element: 'tg-fixture-viewer', order: 10 },
  ] };
  const foreign = { id: 'fixture-foreign', name: 'Foreign fixture', version: '1.0.0', ownerProjectId: 'another-project', contributions: [
    { slot: 'worktree.tab', entry: '/api/plugins/fixture-foreign/assets/tab.js', element: 'tg-foreign-tab', title: 'Foreign tab', order: 0, aliases: ['inspection-view', 'foreign-view'] },
    { slot: 'worktree.changes', entry: '/api/plugins/fixture-foreign/assets/viewer.js', element: 'tg-foreign-viewer', order: 0 },
  ] };
  const aliasQuery = { directory: 'repo/other-worktree', tab: 'inspection-view', fixtureSelection: 'preserved' };
  plugins.projectStates.set(new Map([['repo', { catalog: null, loading: true, error: null }]]));
  viewer.context.set(vm.pluginContext()); vm.setPluginChangesManaged(viewer.managed());
  const beforeAliasReads = calls.filter(call => call[0] === 'changes').length;
  const beforeAliasNavigation = navigations.length;
  setQuery(aliasQuery);
  assert.equal(vm.section(), 'inspection-view', 'Unresolved alias must survive late discovery, not fall back to Chat');
  assert.equal(vm.pluginTabs.selected(), true); assert.equal(vm.pluginTabs.mounted().length, 0);
  assert.equal(vm.pluginTabs.unavailable(), null, 'Pending discovery must not claim a confirmed missing tab');
  plugins.catalog.set({ apiVersion: 1, plugins: [foreign, extension], errors: [] });
  assert.equal(vm.section(), 'plugin:fixture-extension:tg-fixture-first');
  assert.equal(vm.pluginTabs.mounted().length, 0, 'Unknown initial availability must not mount an extension');
  assert.equal(viewer.managed(), true, 'Pending discovery must not enable raw fallback');
  const availability = (enabled, reason = null) => ({ projectId: 'repo', plugins: [
    { id: extension.id, name: extension.name, version: extension.version, enabled, configuredEnabled: enabled, available: true, reason },
  ] });
  plugins.projectStates.set(new Map([['repo', { catalog: availability(true), loading: false, error: null }]]));
  const firstKey = 'plugin:fixture-extension:tg-fixture-first';
  assert.equal(vm.section(), firstKey); assert.equal(queryValues.tab, 'inspection-view', 'Alias resolution must not rewrite the URL');
  assert.equal(navigations.length, beforeAliasNavigation, 'Discovery must not trigger a hidden redirect');
  assert.deepEqual(vm.pluginTabs.visible().map(tab => tab.key), [firstKey, 'plugin:fixture-extension:tg-fixture-second'], 'Equal priorities use stable technical identity, not declaration order');
  assert.deepEqual(vm.pluginTabs.mounted().map(tab => tab.key), [firstKey]);
  assert.equal(vm.tabContext(firstKey).active, true); assert.equal(vm.tabContext(firstKey).directory, 'repo/other-worktree');
  const extensionSlot = new PluginSlotViewModel(plugins); extensionSlot.slot.set('worktree.tab'); extensionSlot.pluginId.set(extension.id);
  extensionSlot.element.set('tg-fixture-first'); extensionSlot.context.set(vm.pluginContext());
  assert.equal(extensionSlot.contributions().length, 1);
  const foreignSlot = new PluginSlotViewModel(plugins); foreignSlot.slot.set('worktree.tab'); foreignSlot.pluginId.set(foreign.id); foreignSlot.context.set(vm.pluginContext());
  assert.equal(foreignSlot.managed(), true); assert.equal(foreignSlot.contributions().length, 0, 'Foreign owned code must remain unavailable even through an explicit ID');
  vm.showSection('work');
  assert.equal(vm.section(), 'work'); assert.equal(vm.tabContext(firstKey).active, false);
  assert.deepEqual(vm.pluginTabs.mounted().map(tab => tab.key), [firstKey], 'Alias-opened tab must retain its mounted identity on ordinary switching');
  assert.equal(queryValues.fixtureSelection, 'preserved'); assert.equal(navigations.at(-1)[1].preserveFragment, true);
  vm.showSection(firstKey); assert.equal(vm.section(), firstKey);
  setQuery(aliasQuery); assert.equal(vm.section(), firstKey, 'Back/forward query events must resolve the same generic alias');
  plugins.projectStates.set(new Map([['repo', { catalog: availability(false, 'Fixture disabled for project'), loading: false, error: null }]]));
  vm.setPluginChangesManaged(viewer.managed());
  assert.equal(vm.section(), firstKey); assert.match(vm.pluginTabs.unavailable(), /Fixture disabled/);
  assert.equal(vm.pluginTabs.mounted().length, 0); assert.equal(extensionSlot.contributions().length, 0);
  assert.equal(extensionSlot.managed(), true); assert.equal(viewer.managed(), true, 'Disabled claiming viewer must not enable a legacy fallback');
  assert.equal(viewer.contributions().length, 0); assert.equal(vm.pluginChangesManaged(), true);
  setQuery({ ...aliasQuery, tab: 'changes' });
  assert.equal(calls.filter(call => call[0] === 'changes').length, beforeAliasReads, 'Disabled viewer silently invoked raw Git fallback');
  setQuery({ ...aliasQuery, tab: 'foreign-view' });
  assert.equal(vm.section(), 'foreign-view'); assert.match(vm.pluginTabs.unavailable(), /недоступна/);
  setQuery({ ...aliasQuery, tab: 'missing-view' });
  assert.equal(vm.section(), 'missing-view'); assert.match(vm.pluginTabs.unavailable(), /недоступна/);
  plugins.projectStates.set(new Map([['repo', { catalog: availability(true), loading: false, error: null }]]));
  setQuery(aliasQuery); assert.equal(vm.section(), firstKey); assert.equal(vm.pluginTabs.unavailable(), null);
  assert.deepEqual(vm.pluginTabs.mounted().map(tab => tab.key), [firstKey], 'Re-enable must restore the selected contribution, not a built-in substitute');
  const navigationIntent = { slot: 'worktree.tab', alias: 'inspection-view', query: { fixtureAnchor: 'item-42' } };
  const navigate = (intent, scope = vm.panelContext()) => {
    let accepted = 0; vm.navigateContribution({ intent, scope, accept() { accepted++; } }); return accepted;
  };
  const beforeCapabilityNavigation = navigations.length;
  assert.equal(navigate(navigationIntent), 1);
  assert.equal(navigations.length, beforeCapabilityNavigation + 1, 'One generic request must perform exactly one router action');
  assert.equal(navigations.at(-1)[1].queryParams.tab, 'inspection-view');
  assert.equal(navigations.at(-1)[1].queryParams.fixtureAnchor, 'item-42');
  assert.equal(navigations.at(-1)[1].preserveFragment, true);
  assert.equal(queryValues.directory, 'repo/other-worktree'); assert.equal(queryValues.fixtureSelection, 'preserved');
  assert.equal(navigate(navigationIntent), 1, 'An in-flight request must be handled without starting another transition');
  assert.equal(navigations.length, beforeCapabilityNavigation + 1);
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(vm.navigationNotice(), null);
  const protectedCount = navigations.length;
  assert.equal(navigate({ ...navigationIntent, query: { directory: 'another-worktree' } }), 0);
  assert.equal(navigate(navigationIntent, { ...vm.panelContext(), projectId: 'foreign-project' }), 0);
  assert.equal(navigate(navigationIntent, { ...vm.panelContext(), directory: 'foreign-worktree' }), 0);
  assert.equal(navigate(navigationIntent, { ...vm.panelContext(), epoch: -1 }), 0);
  assert.equal(navigate(navigationIntent, { ...vm.panelContext(), active: false }), 0);
  route.snapshot.paramMap = params({ projectId: 'different-route-project' });
  assert.equal(navigate(navigationIntent), 0, 'Reused component must not navigate using a stale project context');
  route.snapshot.paramMap = params({ projectId: 'repo' });
  assert.equal(navigations.length, protectedCount, 'Invalid/stale scopes must not navigate');
  assert.equal(navigate({ ...navigationIntent, alias: 'foreign-view' }), 1);
  assert.match(vm.navigationNotice(), /недоступна/); assert.equal(navigations.length, protectedCount);
  plugins.projectStates.set(new Map([['repo', { catalog: availability(false, 'Fixture disabled for project'), loading: false, error: null }]]));
  assert.equal(navigate(navigationIntent), 1); assert.match(vm.navigationNotice(), /Fixture disabled/);
  assert.equal(navigations.length, protectedCount, 'Disabled target must show a handled refusal without a substitute route');
  assert.deepEqual(navigationIntent, { slot: 'worktree.tab', alias: 'inspection-view', query: { fixtureAnchor: 'item-42' } }, 'Routing must not mutate source input data');
  assert(pluginReads.every(read => read.projectId === 'repo'), 'Plugin discovery must stay scoped to the selected project');
   vm.dispose();
  const repository = new RepositoryViewModel(api, git, route, router); await repository.load();
  assert.equal(repository.project().id, 'repo'); assert.deepEqual(repository.worktrees(), []);
  const readyTree = { path: 'repo/feature', branch: 'feature', exists: true, isMainWorktree: false, summary: { state: 'Ready', accessible: true, upstreamState: 'Missing', upstream: 'origin/feature' } };
  assert.equal(repository.row(readyTree, 0).badges.find(badge => badge.label === 'Upstream недоступен').tone, 'error');
  assert.equal(repository.row({ ...readyTree, summary: { ...readyTree.summary, upstreamState: 'None' } }, 0).badges.find(badge => badge.label === 'Нет upstream').tone, 'neutral');
  repository.worktreeActivity('repo/feature', { action: 'other', busy: true }); assert.equal(repository.removingPaths().size, 0);
  repository.worktreeActivity('repo/feature', { action: 'remove-worktree', busy: true });
  repository.worktreeActivity('repo/other', { action: 'remove-worktree', busy: true });
  assert(repository.removingPaths().has('repo/feature')); assert(repository.removingPaths().has('repo/other'));
  repository.worktreeActivity('repo/feature', { action: 'remove-worktree', busy: false });
  assert.equal(repository.removingPaths().has('repo/feature'), false); assert(repository.removingPaths().has('repo/other'));
  await repository.load(); assert.equal(repository.removingPaths().size, 0, 'Removed rows cannot leave stale activity for a future worktree at the same path');
  repository.dispose();
  const archived = new RepositoryViewModel(api, git, { snapshot: { ...route.snapshot, queryParamMap: params({ view: 'archive' }) } }, router);
  assert.deepEqual(navigations.at(-1), [['/projects', 'repo', 'tasks'], { queryParams: { view: 'archive' }, replaceUrl: true }], 'Old archive URL redirects without rewriting data');
   archived.dispose();
   console.log('PASS repository/worktree VM: local raw-viewer fallback only when unclaimed, staged/unstaged URL, no base/fetch/Task/Process API, late-response fencing, generic alias discovery/retention, foreign/disabled/no-fallback, worktree activity and archive redirect.');
})().catch(error => { console.error(error); process.exitCode = 1; });
