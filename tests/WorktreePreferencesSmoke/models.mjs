import assert from 'node:assert/strict';
import { availableAiModelPreference as available, readAiModelPreference as read, saveAiModelPreference as save } from '../../src/ui/ai-model-preferences.ts';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const values = new Map();
globalThis.localStorage = { getItem: key => values.get(key) ?? null, setItem: (key, value) => values.set(key, value) };
const first = { model: 'provider/first', variant: 'high' }, second = { model: 'provider/second', variant: 'low' };
const models = [{ id: first.model, variants: ['high'] }, { id: second.model, variants: ['low'] }];
assert.equal(read('commit', 'p', 'a'), null);
save('commit', 'p', 'C:\\worktrees\\a\\', first);
assert.deepEqual(read('commit', 'p', 'C:/worktrees/a'), first, 'Slash-normalized worktree');
assert.deepEqual(read('commit', 'p', 'new-worktree'), first, 'New worktree inherits project default');
assert.equal(read('remarks', 'p', 'C:/worktrees/a'), null, 'Purpose isolation');
assert.equal(read('commit', 'other-project', 'C:/worktrees/a'), null, 'Project isolation');
save('commit', 'p', 'b', second);
assert.deepEqual(read('commit', 'p', 'C:/worktrees/a'), first, 'Existing worktree is independent');
assert.deepEqual(read('commit', 'p', 'c'), second, 'Latest project default');
save('remarks', 'p', 'b', first); save('chat', 'p', 'b', second); save('plugin:future:action', 'p', 'b', first);
assert.deepEqual(read('commit', 'p', 'b'), second); assert.deepEqual(read('remarks', 'p', 'b'), first);
assert.deepEqual(read('chat', 'p', 'b'), second); assert.deepEqual(read('plugin:future:action', 'p', 'b'), first);
save('commit', 'p', 'b', { model: '', variant: '' });
save('commit', 'p', 'd', first);
assert.deepEqual(read('commit', 'p', 'b'), { model: '', variant: '' }, 'Explicit empty worktree choice masks fallback');
assert.deepEqual(available(first, models), first);
assert.deepEqual(available({ ...first, variant: 'obsolete' }, models), { ...first, variant: '' });
assert.deepEqual(available({ model: 'absent', variant: 'high' }, models), { model: '', variant: '' });
assert.deepEqual(available(first, []), { model: '', variant: '' });
assert.deepEqual(read('commit', 'p', 'd'), first, 'Catalog reconciliation does not erase durable selection');
const worktreeKey = [...values.keys()].find(key => key.endsWith('.worktree.d'));
for (const invalid of ['bad json', 'null', '[]', '{"model":42,"variant":"high"}']) {
  values.set(worktreeKey, invalid); assert.deepEqual(read('commit', 'p', 'd'), first, 'Invalid worktree entry falls back to valid project choice');
}
values.clear();
globalThis.localStorage = { getItem() { throw new Error('blocked'); }, setItem() { throw new Error('blocked'); } };
assert.equal(read('commit', 'p', 'a'), null); assert.doesNotThrow(() => save('commit', 'p', 'a', first));
delete globalThis.localStorage;
assert.equal(read('commit', 'p', 'a'), null); assert.doesNotThrow(() => save('commit', 'p', 'a', first));
console.log('PASS AI profile preferences: scope, inheritance, explicit empty selection, catalog validation, malformed/missing/blocked storage. Chat persistence contract only; chat UI is not present.');
