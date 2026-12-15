import { test } from 'node:test';
import assert from 'node:assert/strict';
import { rows, selection } from '../../src/Plugins/GitWorktrees/Web/catalog-model.mjs';

const tree = (overrides = {}) => ({ path: 'C:/fixture/worktree', branch: 'feature/fixture', exists: true, prunable: false,
  summary: { state: 'Ready', accessible: true, isDirty: true, changedFileCount: 1, hasConflicts: false, ahead: 2, behind: 3, upstreamState: 'None', ...overrides } });
const row = entry => rows({ worktrees: [entry] }, selection(null))[0];
test('changed-file count is an independent chip, with Russian plurals and no duplicate status badge', () => {
  for (const [count, label] of [[1,'1 файл'],[2,'2 файла'],[5,'5 файлов'],[11,'11 файлов'],[21,'21 файл'],[112,'112 файлов']]) {
    const view = row(tree({ changedFileCount: count }));
    assert.equal(view.changedFiles.label, label);
    assert(view.changedFiles.description.includes('Незакоммиченные изменения'));
    assert(!view.badges.some(badge => badge.label.includes('Изменённых файлов') || badge.label === 'Есть изменения'));
    assert(view.badges.some(badge => badge.label === '+2 впереди')); assert(view.badges.some(badge => badge.label === '−3 позади'));
  }
});
test('missing count does not mean zero, while clean/unavailable/restoration/archive cannot get a confirmed chip', () => {
  for (const count of [null, undefined, -1, 0, 1.5, '2', NaN]) assert.equal(row(tree({ changedFileCount: count })).changedFiles.label, 'Есть изменения');
  for (const entry of [tree({ isDirty: false }), tree({ state: 'Unavailable' }), tree({ accessible: false }),
    { ...tree(), exists: false }, { ...tree(), restorationPending: true }, { ...tree(), archive: { id: 'fixture', availability: { state: 'Missing' } } }])
    assert.equal(row(entry).changedFiles, null);
});
test('conflicts, filters and ranking remain independent of chip presentation', () => {
  const entry = tree({ hasConflicts: true });
  assert(row(entry).badges.some(badge => badge.label === 'Конфликты' && badge.tone === 'error'));
  assert.equal(row(entry).rank, 1);
  assert.equal(rows({ worktrees: [entry] }, selection({ states: ['dirty'] })).length, 1);
  assert.equal(rows({ worktrees: [entry] }, selection({ states: ['clean'] })).length, 0);
  assert.equal(row(tree({ state: 'Unavailable' })).dirty, null);
});
test('upstream not configured and configured-but-missing remain distinct; neither asserts a merge', () => {
  const none = row(tree({ upstreamState: 'None', upstream: null }));
  assert(none.badges.some(badge => badge.label === 'Upstream не настроен'));
  assert(!none.badges.some(badge => badge.label === 'Upstream недоступен'));
  const missing = row(tree({ upstreamState: 'Missing', upstream: 'origin/fixture', ahead: null, behind: null }));
  assert(missing.badges.some(badge => badge.label === 'Upstream недоступен'));
  assert(!missing.badges.some(badge => badge.label === 'Upstream не настроен'));
});
