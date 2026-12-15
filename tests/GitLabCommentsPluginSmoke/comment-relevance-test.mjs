import assert from 'node:assert/strict';
import { commentRelevance } from '../../src/Plugins/GitLabComments/Web/comment-relevance.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const discussion = { id: 'thread', resolved: false };
const job = { discussionId: discussion.id, status: 'Answered', isCurrent: true, codeContext: { isCurrent: true },
  recommendation: { relevance: 'Relevant', reason: 'Сохранённое обоснование' } };
const relevance = (change = {}, item = {}, historical = false) => commentRelevance({ reviews: [{ ...job, ...change }], ...item }, discussion, historical);

assert.equal(commentRelevance({}, discussion).state, 'NotAssessed');
assert.equal(commentRelevance({ marks: { thread: { state: 'Done' } } }, { ...discussion, resolved: true }).state, 'NotAssessed', 'Closure is not relevance');
for (const [state, label, tone] of [['Relevant', 'Актуально', 'success'], ['NotRelevant', 'Неактуально', 'neutral'],
  ['PartiallyRelevant', 'Частично', 'pending'], ['Uncertain', 'Неясно', 'pending']]) {
  assert.deepEqual(relevance({ recommendation: { relevance: state, reason: 'Причина' } }), { state, label, tone, reason: 'Причина' });
}
for (const status of ['Queued', 'Running']) assert.equal(relevance({ status }).state, 'Assessing');
for (const status of ['Failed', 'Unknown', 'Blocked']) assert.equal(relevance({ status, recommendation: null }).state, 'Uncertain');
for (const change of [{ isCurrent: false }, { isCurrent: undefined }, { codeContext: { isCurrent: false } }, { codeContext: null }, { markApplication: 'Stale' }]) {
  assert.equal(relevance(change).state, 'Stale', 'Unconfirmed old context must not appear current');
}
assert.equal(relevance({}, { codeRefresh: { thread: { state: 'Error' } } }).state, 'Stale');
assert.equal(relevance({}, {}, true).state, 'Stale');
assert.equal(relevance({ recommendation: { relevance: 'Unrecognised' } }).state, 'NotAssessed');
assert.equal(commentRelevance({ reviews: [{ ...job, discussionId: 'other' }] }, discussion).state, 'NotAssessed');
assert.equal(commentRelevance({ reviews: [job, { ...job, status: 'Running' }] }, discussion).state, 'Assessing', 'Newest addressed assessment takes precedence');
assert.equal(commentRelevance({ reviews: [job], marks: { thread: { state: 'Done' } } }, { ...discussion, resolved: true }).state, 'Relevant');
console.log('PASS source-owned relevance states: current/stale/missing/failed/running/history, independent of local and GitLab closure.');
