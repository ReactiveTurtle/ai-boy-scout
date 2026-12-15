const assert = require('node:assert/strict');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');

(async () => {
  const base = process.argv[2] || 'http://127.0.0.1:5207';
  const read = async route => { const response = await fetch(base + route); assert.equal(response.status, 200); return response.json(); };
  const processes = await read('/api/processes');
  assert.ok(processes.length > 0, 'installed process catalog is available');
  const selected = processes.find(process => process.isBuiltInDefault) || processes[0];
  const path = `/api/processes/${selected.id}`;
  const before = await read(path), versions = await read(path + '/versions');
  const response = await fetch(base + path + '/source/validate', {
    method: 'POST', headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ expectedRevision: before.definitionRevision, sourceText: before.sourceText }),
  });
  assert.equal(response.status, 204, await response.text());
  const after = await read(path);
  assert.equal(after.definitionRevision, before.definitionRevision);
  assert.equal(after.sourceText, before.sourceText);
  assert.deepEqual(await read(path + '/versions'), versions);
  console.log(`PASS installed read-only validation: HTTP 204, process ${before.id}, revision ${before.definitionRevision}; definition and journal unchanged. No save/author/model/AInbox calls.`);
})().catch(error => { console.error(error); process.exitCode = 1; });
