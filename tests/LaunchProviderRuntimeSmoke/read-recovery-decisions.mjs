import assert from 'node:assert/strict';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) throw new Error('Use deployment then verification locks.');
const [evidence] = process.argv.slice(2); assert(evidence, 'Pass a NEW evidence directory.');
const output = resolve(evidence); await mkdir(output);
const sources = [
  'artifacts/launch-actions-installed-20261126-c7a46e/after.json',
  'artifacts/launch-actions-recovery-34756-20261126-c7a46e/result.json',
];
const original = JSON.parse(await readFile('artifacts/launch-installed-recovery-20261126-c7a46e/result.json', 'utf8'));
const results = [];
for (const source of sources) {
  const saved = JSON.parse(await readFile(source, 'utf8'));
  const fields = { ...saved.fields, requestId: saved.delivery.id };
  const response = await fetch('http://127.0.0.1:5207/api/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/worktree/application/recovery/read',
    { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(fields) });
  assert(response.ok, `Original request ${fields.requestId}: HTTP${response.status}; do not publish another request or replay completion.`);
  const delivery = await response.json(); assert.equal(delivery.id, fields.requestId);
  results.push({ source, fields, delivery, exactAgreement: delivery.reply === original.plan.agreement });
}
await writeFile(join(output, 'result.json'), JSON.stringify({ results, humanReplySent: false, attemptCompleted: false, profileApplied: false }, null, 2), { flag: 'wx' });
console.log(JSON.stringify(results.map(item => ({ requestId: item.delivery.id, attemptId: item.fields.attemptId,
  state: item.delivery.state, reply: item.delivery.reply, exactAgreement: item.exactAgreement })), null, 2));
