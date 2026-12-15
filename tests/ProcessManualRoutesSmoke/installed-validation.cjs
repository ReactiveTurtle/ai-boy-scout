const assert = require('node:assert/strict');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const base = process.argv[2] || 'http://127.0.0.1:5207';
  const get = async route => { const response = await fetch(base + route); assert.equal(response.status, 200); return response.json(); };
  const catalog = await get('/api/processes'), selected = catalog.find(process => !process.isBuiltInDefault) || catalog[0]; assert.ok(selected);
  const root = `/api/processes/${selected.id}`, before = await get(root), versions = await get(root + '/versions');
  const first = before.blocks.flatMap(block => block.stages).sort((a, b) => a.instructions.length - b.instructions.length)[0];
  const candidate = (selection, count = 1, condition = 'Read-only validation, never saved or executed') => before.sourceText.replace(/^<!-- todograph:stage (.+) -->$/gm, (line, raw) => {
    const stage = JSON.parse(raw); if (stage.id !== first.id) return line;
    stage.backwardLink = null; stage.workflow = { routing: 'Conditions', ...(selection ? { selection } : {}), fields: [], actions: [],
      transitions: Array.from({ length: count }, (_, i) => ({ id: 'probe-' + i, label: 'Read-only route ' + i, targetStageId: null, condition, requiresApproval: false })) };
    return `<!-- todograph:stage ${JSON.stringify(stage)} -->`;
  });
  const validate = async (sourceText, status) => {
    const response = await fetch(base + root + '/source/validate', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ expectedRevision: before.definitionRevision, sourceText }) });
    assert.equal(response.status, status, await response.text());
  };
  await validate(candidate('Manual'), 204);
  await validate(candidate('Unknown'), 400);
  await validate(candidate('Manual', 33), 400);
  await validate(candidate(null, 33), 204);
  await validate(candidate('Manual', 1, '界'.repeat(6000)), 400);
  const zeros = '00000000-0000-0000-0000-000000000000';
  const foreign = await fetch(`${base}/api/projects/${zeros}/tasks/${zeros}/process-run/route-choice`, { method: 'POST', headers: { 'content-type': 'application/json', Origin: 'https://foreign.example.invalid' },
    body: JSON.stringify({ expectedRunId: zeros, executionId: zeros, interactionId: zeros, transitionId: 'probe', actionId: null, values: {}, artifactIds: [] }) });
  assert.equal(foreign.status, 403, 'installed choice endpoint rejects foreign Origin before any workflow/AInbox operation');
  assert.deepEqual(await get(root), before); assert.deepEqual(await get(root + '/versions'), versions);
  console.log(`PASS installed manual API read-only: Manual204; unknown/manual33/oversized UTF8 condition400; automatic33 remains204; foreign choice Origin403; process ${selected.id} revision${before.definitionRevision} and journal unchanged. No tasks/requests/messages/model calls.`);
})().catch(error => { console.error(error); process.exitCode = 1; });
