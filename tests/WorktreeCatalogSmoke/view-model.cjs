const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const root = path.resolve('src/TodoGraph.WebApp');
  const built = await build({ absWorkingDir: root, bundle: true, write: false, format: 'cjs', platform: 'node', stdin: { resolveDir: root,
    contents: `import '@angular/compiler'; export { RepositoryViewModel } from './src/app/pages/repository-page/entities/repository.view-model';` } });
  const module = { exports: {} }; new Function('module', 'exports', 'require', built.outputFiles[0].text)(module, module.exports, require);
  const { RepositoryViewModel: VM } = module.exports;
  const params = { get: key => key === 'projectId' ? 'project' : null }, route = { snapshot: { paramMap: params, queryParamMap: { get: () => null } } };
  const summary = (isDirty, ahead, date, upstreamState = 'Ready') => ({ state: 'Ready', accessible: true, isDirty, ahead, behind: 0, changedFileCount: isDirty ? 3 : 0, lastCommitAt: date, hasConflicts: false, upstreamState, upstream: upstreamState === 'Ready' ? 'remote/topic' : null });
  const tree = (path, branch, main, detail) => ({ path, branch, isMainWorktree: main, exists: true, head: '0123456789abcdef', locked: false, prunable: false, summary: detail });
  const rows = [tree('C:/repo/main', 'main', true, summary(false, 0, '2025-01-01')), tree('C:/repo/a', 'feature/TRAVELLINE-34756-A', false, summary(true, null, '2026-01-01', 'None')),
    tree('C:/repo/b', 'feature/B', false, summary(false, 3, '2026-02-01')), tree('C:/repo/c', 'feature/C', false, summary(false, null, null, 'Missing')),
    { ...tree('C:/repo/missing', 'feature/M', false, undefined), exists: false }, tree('C:/repo/unknown', 'feature/Unknown', false, undefined)];
  let calls = 0, fail = false, failDetails = false, release;
  const response = () => ({ repositoryPath: 'C:/repo', observedAt: new Date().toISOString(), worktrees: rows, canOpenFolder: true });
  const api = { listProjects: async () => [{ id: 'project', name: 'Repo', fullPath: 'C:/repo' }] };
  const git = { worktrees: async (_, details) => { calls++; if (release) await new Promise(resolve => release = resolve); if (fail || details && failDetails) throw new Error('offline'); return details ? response() : { ...response(), worktrees: rows.map(({ summary, ...row }) => row) }; }, openWorktreeFolder: async () => { throw new Error('Explorer unavailable'); } };
  const vm = new VM(api, git, route, { navigate: async () => true }); await vm.load(); assert.equal(calls, 2);
  vm.setSearch('34756'); assert.deepEqual(vm.visibleWorktrees().map(x => x.path), ['C:/repo/a']); vm.setSearch('FEATURE/b'); assert.equal(vm.visibleWorktrees()[0].path, 'C:/repo/b');
  vm.setSearch('01234567'); assert.equal(vm.visibleWorktrees().length, 6); vm.setSearch('C:/REPO/C'); assert.equal(vm.visibleWorktrees()[0].path, 'C:/repo/c'); vm.setSearch('');
  vm.toggleState('dirty'); vm.toggleState('ahead'); assert.deepEqual(vm.visibleWorktrees().map(x => x.path), ['C:/repo/b', 'C:/repo/a'], 'State filters must use OR, then sort by branch name');
  vm.setType('main'); assert.equal(vm.visibleWorktrees().length, 0, 'Type must combine via AND, not pin a non-matching primary');
  vm.setType('linked'); vm.toggleState('dirty'); assert.deepEqual(vm.visibleWorktrees().map(x => x.path), ['C:/repo/b'], 'Unknown/missing upstream cannot imply unpushed=false or ahead=0');
  vm.toggleState('ahead'); assert.equal(vm.selectedStates().length, 0); assert.equal(vm.visibleWorktrees().length, 5, 'Empty states restores All');
  vm.resetFilters(); vm.toggleState('clean'); assert.deepEqual(vm.visibleWorktrees().map(x => x.path), ['C:/repo/main', 'C:/repo/b', 'C:/repo/c']);
  vm.resetFilters(); vm.setSort('commit-new'); assert.deepEqual(vm.visibleWorktrees().slice(0, 3).map(x => x.path), ['C:/repo/main', 'C:/repo/b', 'C:/repo/a']);
  vm.setSort('commit-old'); assert.equal(vm.visibleWorktrees()[1].path, 'C:/repo/a'); assert.equal(vm.visibleWorktrees().at(-1).path, 'C:/repo/unknown');
  vm.setSort('problems'); assert.equal(vm.visibleWorktrees()[0].main, true); assert.equal(vm.visibleWorktrees()[1].path, 'C:/repo/missing');
  vm.setSearch('34756'); vm.toggleState('dirty'); vm.setType('linked'); const savedSort = vm.sort(); await vm.load(); assert.equal(vm.search(), '34756'); assert.deepEqual(vm.selectedStates(), ['dirty']); assert.equal(vm.sort(), savedSort);
  assert.equal(calls, 4, 'Search/filter/sort must never trigger Git');
  failDetails = true; await vm.load(); assert.equal(vm.visibleWorktrees().length, 1, 'Failed detailed refresh must retain the previous summaries, not replace them with lightweight inventory'); assert(vm.stale()); failDetails = false;
  fail = true; await vm.load(); assert(vm.error()); assert.equal(vm.total(), 6); assert.equal(vm.visibleWorktrees().length, 1); assert(vm.stale());
  vm.resetSelection(); await vm.openFolder('C:/repo/b'); assert(vm.actionError()); assert.equal(vm.total(), 6, 'Failed action must not delete a row');
  const copied = []; Object.defineProperty(global, 'navigator', { configurable: true, value: { clipboard: { writeText: async text => copied.push(text) } } });
  await vm.copyRepositoryPath(); assert.equal(vm.notification(), 'Путь скопирован'); await vm.copyWorktree('C:/repo/b', 'branch'); await vm.copyWorktree('C:/repo/b', 'head');
  assert.deepEqual(copied, ['C:/repo', 'feature/B', '0123456789abcdef']); vm.dispose();
  let finish; const slow = new VM(api, { worktrees: async () => { calls++; return await new Promise(resolve => finish = resolve); } }, route, { navigate: async () => true });
  const starting = slow.load(), before = calls; await slow.load(); assert.equal(calls, before, 'Duplicate refresh must share the in-flight operation'); slow.dispose(); finish(response()); await starting; assert.equal(slow.total(), 0, 'Disposed response fenced');
  console.log('PASS catalog VM: search fields/case/substrings, OR+AND, nullable upstream, all sorts/main/null dates, no per-keystroke API, retained refresh state/list/errors, duplicate/dispose guards, clipboard/actions.');
})().catch(error => { console.error(error); process.exitCode = 1; });
