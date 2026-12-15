import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const projectsResponse = await fetch(base + '/api/projects'); assert(projectsResponse.ok);
const projects = await projectsResponse.json();
let checked;
for (const project of projects) {
  const tasksResponse = await fetch(base + `/api/projects/${project.id}/tasks`); assert(tasksResponse.ok);
  const tasks = await tasksResponse.json(); if (!tasks.length) continue;
  const requestId = crypto.randomUUID();
  const path = `/api/projects/${project.id}/tasks/${tasks[0].id}/git/comments/review-submissions/${requestId}`;
  const response = await fetch(base + path);
  assert.equal(response.status, 404); assert.match(response.headers.get('cache-control') ?? '', /no-store/);
  // This queries the new receipt table but creates neither a note, a feedback artifact nor an agent turn.
  checked = { projectId: project.id, taskId: tasks[0].id, missingReceiptStatus: response.status, noStore: true };
  break;
}
assert(checked, 'An installed task is needed for the read-only receipt schema check');
const zero = '00000000-0000-0000-0000-000000000000';
const response = await fetch(base + `/api/projects/${zero}/tasks/${zero}/git/comments/review-submissions`, {
  method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ requestId: zero, expectedRunId: zero,
    stageExecutionId: zero, interactionId: zero, commentIds: [] }),
});
assert.equal(response.status, 400); assert.match((await response.json()).error, /RequestId/);
const output = resolve('artifacts/task-file-review/installed'); await mkdir(output, { recursive: true });
await writeFile(resolve(output, 'result.json'), JSON.stringify({ ...checked, invalidSyntheticPostStatus: 400,
  userDataWritten: false, realSubmissionNotExecutedOnInstalledUserTasks: true, checkedAt: new Date().toISOString() }, null, 2));
console.log('PASS installed file-review receipt schema GET/no-store and invalid synthetic POST rejected before mutation; no user note/feedback/agent work created: ' + output);
