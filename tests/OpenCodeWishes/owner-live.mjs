import assert from 'node:assert/strict';
import { makeOwner } from '../../opencode/plugins/wishes/src/owner.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const root = 'D:/Projects/boy-scout', directory = process.argv[2] ?? root;
const owner = makeOwner(root);
try {
  const view = await owner.status({ directory });
  assert.equal(view.contract, 'wish-queue-status-v1'); assert.equal(view.processor.state, 'Running');
  const value = await owner.detail({ directory, taskId: 9 });
  assert.equal(value.sessionID, 'ses_d7d1a235effepYEH104r1PYVp5');
  assert(['idle', 'running'].includes(value.state)); assert(value.lastMessage || value.forms.length || value.permissions.length);
  console.log(JSON.stringify({ passed: true, dispatcherPid: view.processor.pid, state: value.state, forms: value.forms.length,
    permissions: value.permissions.length, lastMessageLength: value.lastMessage.length }));
} finally { owner.close(); }
