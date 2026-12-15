import assert from 'node:assert/strict';
import { newestNotes, oldestNotes, newestDiscussions } from '../../src/Plugins/GitLabComments/Web/presentation-order.mjs';
import { avatarTheme } from '../../src/Plugins/GitLabComments/Web/avatar-theme.mjs';
import { positionText, samePosition } from '../../src/Plugins/GitLabComments/Web/discussion-context.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const a = Object.freeze({ id: 1, createdAt: '2026-11-24T10:00:00Z', updatedAt: '2026-11-25T10:00:00Z' });
const b = Object.freeze({ id: 2, createdAt: '2026-11-24T11:00:00Z' });
const c = Object.freeze({ id: 3, createdAt: '2026-11-24T11:00:00Z' });
const notes = Object.freeze([a, c, b]);
assert.deepEqual(newestNotes(notes).map(n => n.id), [3, 2, 1]);
assert.deepEqual(oldestNotes(notes).map(n => n.id), [1, 2, 3]);
assert.deepEqual(notes.map(n => n.id), [1, 3, 2], 'Snapshot order was mutated');
const discussions = Object.freeze([Object.freeze({ id: 'z-old', notes: Object.freeze([a]) }), Object.freeze({ id: 'a-new', notes: Object.freeze([a, b]) }), Object.freeze({ id: 'middle', notes: Object.freeze([c]) })]);
assert.deepEqual(newestDiscussions(discussions).map(d => d.id), ['middle', 'a-new', 'z-old']);
assert.deepEqual(discussions.map(d => d.id), ['z-old', 'a-new', 'middle']);
assert.deepEqual(newestDiscussions(), []); assert.deepEqual(newestNotes(), []);
const url = 'https://gitlab.example/group/project/-/merge_requests/1';
assert.deepEqual(avatarTheme(7, url), avatarTheme(7, 'https://gitlab.example/other/project/-/merge_requests/99'));
const seen = new Set();
function luminance(hex) {
  const channels = hex.slice(1).match(/../g).map(value => parseInt(value, 16) / 255).map(value => value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4);
  return channels[0] * 0.2126 + channels[1] * 0.7152 + channels[2] * 0.0722;
}
for (let id = 1; id <= 100; id++) {
  const theme = avatarTheme(id, url); seen.add(theme.background);
  assert.deepEqual(theme, avatarTheme(id, url));
  assert((luminance(theme.background) + 0.05) / (luminance(theme.foreground) + 0.05) >= 4.5, 'Avatar text contrast below4.5');
}
assert.equal(seen.size, 8, 'Hash does not distribute across the palette');
const position = Object.freeze({ old_path: 'before.cs', new_path: 'after.cs', old_line: 10, new_line: 12 });
assert(samePosition(position, { ...position }));
assert(!samePosition(position, { ...position, new_line: 13 }));
assert(!samePosition(position, { ...position, new_path: 'other.cs' }));
assert(!samePosition(position, null));
assert.equal(positionText(position), 'after.cs · было 10 / стало 12');
assert(positionText({ old_path: 'removed.cs', old_line: 7, line_range: {} }).includes('removed.cs · было 7 / стало — · диапазон строк'));
console.log('PASS newest-first discussions / oldest-first thread notes: timestamps, ties, immutable snapshot.');
console.log('PASS deterministic server/user-ID avatar palette, all8pairs contrast >=4.5.');
