import assert from 'node:assert/strict';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { setTimeout } from 'node:timers/promises';

// Deliberately mutating operational check. A reviewed config pins the one authorized task/request/return.
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Run through scripts/invoke-verify.ps1.');
if (!process.argv[2]) throw new Error('Supply the reviewed JSON config path; no task is selected automatically.');
const config = JSON.parse(await readFile(process.argv[2], 'utf8'));
const url = new URL(config.taskUrl);
assert(['127.0.0.1', 'localhost'].includes(url.hostname), 'Loopback TodoGraph only');
assert.match(url.pathname, /^\/projects\/[0-9a-f-]+\/tasks\/[0-9a-f-]+$/i);
const base = `${url.origin}/api${url.pathname}`;
await mkdir(config.output, { recursive: true });
async function request(path, body) {
  const response = await fetch(base + path, body === undefined ? undefined : {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
  });
  const text = await response.text();
  assert(response.ok, `${response.status} ${path}: ${text}`);
  return JSON.parse(text);
}
const before = await request('/process-run');
assert.equal(before.id, config.expectedRunId, 'Run changed: do not reroute a different run');
const previousPage = await request('/supplements');
let receipt = previousPage.items.find(item => item.requestId === config.requestId);
if (!receipt) {
  assert.equal(before.currentStageId, config.expectedSourceStageId, 'Source stage changed');
  assert.equal(before.status, 'WaitingForUser', 'Do not resume stopped/blocked/running work through this check');
  assert(!before.currentInboxForm?.requiresApproval, 'Do not replace a required acceptance');
  receipt = await request('/supplements', { requestId: config.requestId, expectedRunId: before.id, text: config.text, source: 'Agent' });
  await writeFile(join(config.output, 'before.json'), JSON.stringify({
    runId: before.id, executionId: before.currentStageExecutionId, stageId: before.currentStageId,
    interactionId: before.pendingInteractionId, prompt: before.currentUserPrompt,
    executionCount: before.stageExecutions.length, artifactIds: before.artifacts.map(item => item.id),
  }, null, 2));
}
await writeFile(join(config.output, 'receipt.json'), JSON.stringify(receipt, null, 2));
console.log(`Saved supplement #${receipt.id}; waiting for coordinator decision, without replying to the MR question.`);
const end = Date.now() + 230_000;
let item;
do {
  item = (await request('/supplements')).items.find(row => row.id === receipt.id);
  assert(item, 'Submitted message disappeared from the first history page; inspect history before retrying');
  if (['Applied', 'Recorded', 'Failed'].includes(item.status)) break;
  assert(Date.now() < end, `Coordinator still ${item.status}; request is saved, do not submit a duplicate`);
  await setTimeout(1500);
} while (true);
await writeFile(join(config.output, 'coordinator.json'), JSON.stringify(item, null, 2));
assert.equal(item.status, 'Applied', `Return not applied: ${item.reason ?? ''} ${item.error ?? ''}`);
const after = await request('/process-run');
const origin = JSON.parse(await readFile(join(config.output, 'before.json'), 'utf8'));
assert.equal(after.id, origin.runId, 'Return replaced the run');
assert.equal(after.currentStageId, config.targetStageId, 'Task did not reach the intended review stage');
assert.notEqual(after.currentStageExecutionId, origin.executionId, 'No target execution created');
assert(after.stageExecutions.some(row => row.executionId === origin.executionId), 'Source execution disappeared');
assert(origin.artifactIds.every(id => after.artifacts.some(row => row.id === id)), 'Existing artifact disappeared');
assert(after.taskLog.some(row => row.text.includes(origin.prompt)), 'Superseded MR request not preserved in history');
assert(after.taskLog.some(row => row.text.includes(config.text)), 'Original new intent not preserved in history');
const result = {
  passed: true, checkedAt: new Date().toISOString(), supplementId: item.id, coordinatorChatId: item.chatId,
  runId: after.id, sourceStageId: origin.stageId, targetStageId: after.currentStageId,
  sourceExecutionId: origin.executionId, targetExecutionId: after.currentStageExecutionId,
  status: after.status, currentUserPrompt: after.currentUserPrompt,
  sourceExecutionRetained: true, artifactsRetained: true, originalQuestionRetained: true,
  unverified: ['Completion of the new review', 'Background monitoring', 'Coordinator chat UI'],
};
await writeFile(join(config.output, 'result.json'), JSON.stringify(result, null, 2));
console.log(JSON.stringify(result, null, 2));
