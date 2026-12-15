import assert from 'node:assert/strict';
import { PinnedItems } from '../../src/ui/pinned-items.ts';
import { rows, selection, pathKey, samePath, sortChoices } from '../../src/Plugins/GitWorktrees/Web/catalog-model.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const values = new Map(), listeners = new Set(); let failRead = false, failWrite = false;
const storage = {
  getItem(key) { if (failRead) throw new Error('denied'); return values.get(key) ?? null; },
  setItem(key, value) { if (failWrite) throw new Error('quota'); values.set(key, value); },
  removeItem(key) { if (failWrite) throw new Error('denied'); values.delete(key); },
};
const environment = { storage: () => storage, subscribe: handler => { listeners.add(handler); return () => listeners.delete(handler); }, notify: key => { for (const listener of listeners) listener(key); } };
const first = new PinnedItems('projects', () => {}, environment), tab = new PinnedItems('projects', () => {}, environment), other = new PinnedItems('git-worktrees:project', () => {}, environment);
for (const pins of [first, tab, other]) { pins.connect(); pins.watch(['a', 'b', 'c']); }
assert.equal(first.set('a', true), true); assert(tab.snapshot.pinned.has('a')); assert(!other.snapshot.pinned.has('a'));
assert.equal(tab.set('b', true), true); assert.deepEqual([...first.snapshot.pinned], ['a', 'b'], 'Another tab overwrote a different item');
assert(first.set('a', false)); assert.deepEqual([...tab.snapshot.pinned], ['b']);
first.dispose(); const reopened = new PinnedItems('projects', () => {}, environment); reopened.connect(); reopened.watch(['a', 'b']); assert(reopened.snapshot.pinned.has('b'), 'Reload lost preference');
failWrite = true; assert.equal(reopened.set('b', false), false); assert(reopened.snapshot.pinned.has('b')); assert(reopened.snapshot.error); failWrite = false; reopened.refresh(); assert(reopened.snapshot.loaded); assert(reopened.set('b', false));
failRead = true; tab.refresh(); assert.equal(tab.snapshot.loaded, false); assert(tab.snapshot.error); assert.equal(tab.set('c', true), false); failRead = false; tab.refresh(); assert(tab.set('c', true));
const cKey = [...values.keys()].find(key => key.endsWith('.c'));
values.set(cKey, 'corrupt'); tab.refresh(); assert(tab.snapshot.error); assert.equal(tab.set('c', false), false); assert.equal(values.get(cKey), 'corrupt', 'Corrupt flag overwritten');
values.set(cKey, '1'); tab.refresh(); assert(tab.snapshot.loaded); assert(tab.snapshot.pinned.has('c'));
tab.watch(['b']); assert(!tab.snapshot.pinned.has('c')); tab.watch(['a', 'b', 'c']); assert(tab.snapshot.pinned.has('c'), 'Disappearing row destroyed preference');
const secondProject = new PinnedItems('git-worktrees:another-project', () => {}, environment); secondProject.watch(['c']); assert(!secondProject.snapshot.pinned.has('c'));
assert.equal(tab.set('not-listed', true), false); assert.equal([...values.keys()].some(key => key.includes('not-listed')), false);
const normalized = pathKey('C:\\Repo\\Worktree\\'); assert.equal(normalized, pathKey('c:/repo/worktree')); assert(samePath('C:/REPO/Worktree/', 'c:\\repo\\worktree')); assert(!samePath('/repo/A', '/repo/a'));
const tree = (path, branch, main, dirty = false) => ({ path, branch, isMainWorktree: main, exists: true, summary: { state: 'Ready', isDirty: dirty, lastCommitAt: '2026-01-01', upstreamState: 'None', ahead: 0 } });
const inventory = { worktrees: [tree('C:/repo/main', 'main', true), tree('C:/repo/a', 'alpha', false), tree('C:/repo/z', 'zeta', false, true)] };
const pinned = new Set([pathKey('c:\\repo\\z\\')]);
for (const sort of sortChoices) {
  const selected = selection({ sort: sort.id }), original = rows(inventory, selected), actual = rows(inventory, selected, pinned);
  assert.equal(actual[0].branchLabel, 'zeta', 'Pinned row not first for ' + sort.id);
  assert.deepEqual(actual.filter(row => !row.pinned).map(row => row.path), original.filter(row => !pinned.has(pathKey(row.path))).map(row => row.path), 'Secondary sort changed');
}
assert.deepEqual(rows(inventory, selection({ search: 'alpha' }), pinned).map(row => row.branchLabel), ['alpha'], 'Pin bypasses search');
assert.deepEqual(rows(inventory, selection({ type: 'main' }), pinned).map(row => row.branchLabel), ['main']);
assert.deepEqual(rows(inventory, selection({ states: ['clean'] }), pinned).map(row => row.branchLabel), ['main', 'alpha']);
const time = inventory.worktrees[2].summary.lastCommitAt; rows(inventory, selection(null), pinned); assert.equal(inventory.worktrees[2].summary.lastCommitAt, time);
for (const pins of [tab, other, reopened, secondProject]) pins.dispose(); assert.equal(listeners.size, 0, 'Preference listeners retained');
console.log('PASS pin/unpin/reload, per-item cross-tab writes, project scopes, storage failure/corruption/retry, listener cleanup, path identity and every catalog sort/filter.');
