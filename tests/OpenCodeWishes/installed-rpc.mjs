import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, writeFile, readFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const out = resolve(process.argv[2]); await mkdir(out, { recursive: false });
const exec = promisify(execFile), directory = resolve(process.argv[3] ?? process.cwd()), taskId = Number(process.argv[4] ?? 13);
const catalog = JSON.parse((await exec('opencode', ['api', 'get', `/api/plugin?location[directory]=${encodeURIComponent(directory)}`],
  { encoding: 'utf8', windowsHide: true, timeout: 60000 })).stdout).data;
const plugin = catalog.find(item => item.id === 'boy-scout-wishes');
assert.equal(plugin?.state.status, 'active'); assert(plugin.features.rpc && plugin.features.gui && plugin.features.tui);
const release = JSON.parse(await readFile(join(plugin.source.path, 'release.json'), 'utf8'));
assert.equal(release.version, JSON.parse(await readFile(new URL('../../opencode/plugins/wishes/plugin.json', import.meta.url), 'utf8')).version);
const call = async (method, location, input, failure = false) => {
  const args = ['api', 'post', `/api/rpc/boy-scout-wishes/${method}?location[directory]=${encodeURIComponent(location)}`, '--data', JSON.stringify({ input })];
  try {
    const result = await exec('opencode', args, { encoding: 'utf8', windowsHide: true, timeout: 60000 });
    assert(!failure, 'Expected project refusal'); return JSON.parse(result.stdout).output;
  } catch (error) {
    if (!failure || !error.stdout) throw error;
    const result = JSON.parse(error.stdout); assert.equal(result.type, 'unavailable');
    return result.data.reason;
  }
};
const before = await call('status', directory, { directory });
assert.equal(before.contract, 'wish-queue-status-v1');
assert(['Running', 'Degraded', 'Unknown', 'Stopped', 'Starting', 'Paused', 'Stopping'].includes(before.processor.state));
const saved = before.tasks.find(task => task.id === taskId);
assert(saved?.session, 'Use an existing task/session from the current page; no fixture session is created');
const detail = await call('detail', directory, { directory, taskId });
assert.equal(detail.sessionID, saved.session); assert(['idle', 'running'].includes(detail.state));
const answer = process.argv.includes('--answer-time') ? await call('answerTime', directory, { directory, taskId }) : null;
if (answer) {
  assert.equal(answer.sessionID, saved.session);
  assert(Number.isFinite(Date.parse(answer.observedAt)));
  assert(answer.lastAnswerAt === null || (Number.isFinite(Date.parse(answer.lastAnswerAt)) && Date.parse(answer.lastAnswerAt) <= Date.parse(answer.observedAt)));
}
const alternate = directory.replaceAll('\\', '/').toLowerCase() === 'd:/projects/boy-scout' ? process.env.TEMP : 'D:/Projects/boy-scout';
const spoofed = await call('status', alternate, { directory }, true);
assert(spoofed.includes('Адрес RPC'));
if (answer) assert((await call('answerTime', alternate, { directory, taskId }, true)).includes('Адрес RPC'));
const foreignDirectory = 'C:/Users/denis.aktuganov/Desktop/AInbox';
const foreign = await call('status', foreignDirectory, { directory: foreignDirectory }, true);
assert(foreign.includes('проекту-владельцу'));
const after = await call('status', directory, { directory });
assert.equal(after.tasks.find(task => task.id === taskId)?.session, saved.session);
const proof = { passed: true, version: release.version, fingerprint: release.fingerprint, actualRpc: true, readOnlyRpcMethods: ['status', 'detail'],
  queueChangedDuringRead: JSON.stringify(after.tasks) !== JSON.stringify(before.tasks), processorState: after.processor.state,
  dispatcherPid: after.processor.pid, callerLocationBound: true, foreignProjectDenied: true,
  session: { id: detail.sessionID, state: detail.state, forms: detail.forms.length,
    permissions: detail.permissions.length, lastMessageLength: detail.lastMessage.length },
  ui: 'RPC-only check. Installed TUI acceptance is recorded separately by verify-tui.mjs; Web GUI remains unsupported by the inspected client.' };
if (answer) { proof.readOnlyRpcMethods.push('answerTime'); proof.answer = answer; }
await writeFile(resolve(out, 'result.json'), JSON.stringify(proof, null, 2));
console.log(JSON.stringify(proof));
