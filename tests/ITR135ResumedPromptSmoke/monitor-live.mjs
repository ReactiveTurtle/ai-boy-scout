import assert from 'node:assert/strict';

const url = 'http://127.0.0.1:5207/api/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/b10316b4-1c55-4b35-b726-ccfc10630d2f/process-run';
for (let check = 0; check < 5; check++) {
  if (check) await new Promise(resolve => setTimeout(resolve, 5000));
  const response = await fetch(url, { signal: AbortSignal.timeout(10000) });
  assert.ok(response.ok);
  const run = await response.json();
  assert.equal(run.id, '2dc5734f-3bd9-41d2-ab63-022857e63a68');
  assert.ok(!run.error?.includes('A revision must replace the exact current edition'), 'the obsolete initial answer was replayed again');
  assert.ok(run.artifacts.some(artifact => artifact.id === '46a1437c-c4c8-41bf-af8d-cb0fcaf84681'), 'the original current edition disappeared');
  console.log(JSON.stringify({ check, status: run.status, error: run.error, execution: run.currentStageExecutionId,
    resume: run.currentStageResumeLogSequence, artifactCount: run.artifacts.length, question: run.currentUserPrompt }));
}
console.log('PASS: the live run retains its document history and does not replay the obsolete initial artifact revision across recovery polls.');
