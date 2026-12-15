const assert = require('node:assert/strict');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const base = process.argv[2] || 'http://127.0.0.1:5207';
  const get = async route => { const response = await fetch(base + route); assert.equal(response.status, 200); return response.json(); };
  const catalog = await get('/api/processes'); assert.ok(catalog.length);
  const selected = catalog.find(process => !process.isBuiltInDefault) || catalog[0];
  const root = `/api/processes/${selected.id}`, before = await get(root), versions = await get(root + '/versions');
  const first = before.blocks.flatMap(block => block.stages).sort((a, b) => a.instructions.length - b.instructions.length)[0];
  let replaced = false;
  const source = before.sourceText.replace(/^<!-- todograph:stage (.+) -->$/gm, (line, header) => {
    const stage = JSON.parse(header); if (stage.id !== first.id) return line;
    replaced = true; stage.backwardLink = null;
    stage.workflow = { routing: 'Conditions', transitions: [{ id: 'verify-condition', label: 'Read-only validation probe',
      targetStageId: null, condition: 'This in-memory candidate is validated but never saved or executed', requiresApproval: true }],
      fields: [], actions: [{ id: 'approve-probe', label: 'Approve this exact route', isApproval: true, approvalTransitionId: 'verify-condition' }] };
    return `<!-- todograph:stage ${JSON.stringify(stage)} -->`;
  });
  assert.ok(replaced);
  const validate = async (text, status) => {
    const response = await fetch(base + root + '/source/validate', { method: 'POST', headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ expectedRevision: before.definitionRevision, sourceText: text }) });
    assert.equal(response.status, status, await response.text());
  };
  await validate(source, 204);
  await validate(source.replace('"condition":"This in-memory candidate is validated but never saved or executed"', '"condition":""'), 400);
  await validate(source.replace('"requiresApproval":true}', '"requiresApproval":true,"requiresCompletion":false}'), 400);
  assert.deepEqual(await get(root), before); assert.deepEqual(await get(root + '/versions'), versions);
  console.log(`PASS installed conditional API: valid independent/route-approval source 204, empty condition and mixed polarity 400; process ${selected.id} revision ${before.definitionRevision}, definition and journal unchanged. No save, task start, LLM/AInbox/Telegram calls.`);
})().catch(error => { console.error(error); process.exitCode = 1; });
