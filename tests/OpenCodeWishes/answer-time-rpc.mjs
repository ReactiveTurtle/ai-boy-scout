// Operational source-owner read. No native writes, prompts or registry mutations.
import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { makeOwner } from '../../opencode/plugins/wishes/src/owner.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const proof = resolve(process.argv[2]); await mkdir(proof, { recursive: true });
const owner = makeOwner('D:/Projects/boy-scout');
try {
  let page, offset = 0;
  do {
    page = await owner.status({ directory: process.cwd(), offset });
    if (page.tasks.some(task => task.id === 40)) break;
    offset = page.nextOffset;
  } while (offset != null);
  assert(page.tasks.some(task => task.id === 40));
  const result = await owner.answerTime({ directory: process.cwd(), taskId: 40, offset });
  assert.equal(result.sessionID, 'ses_d5b18a8dfffee5Q6B61gP6oEej');
  assert(Number.isFinite(Date.parse(result.observedAt)));
  assert(result.lastAnswerAt === null || Date.parse(result.lastAnswerAt) <= Date.parse(result.observedAt));
  await writeFile(join(proof, 'result.json'), JSON.stringify({ sourceOwnerRead: true, installedRpc: false,
    boundedWindow: 10, result, writesSent: 0 }, null, 2));
  console.log(JSON.stringify({ sourceOwnerRead: true, installedRpc: false, ...result }));
} finally { owner.close(); }
