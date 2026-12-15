import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.BOY_SCOUT_UPDATE_SESSION) throw new Error('Use deployment then verification locks.');
const [projectId, directory, attemptId, evidence] = process.argv.slice(2);
assert(projectId && directory && attemptId && evidence);
const output = resolve(evidence); await mkdir(output);
const endpoint = `http://127.0.0.1:5207/api/projects/${encodeURIComponent(projectId)}/worktree/application/recovery`;
const response = await fetch(endpoint + '/preview?' + new URLSearchParams({ directory, attemptId }));
assert(response.ok, `Preview: ${response.status}`); const plan = await response.json();
assert.equal(plan.attemptId, attemptId); assert(plan.canClose && plan.revision > 0 && /^[A-F0-9]{64}$/.test(plan.fingerprint));
const fields = { directory, attemptId, expectedRevision: plan.revision, fingerprint: plan.fingerprint };
await writeFile(join(output, 'intent.json'), JSON.stringify({ plan, fields, operation: 'request-only', answerAuthorized: false, completionAuthorized: false }, null, 2), { flag: 'wx' });
// Same addressed AInbox request only. No answer, completion, profile application, Start or Stop.
const sent = await fetch(endpoint + '/request', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(fields) });
assert(sent.ok, `Request: ${sent.status}; preserve original intent and address, do not allocate a replacement.`);
const delivery = await sent.json(); assert(delivery.id > 0);
await writeFile(join(output, 'result.json'), JSON.stringify({ plan, fields, delivery, humanReplySent: false, attemptCompleted: false, profileApplied: false }, null, 2), { flag: 'wx' });
console.log(JSON.stringify({ requestId: delivery.id, state: delivery.state, reply: delivery.reply, attemptId, evidence: output }));
