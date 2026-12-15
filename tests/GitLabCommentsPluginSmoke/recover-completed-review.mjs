import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { setTimeout as delay } from 'node:timers/promises';
import { resolve, join } from 'node:path';

// Explicit operational reconciliation only: never a new paid analysis or input.
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) throw new Error('Use invoke-update.ps1: keep runtime stable during reconciliation.');
const [requestId, chatId] = process.argv.slice(2), uuid = /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
assert(uuid.test(requestId) && uuid.test(chatId), 'Supply exact original RequestId and registered ChatId');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const target = JSON.parse(await readFile('artifacts/gitlab-comments/installed/target.json', 'utf8'));
const output = resolve('artifacts/gitlab-comments/research-installed'); await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path, { signal: AbortSignal.timeout(45000) }); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
const statePath = `/api/plugins/gitlab-comments/projects/${target.projectId}/worktree?` + new URLSearchParams({ directory: target.directory });
async function messages() {
  const all = [], seen = new Set(); let cursor;
  for (let page = 0; page < 10; page++) {
    const result = await get(`/api/chats/${chatId}/messages?` + new URLSearchParams({ limit: '100', ...(cursor ? { cursor } : {}) }));
    all.push(...result.messages); if (!result.nextCursor || !result.messages.length) return all;
    assert(!seen.has(result.nextCursor)); seen.add(result.nextCursor); cursor = result.nextCursor;
  }
  throw new Error('Full original history not established; no reconciliation submitted');
}
const state = await get(statePath), original = state.subscription?.reviews.find(job => job.id === requestId);
assert(original && original.chatId === chatId, 'Review/registered chat is not in this exact worktree');
const before = await messages(), inputs = before.filter(message => message.type === 'user');
assert.equal(inputs.length, 1); const input = JSON.parse(inputs[0].text);
assert.equal(input.requestId, requestId); assert.equal(input.discussionId, original.discussionId);
assert.equal(input.version, original.version); assert.equal(input.binding, original.binding);
const final = before.filter(message => message.type === 'assistant' && message.finish === 'stop').at(-1);
assert(final && !final.error, 'No completed original answer: no check/resume submitted');
const texts = final.content.filter(part => part.type === 'text'), phased = texts.filter(part => part.native?.phase === 'final_answer');
const answer = JSON.parse((phased.length ? phased : texts.filter(part => part.native?.phase == null)).map(part => part.text).join(''));
assert.equal(answer.requestId, requestId); assert(answer.reply?.length > 0);
let after = original, submitted = false;
if (original.status === 'Unknown') {
  assert.equal(original.phase, 'Sent', 'Only previously sent input may be reconciled');
  const response = await fetch(`${base}/api/plugins/gitlab-comments/projects/${target.projectId}/subscriptions/${state.subscription.id}/reviews/${requestId}/check`,
    { method: 'POST', headers: { Origin: base }, signal: AbortSignal.timeout(45000) });
  assert(response.ok, `Original reconciliation rejected: ${response.status}`); submitted = true;
  for (let attempt = 0; attempt < 180; attempt++) {
    after = (await get(statePath)).subscription.reviews.find(job => job.id === requestId);
    if (['Answered', 'Blocked', 'NeedsClarification', 'Failed', 'Stale'].includes(after.status)) break;
    await delay(1000);
  }
}
assert.equal(after.chatId, chatId); assert(after.reply, `Original result not recovered: ${after.status}: ${after.error}`);
const remaining = (await messages()).filter(message => message.type === 'user');
assert.deepEqual(remaining.map(message => ({ id: message.id, text: message.text })), inputs.map(message => ({ id: message.id, text: message.text })));
await writeFile(join(output, 'recovery.json'), JSON.stringify({ passed: true, requestId, chatId, submitted, before: original.status, after: after.status, inputsBefore: inputs.length, inputsAfter: remaining.length, noNewInput: true, noNewSession: true }, null, 2));
console.log(`PASS original completed analysis reconciled: ${original.status} -> ${after.status}; same ChatId, one unchanged input; no new paid analysis.`);
