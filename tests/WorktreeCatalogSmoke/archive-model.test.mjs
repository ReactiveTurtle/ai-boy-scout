import assert from 'node:assert/strict';
import { test } from 'node:test';
import { archiveRows, withArchives, archiveHint, archiveStatusHint, archivePresentation } from '../../src/Plugins/GitWorktrees/Web/archive-model.mjs';
import { rows, selection } from '../../src/Plugins/GitWorktrees/Web/catalog-model.mjs';

const file = change => ({ id: 'archive-id', path: 'D:/data/archives/a.zip', keepUntil: '2027-01-01T00:00:00Z', complete: true, retention: { state: 'Scheduled' }, availability: { state: 'Present' }, ...change });
const job = change => ({ requestId: 'original-removal', directory: 'C:/repo/work', branch: 'feature/архив', head: 'a'.repeat(40), state: 'Completed', archive: { archives: [file()] }, ...change });
test('only a durable completed archive becomes an archived row, never an unavailable Git path', () => {
  assert.equal(archiveRows([job()]).length, 1);
  for (const change of [{ state: 'Unknown' }, { state: 'Running' }, { state: 'Canceled' }, { permanent: true }, { cleanupMissing: true }]) assert.equal(archiveRows([job(change)]).length, 0);
  for (const value of [file({ path: null }), file({ restoredAt: '2026-12-10T00:00:00Z' }), file({ retention: { state: 'Deleted' } }), file({ retention: { state: 'Missing' } })]) assert.equal(archiveRows([job({ archive: { archives: [value] } })]).length, 0);
});
test('archive and newly registered worktree at the same path coexist with different keys', () => {
  const tree = { path: 'C:/repo/work', branch: 'new-copy', exists: true, summary: { state: 'Ready', accessible: true, isDirty: false } };
  const combined = withArchives({ repositoryPath: 'C:/repo', worktrees: [tree] }, [job()]);
  const values = rows(combined, selection(null));
  assert.equal(values.length, 2); assert.equal(new Set(values.map(value => value.key)).size, 2);
  const archived = values.find(value => value.archive);
  assert.equal(archived.available, false); assert.deepEqual(archived.badges.map(badge => badge.label), ['В архиве']);
  assert.equal(rows(combined, selection({ type: 'archived' })).length, 1);
  assert.equal(rows(combined, selection({ type: 'linked' })).length, 1);
  assert.equal(rows(combined, selection({ states: ['unavailable'] })).length, 0);
  assert.equal(rows(combined, selection({ search: 'архив' })).length, 1);
  assert.equal(combined.worktrees[0].archive, undefined); assert.equal(tree.key, undefined);
});
test('unread catalog is not fabricated as an empty successful list; archive failure cannot corrupt inventory', () => {
  assert.equal(withArchives(null, [job()]), null);
  const original = { worktrees: [] }; const result = withArchives(original, null);
  assert.deepEqual(result.worktrees, []); assert.notEqual(result, original);
  const bad = archiveRows([job({ archive: { archives: [file({ complete: false })] } })]);
  assert.equal(rows({ worktrees: bad }, selection(null))[0].badges[0].label, 'В архиве');
});
test('tooltip uses pinned lifetime/actual remaining days, not the current global preference', () => {
  const value = file({ createdAt: '2026-12-01T00:00:00Z', keepUntil: '2026-12-31T00:00:00Z' });
  const now = Date.parse('2026-12-21T12:00:00Z');
  assert.match(archiveHint(value, now), /30 дн/); assert.match(archiveHint(value, now), /Осталось 10 дн/);
  assert.match(archiveHint(value, Date.parse('2027-01-01')), /Срок хранения истёк/);
  assert.match(archiveHint({ ...value, retention: { state: 'Protected' } }, now), /приостановлено/);
  assert.doesNotMatch(archiveHint({ ...value, retention: { state: 'Kept' } }, now), /будет удалён автоматически/);
  assert.match(archiveHint({ ...value, keepUntil: null }, now), /не подтверждён/);
});
test('historical warnings are not presented as a ZIP completeness verdict', () => {
  const value = file({ complete: false, createdAt: '2026-12-01T00:00:00Z', warnings: ['node_modules: цель ссылки не копировалась', 'staged patch не сохранён', 'node_modules: цель ссылки не копировалась'] });
  const text = archiveStatusHint(value, Date.parse('2026-12-21'));
  assert.doesNotMatch(text, /неполон|Полнота|staged patch|цель ссылки|разархивирование недоступно/);
  assert.match(text, /Срок хранения архива — 31 дн/);
  const view = archivePresentation(value, Date.parse('2026-12-21'));
  assert.equal(view.label, 'В архиве'); assert.equal(view.tone, 'archived');
  assert.match(view.message, /Перед действием проверяется.*SHA-256/);
  assert.equal(value.complete, false); assert.equal(value.warnings.length, 3);
});
test('a legacy complete=false with no reason does not invent an archive defect', () => {
  assert.equal(archiveStatusHint(file({ complete: false, warnings: [] })), archiveHint(file()));
  assert.equal(archiveStatusHint(file()), archiveHint(file()));
  assert.doesNotMatch(archiveStatusHint(file()), /Полнота архива не подтверждена/);
});
test('warnings stay in the owner record, not in the file status tooltip', () => {
  const value = file({ complete: false, warnings: Array.from({ length: 100 }, (_, i) => `reason-${i}`) });
  assert.doesNotMatch(archivePresentation(value).message, /reason-|неполон|Полнота/);
  assert.equal(value.warnings.length, 100);
});
test('missing ZIP is not incomplete and does not promise deletion of a nonexistent file', () => {
  const value = file({ complete: false, warnings: ['старое предупреждение'], availability: { state: 'Missing', message: 'Файл архива отсутствует.' } });
  const view = archivePresentation(value);
  assert.equal(view.label, 'Архив отсутствует'); assert.equal(view.hasFile, false); assert.equal(view.tone, 'incomplete');
  assert.doesNotMatch(view.message, /неполон|старое предупреждение|будет удалён автоматически/);
  assert.equal(archiveHint(value), 'Файл архива отсутствует.');
});
test('physical presence, permission failure, missing fingerprint and completeness stay distinct', () => {
  for (const [state, label] of [['NotCreated', 'Архив не создан'], ['Unavailable', 'ZIP недоступен'], ['Unverified', 'Архив не проверен']]) {
    const view = archivePresentation(file({ availability: { state, message: state } }));
    assert.equal(view.label, label); assert.equal(view.hasFile, state === 'Unverified');
  }
  assert.equal(archivePresentation(file({ complete: false, availability: { state: 'Present' } })).label, 'В архиве');
  assert.equal(archivePresentation(file({ availability: { state: 'Present' } })).label, 'В архиве');
  assert.equal(archivePresentation(file({ availability: null })).label, 'Наличие ZIP не проверено');
  for (const [state, expected] of [['Present', 'В архиве'], ['Missing', 'Архив отсутствует'], ['Unverified', 'Архив не проверен']]) {
    const tree = archiveRows([job({ archive: { archives: [file({ complete: false, availability: { state } })] } })]);
    assert.equal(rows({ worktrees: tree }, selection(null))[0].badges[0].label, expected);
  }
});
