// Installed production UI only: no projection injection, prompt or queue write.
import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { randomUUID } from 'node:crypto';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
import { cleanupAttemptedClient } from './runtime-safety.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const proof = resolve(process.argv[2]), candidate = resolve(process.argv[3]), directory = process.cwd();
const session = 'ses_d5b18a8dfffee5Q6B61gP6oEej', taskId = 40;
await mkdir(proof);
const exec = promisify(execFile), state = join(proof, 'client.json');
const run = async (file, args) => (await exec(file, args, { windowsHide: true, timeout: 60000, encoding: 'utf8', maxBuffer: 2 * 1024 * 1024 })).stdout;
const api = async path => JSON.parse(await run('opencode', ['api', 'get', path]));
const expected = JSON.parse(await readFile(join(candidate, 'release.json'), 'utf8'));
const plugin = (await api(`/api/plugin?location[directory]=${encodeURIComponent(directory)}`)).data.find(item => item.id === 'boy-scout-wishes');
assert.equal(plugin?.state.status, 'active');
const release = JSON.parse(await readFile(join(plugin.source.path, 'release.json'), 'utf8'));
assert.equal(release.version, '0.3.10'); assert.equal(release.fingerprint, expected.fingerprint);
const native = (await api(`/api/session/${session}`)).data;
assert.equal(native.id, session); assert.equal(resolve(native.location.directory).toLowerCase(), directory.toLowerCase());
const userIds = async () => (await api(`/api/session/${session}/message?limit=3&order=desc&type=user`)).data.map(item => item.id);
const before = await userIds();
const service = (await run('opencode', ['service', 'status'])).trim(); assert.match(service, /^http:\/\/127\.0\.0\.1:\d+$/);
const exe = (await run('pwsh', ['-NoProfile', '-Command', '(Get-Command opencode).Source'])).trim();
const launch = { attempted: false, statePath: state, launchId: randomUUID(), session, exe };
const terminal = (action, ...args) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', action,
  '-StatePath', state, '-StrictInteractiveGuard', ...args]);
const side = frame => frame.text.split('\n').map(line => Array.from(line).slice(-44).join('')).join('\n');
const until = async (check, name) => {
  for (let i = 0; i < 80; i++) { const frame = await drive(proof, 'snapshot', name); if (check(frame)) return frame; await setTimeout(250); }
  throw new Error(`Not observed: ${name}`);
};
const screenshots = [], capture = async name => { await terminal('Capture', '-Output', join(proof, name)); screenshots.push(name); };
try {
  launch.attempted = true;
  await terminal('Launch', '-SessionId', session, '-Directory', directory, '-ProofDirectory', proof, '-ExpectedServiceUrl', service, '-LaunchId', launch.launchId);
  await until(frame => side(frame).includes('В группах: старые ответы выше'), 'installed-new-ui');
  const client = JSON.parse(await readFile(state, 'utf8'));
  assert.equal(client.launchId, launch.launchId); assert.equal(client.session, session); assert.equal(client.exe, exe);
  await terminal('FocusOwned', '-LaunchId', launch.launchId, '-ExpectedClientPid', String(client.pid), '-ExpectedClientStarted', client.started, '-ExpectedClientExe', exe);
  await drive(proof, 'open');
  let frame = await drive(proof, 'snapshot', 'current-selection');
  for (let i = 0; i < 120 && !side(frame).includes(`▶ №${taskId} ·`); i++) { await drive(proof, 'up'); frame = await drive(proof, 'snapshot', 'seek-own-up'); }
  for (let i = 0; i < 120 && !side(frame).includes(`▶ №${taskId} ·`); i++) { await drive(proof, 'down'); frame = await drive(proof, 'snapshot', 'seek-own-down'); }
  assert(side(frame).includes(`▶ №${taskId} ·`), 'Own task remains discoverable');
  await capture('installed-answer-order.png');
  await drive(proof, 'refresh');
  await until(frame => side(frame).includes(`▶ №${taskId} ·`) && (side(frame).includes('Время ответа:') || side(frame).includes('Ответ:')), 'refresh-retains-selection-and-time-state');
  await capture('installed-refresh.png');
  await terminal('Key', '-Key', 'Enter');
  await until(frame => frame.text.includes('Подробности задачи') && frame.text.includes('последним 10 сообщениям'), 'installed-window-explanation');
  await capture('installed-answer-details.png');
  await drive(proof, 'open'); await terminal('Key', '-Key', 'Down');
  await until(frame => /▶ №\d+ ·/.test(side(frame)) && !side(frame).includes(`▶ №${taskId} ·`), 'real-keyboard-navigation');
  assert.deepEqual(await userIds(), before, 'No user prompt was sent');
  await writeFile(join(proof, 'result.json'), JSON.stringify({ installedProductionUi: true, version: release.version,
    fingerprint: release.fingerprint, rendererAssertionsPassed: true, visibleUiPassed: null, requiresVisualReview: true,
    session, promptsSent: 0, screenshots }, null, 2));
  console.log(JSON.stringify({ installedProductionUi: true, rendererAssertionsPassed: true, screenshots, requiresVisualReview: true }));
} finally {
  const cleanup = await cleanupAttemptedClient(launch, {
    readJSON: async path => JSON.parse(await readFile(path, 'utf8')),
    probe: async path => JSON.parse(await run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', 'Process', '-StatePath', path])),
    close: (path, saved) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', 'Close', '-StatePath', path,
      '-LaunchId', saved.launchId, '-ExpectedClientPid', String(saved.pid), '-ExpectedClientStarted', saved.started, '-ExpectedClientExe', saved.exe]),
  });
  await writeFile(join(proof, 'cleanup.json'), JSON.stringify(cleanup, null, 2)); assert.notEqual(cleanup.state, 'UnknownLaunch', cleanup.error);
}
