// Explicitly authorized one-shot same-ID transition. No automatic retry, no analysis creation or benchmark.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
(async () => {
  assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1.');
  const [action, output] = process.argv.slice(2); assert.ok(['enable-parallel', 'resume'].includes(action) && output);
  const taskUrl = 'http://127.0.0.1:5207/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/d32863e9-6c0b-4d0e-a73d-8240569cfdaf';
  const endpoint = taskUrl.replace('/projects/', '/api/projects/') + '/analyses/7';
  const gate = JSON.parse(await fs.readFile(path.join(output, action === 'resume' ? 'range-verify-enabled-result.json' : 'range-verify-result.json'), 'utf8'));
  assert.equal(gate.status, 'PASS'); assert.ok(Date.now() - Date.parse(gate.checkedAt) < 5 * 60000, 'Preservation/native-inactive gate must be recent.');
  const read = await fetch(endpoint, { signal: AbortSignal.timeout(30000) }); assert.equal(read.status, 200);
  const before = await read.json(); assert.equal(before.analysis.id, 7); assert.equal(before.analysis.status, 'Paused');
  assert.equal(before.analysis.executionVersion, action === 'resume' ? 2 : 1);
  if (action === 'enable-parallel') assert.equal(before.canEnableParallel, true);
  else {
    const enabled = JSON.parse(await fs.readFile(path.join(output, 'enable-parallel-response.json'), 'utf8'));
    assert.equal(before.analysis.revision, enabled.body.revision, 'Nothing may change between enable verification and explicit resume.');
  }
  const request = { requestId: crypto.randomUUID(), expectedRevision: before.analysis.revision };
  await fs.writeFile(path.join(output, action + '-request.json'), JSON.stringify({ at: new Date().toISOString(), endpoint: endpoint + '/' + action, before, request }, null, 2), { flag: 'wx' });
  // A failed/ambiguous HTTP result intentionally leaves the request file: NEVER rerun blindly.
  const response = await fetch(endpoint + '/' + action, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(request), signal: AbortSignal.timeout(180000) });
  const body = await response.json();
  await fs.writeFile(path.join(output, action + '-response.json'), JSON.stringify({ at: new Date().toISOString(), status: response.status, body }, null, 2), { flag: 'wx' });
  assert.equal(response.status, 202); assert.equal(body.id, 7); assert.equal(body.executionVersion, 2);
  assert.equal(body.status, action === 'resume' ? 'Analyzing' : 'Paused');
  console.log(JSON.stringify({ action, id: body.id, status: body.status, revision: body.revision, requestId: request.requestId, retries: 0 }));
})().catch(error => { console.error(error); process.exitCode = 1; });
