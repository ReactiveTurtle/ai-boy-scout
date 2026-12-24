// Real maximized native renderer/dialog/keyboard; explicitly controlled data.
// Host RPC/schema acceptance is separate. Reuses the addressed own empty session;
// this continuation never creates a native session or supplies a prompt.
import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { createHash, randomUUID } from 'node:crypto';
import { setTimeout as pause } from 'node:timers/promises';
import { drive } from './drive.mjs';
import { verifyNativeReuse, cleanupAttemptedClient } from './runtime-safety.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const source = process.cwd(), out = resolve(process.argv[2]), candidate = resolve('opencode/plugins/wishes');
await mkdir(out); // Never replay an uncertain native create into the same proof.
const previous = process.argv[3] && resolve(process.argv[3]);
assert.equal(previous, resolve('artifacts/wish29-native-91b7e6ac-r1'), 'Explicit addressed original fixture required; no arbitrary session or replacement create');
const state = join(out, 'client.json');
const exec = promisify(execFile), events = [], screenshots = [], checks = [], hashes = {};
let server, native, root, step = 'preflight';
const launch = { attempted: false, statePath: state, launchId: randomUUID() };
const requestId = 'c'.repeat(32), revision = 'd'.repeat(64);
const run = async (file, args, cwd = source) => (await exec(file, args, { cwd, windowsHide: true, timeout: 60000, maxBuffer: 4 * 1024 * 1024, encoding: 'utf8' })).stdout;
async function service() {
  const current = (await run('opencode', ['service', 'status'])).trim();
  assert.match(current, /^http:\/\/127\.0\.0\.1:\d+$/);
  if (server) assert.equal(current, server, 'Original service changed; stop without reconnect'); else server = current;
}
async function api(method, path, body) {
  await service();
  const value = JSON.parse(await run('opencode', ['api', method, path, ...(body ? ['--data', JSON.stringify(body)] : [])]));
  await service(); return value;
}
const terminal = async (action, ...args) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', action, '-StatePath', state, '-StrictInteractiveGuard', ...args]);
const readJSON = async path => JSON.parse(await readFile(path, 'utf8'));
const probeClient = async path => JSON.parse(await run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', 'Process', '-StatePath', path]));
const closeClient = (path, saved) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', 'Close', '-StatePath', path,
  '-LaunchId', saved.launchId, '-ExpectedClientPid', String(saved.pid), '-ExpectedClientStarted', saved.started, '-ExpectedClientExe', saved.exe]);
const guard = () => terminal('Inspect', '-Output', join(out, 'last-window-guard.json'));
async function action(name) { await guard(); return drive(out, name); }
const key = (name, text) => terminal('Key', '-Key', name, ...(text === undefined ? [] : ['-Text', text]));
async function until(test, name) {
  const end = Date.now() + 25000;
  while (Date.now() < end) { const frame = await drive(out, 'snapshot', name); if (test(frame.text)) { checks.push(name); return frame; } await pause(250); }
  throw new Error(`Not observed: ${name}`);
}
async function capture(name) { await terminal('Capture', '-Output', join(out, `${name}.png`)); screenshots.push(`${name}.png`); }
let observation = { state: 'Pending', checkedAt: '2026-12-19T12:01:00Z', pendingIds: [17], integratedIds: [18], message: 'Ожидается интеграция: 17.', nextAction: 'Дождаться интеграции.' };
let control = {};
const controlFile = async () => writeFile(join(out, 'control.json'), JSON.stringify(control));
const projection = () => writeFile(join(out, 'projection.json'), JSON.stringify({
  status: { capabilities: { dependencyObservation: 'wish-dependencies-v1' }, observedAt: observation.checkedAt, processor: { state: 'Running', issues: [] }, supervision: {}, tasks: [{
    id: 42, title: 'Собственный combined22+29 UI fixture', status: 'blocked', session: native.id,
    block: { id: 'own-original-block', kind: 'wish-dependency', dependsOn: [17, 18], reason: 'Исходная причина сохранена', observation },
    operationsRequiringInspection: [{ requestId, command: 'OWN inert command; NEVER EXECUTED', observation: { state: 'Unknown' } }],
  }] },
  details: { 42: { sessionID: native.id, state: 'idle', observedAt: observation.checkedAt, permissions: [], forms: [], lastMessage: '' } },
  operationProof: { taskId: 42, requestId, command: 'OWN inert command; NEVER EXECUTED', revision, checkedAt: '2026-12-19T12:00:00Z', executionState: 'Unknown', outcome: 'Unknown', reasonCode: 'LegacyScopeIncomplete', transitionEligible: false, transitionAllowed: false, transitionBasis: 'None', canResolve: true, lastResolution: null },
}));
try {
  await service();
  for (const file of ['src/tui.tsx', 'src/tui-controller.mjs', 'src/rpc.mjs', 'plugin.json']) hashes[file] = createHash('sha256').update(await readFile(join(candidate, file))).digest('hex');
  const public23 = JSON.parse(await run('pwsh', ['-NoProfile', '-File', 'D:/Projects/boy-scout/scripts/wishes.ps1', 'list', '-Id', '23', '-Json']));
  await writeFile(join(out, 'coordination23.json'), JSON.stringify(public23, null, 2));
  assert.equal(public23[0].Status, 'blocked', '23 coordination changed; re-coordinate before UI');
  assert.match(public23[0].StateReason, /safe UI window22\/29/);
  step = 'validate original saved client and fresh native GET identity/input state';
  const reuse = await verifyNativeReuse(previous, { readJSON, probe: probeClient, api });
  native = reuse.native; root = reuse.root;
  await writeFile(join(out, 'reuse-proof.json'), JSON.stringify(reuse, null, 2));
  await writeFile(join(out, 'native-session.json'), JSON.stringify({ id: native.id, location: native.location }, null, 2));
  await writeFile(join(out, 'fixture.json'), JSON.stringify({ mode: 'projection', operations: true, repositoryRoot: root, packagePath: candidate }));
  await projection(); await controlFile();
  step = 'launch exact own native client';
  Object.assign(launch, { session: native.id, exe: reuse.client.exe });
  await writeFile(join(out, 'launch-attempt.json'), JSON.stringify({ ...launch, attempted: true }, null, 2), { flag: 'wx' });
  launch.attempted = true; // Set BEFORE dispatch; helper failure may follow Start-Process.
  await terminal('Launch', '-SessionId', native.id, '-Directory', root, '-ProofDirectory', out, '-ExpectedServiceUrl', server, '-LaunchId', launch.launchId);
  await until(text => text.includes('combined22+29'), 'candidate-native-queue');
  step = 'one exact-owned focus attempt before first interactive action';
  const focus23 = JSON.parse(await run('pwsh', ['-NoProfile', '-File', 'D:/Projects/boy-scout/scripts/wishes.ps1', 'list', '-Id', '23', '-Json']));
  await writeFile(join(out, 'focus-coordination23.json'), JSON.stringify(focus23, null, 2));
  assert.equal(focus23[0].Status, 'blocked', '23 coordination changed; no activation');
  assert.match(focus23[0].StateReason, /safe UI window22\/29/);
  const focusClient = await readJSON(state);
  assert.equal(focusClient.launchId, launch.launchId); assert.equal(focusClient.session, native.id); assert.equal(focusClient.exe, launch.exe);
  await terminal('FocusOwned', '-LaunchId', launch.launchId, '-ExpectedClientPid', String(focusClient.pid),
    '-ExpectedClientStarted', focusClient.started, '-ExpectedClientExe', focusClient.exe);
  await action('open'); await until(text => text.includes('Ожидает №17'), 'partial-sidebar'); await capture('sidebar');
  await key('Enter');
  await until(text => text.includes('Интеграция подтверждена: №18') && text.includes(requestId), 'combined-details'); await capture('details');
  step = 'real reason dialog cancel and return focus';
  await action('inspect'); await until(text => text.includes('Историческая полнота scope не доказана.'), 'inspected-unknown');
  await action('reason'); await until(text => text.includes('Причина решения №42'), 'reason-dialog'); await capture('reason');
  await key('Text', 'own draft cancel'); await key('Escape');
  await until(text => !text.includes('Причина решения №42') && text.includes(requestId), 'reason-cancel-return');
  step = 'real exact Unknown confirmation cancel';
  await action('reason'); await until(text => text.includes('Причина решения №42'), 'reason-dialog-again');
  await key('Text', 'Адресное решение собственного UI fixture'); await key('Enter');
  await until(text => text.includes('Сохранённая причина:'), 'reason-saved');
  await action('resolve'); await until(text => text.includes('Подтвердить именно это решение?') && text.includes('НЕ доказана') && text.includes(requestId), 'exact-confirm'); await capture('confirm');
  await key('Escape'); await until(text => !text.includes('Подтвердить именно это решение?'), 'confirm-cancel-return');
  const countWrites = async () => JSON.parse(await readFile(join(out, 'operation-calls.json'), 'utf8')).filter(c => c.method === 'resolveInterrupted').length;
  assert.equal(await countWrites(), 0);
  step = 'lost write response requires inspect only';
  control = { loseWriteResponse: true }; await controlFile();
  await action('resolve'); await until(text => text.includes('Подтвердить именно это решение?'), 'confirm-again');
  // Saved native confirm.png shows the confirm action focused. Enter activates
  // that public dialog action; no undocumented single-letter accelerator.
  await key('Enter');
  await until(text => text.includes('Ответ решения не подтверждён'), 'unknown-write'); await capture('unknown-write');
  assert.equal(await countWrites(), 1);
  await action('resolve'); assert.equal(await countWrites(), 1);
  await action('inspect'); await until(text => text.includes('Историческое решение:') && text.includes('исход Unknown'), 'resolved-history-not-pass'); await capture('result');
  await action('resolve'); assert.equal(await countWrites(), 1);
  step = '22 Unknown/last-good and Ready remain independent';
  observation = { state: 'Unknown', checkedAt: '2026-12-19T12:02:00Z', pendingIds: null, integratedIds: null, message: 'Own main read unavailable', nextAction: 'Повторить чтение.' }; await projection(); await action('refresh');
  await until(text => text.includes('Последняя успешная проверка, не текущий допуск:') && text.includes('Интеграция подтверждена: №18'), 'dependency-last-good'); await capture('dependency-unknown');
  observation = { state: 'Ready', checkedAt: '2026-12-19T12:03:00Z', pendingIds: [], integratedIds: [17, 18], message: 'Интеграция подтверждена.', nextAction: 'Проверить допуск.' }; await projection(); await action('refresh');
  await until(text => text.includes('Зависимости готовы; проверяется допуск') && text.includes('Интеграция подтверждена: №17, №18'), 'dependency-ready-not-running'); await capture('ready');
  assert.deepEqual((await api('get', `/api/session/${native.id}/message?limit=1&order=desc`)).data, []);
  events.push('one controlled resolution; no native prompt; old historical Unknown preserved');
} catch (error) {
  process.exitCode = 1;
  await writeFile(join(out, 'failure.json'), JSON.stringify({ step, error: error.stack, actual: error.actual, expected: error.expected }, null, 2));
  console.error(`FAIL ${step}: ${error.stack}; evidence=${out}`);
} finally {
  const cleanup = await cleanupAttemptedClient(launch, { readJSON, probe: probeClient, close: closeClient });
  await writeFile(join(out, 'client-cleanup.json'), JSON.stringify(cleanup, null, 2));
  if (cleanup.state === 'UnknownLaunch') {
    process.exitCode = 1; await writeFile(join(out, 'cleanup-failure.txt'), JSON.stringify(cleanup, null, 2));
  }
  await writeFile(join(out, 'result.json'), JSON.stringify({ passed: process.exitCode !== 1, step, session: native?.id, root, candidate, hashes, checks, screenshots, events, controlledProjection: true, actualHostRpc: false, visibleUiPassed: null, screenshotsRequireReview: true, globalInstall: false }, null, 2));
  console.log(`Native proof saved: ${out}; passed=${process.exitCode !== 1}`);
}
