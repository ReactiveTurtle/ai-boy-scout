// Native TUI proof: controlled source projection, or actual installed read-only UI.
// No task/session messages, queue writes, reloads or process-recovery fallback.
import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { randomUUID } from 'node:crypto';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
import { cleanupAttemptedClient } from './runtime-safety.mjs';
import { reuseScrollFixture } from './scroll-fixture.mjs';
import { compactText } from '../../opencode/plugins/wishes/src/tui-controller.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const proof = resolve(process.argv[2]), candidate = resolve(process.argv[3]);
const installed = process.argv.includes('--installed'), rendererOnly = process.argv.includes('--renderer-only');
const ownershipOnly = process.argv.includes('--ownership-only');
const reuseArg = process.argv.find(arg => arg.startsWith('--reuse='));
const previous = reuseArg && resolve(reuseArg.slice(8));
const clientArg = process.argv.find(arg => arg.startsWith('--client-proof='));
const clientProof = clientArg ? resolve(clientArg.slice(15)) : previous;
await mkdir(proof);
const exec = promisify(execFile), state = join(proof, 'client.json');
const run = async (file, args, cwd = process.cwd()) => (await exec(file, args,
  { cwd, windowsHide: true, timeout: 60000, encoding: 'utf8', maxBuffer: 2 * 1024 * 1024 })).stdout;
const api = async (method, path, body) => JSON.parse(await run('opencode', ['api', method, path, ...(body ? ['--data', JSON.stringify(body)] : [])]));
let repo, session;
if (installed) {
  repo = process.cwd(); session = process.env.OPENCODE_SESSION_ID;
  assert(session?.startsWith('ses_'));
  const native = (await api('get', `/api/session/${session}`)).data;
  assert.equal(resolve(native.location.directory).toLowerCase(), repo.toLowerCase());
  const plugin = (await api('get', `/api/plugin?location[directory]=${encodeURIComponent(repo)}`)).data.find(item => item.id === 'boy-scout-wishes');
  assert.equal(plugin?.state.status, 'active');
  const actual = JSON.parse(await readFile(join(plugin.source.path, 'release.json'), 'utf8'));
  const expected = JSON.parse(await readFile(join(candidate, 'release.json'), 'utf8'));
  assert.equal(actual.version, '0.3.12'); assert.equal(actual.fingerprint, expected.fingerprint);
} else if (previous) ({ repo, session } = await reuseScrollFixture(previous, { api, run, proof, clientProof }));
else {
  repo = join(proof, 'repo'); await mkdir(repo);
  await run('git', ['init', '-q', '-b', 'main'], repo);
  await writeFile(join(repo, '.gitignore'), '/.agent-work/\n/artifacts/\n');
  await run('git', ['add', '.gitignore'], repo);
  await run('git', ['-c', 'user.name=UI fixture', '-c', 'user.email=fixture@example.invalid', 'commit', '-qm', 'owned compact chains fixture'], repo);
  session = (await api('post', '/api/session', { title: 'Compact queue UI fixture', agent: 'build', location: { directory: repo } })).data.id;
}
await writeFile(join(proof, 'owned.json'), JSON.stringify({ repo, session }));
const before = (await api('get', `/api/session/${session}/message?limit=3&order=desc&type=user`)).data.map(item => item.id);
const reason = 'Полная причина блокировки: ' + 'Длинное описание '.repeat(3) + 'КОНЕЦ ПРИЧИНЫ';
const title = 'Длинный русский заголовок задачи, который точно превышает сорок символов';
const task = (id, pending = []) => ({ id, status: 'blocked', title: id === 39 ? title : `Проверка цепочки ${id}`, session,
  block: { id: `own-block-${id}`, kind: 'wish-dependency', dependsOn: pending, reason,
    observation: { state: 'Pending', pendingIds: pending, integratedIds: [], checkedAt: new Date().toISOString() } } });
const tasks = [task(39, [38]), task(38, [27]), task(27, [22]), task(32, [30, 31]), task(30, [27]), task(31, [16]),
  { id: 22, title: 'Назначенная задача', status: 'active', session }, { id: 16, title: 'Ожидает человека', status: 'waiting', session },
  { id: 34, title: 'Очередь сборки', status: 'blocked', session, block: { kind: 'build-test.lock', reason,
    observation: { state: 'Pending', position: 2, queuedCount: 3 } } }];
const projection = { status: { observedAt: new Date().toISOString(), capabilities: { dependencyObservation: 'wish-dependencies-v1' },
  processor: { state: 'Unknown', issues: [] }, supervision: {}, tasks },
  details: Object.fromEntries(tasks.map(task => [task.id, { sessionID: session, state: 'idle', forms: [], permissions: [], observedAt: new Date().toISOString() }])) };
const save = () => writeFile(join(proof, 'projection.json'), JSON.stringify(projection));
const control = value => writeFile(join(proof, 'control.json'), JSON.stringify(value));
if (!installed) {
  await save(); await control({});
  await writeFile(join(proof, 'fixture.json'), JSON.stringify({ mode: 'projection', repositoryRoot: repo, packagePath: candidate, freshTimestamps: true }));
}
const terminal = (action, ...args) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', action,
  '-StatePath', state, ...(rendererOnly ? [] : ['-StrictInteractiveGuard']), ...args]);
const side = frame => frame.text.split('\n').map(line => Array.from(line).slice(-44).join('')).join('\n');
const joined = text => text.replace(/[\s█▀▄│]/gu, '');
const until = async (check, name) => {
  for (let i = 0; i < 80; i++) { const frame = await drive(proof, 'snapshot', name); if (check(frame)) return frame; await setTimeout(200); }
  throw new Error(`Not observed: ${name}`);
};
const seek = async id => {
  await drive(proof, 'open');
  let last;
  for (let i = 0; i < 60; i++) {
    const frame = await drive(proof, 'up');
    const current = side(frame).match(/▶ №(\d+) ·/)?.[1];
    if (current && current === last) break;
    last = current;
  }
  for (let i = 0; i < 60; i++) {
    const frame = await drive(proof, 'snapshot', `seek-${id}`);
    if (side(frame).includes(`▶ №${id} ·`)) return frame;
    await drive(proof, 'down');
  }
  throw new Error(`Task ${id} is not selectable`);
};
const shots = [], capture = async name => {
  if (!rendererOnly) { await terminal('Capture', '-Output', join(proof, name)); shots.push(name); }
};
const exe = (await run('pwsh', ['-NoProfile', '-Command', '(Get-Command opencode).Source'])).trim();
const launch = { attempted: false, statePath: state, launchId: randomUUID(), session, exe };
try {
  const service = (await run('opencode', ['service', 'status'])).trim(); assert.match(service, /^http:\/\/127\.0\.0\.1:\d+$/);
  launch.attempted = true;
  await terminal('Launch', '-SessionId', session, '-Directory', repo, '-ProofDirectory', proof,
    ...(rendererOnly ? [] : ['-ExpectedServiceUrl', service, '-LaunchId', launch.launchId,
      ...(!ownershipOnly || process.argv.includes('--dedicated') ? ['-DedicatedTerminal'] : [])]));
  await until(frame => frame.text.includes('Прочитано '), 'queue-loaded');
  if (ownershipOnly) {
    await terminal('WindowOwnership', '-Output', join(proof, 'window-ownership.json'));
    console.log(await readFile(join(proof, 'window-ownership.json'), 'utf8'));
    process.exitCode = 0;
  } else {
  if (!rendererOnly) {
    const client = JSON.parse(await readFile(state, 'utf8'));
    await terminal('FocusOwned', '-LaunchId', launch.launchId, '-ExpectedClientPid', String(client.pid),
      '-ExpectedClientStarted', client.started, '-ExpectedClientExe', exe);
  }
  await seek(22); await until(frame => side(frame).includes('Назначено'), 'assignment-preserved');
  await seek(39);
  let frame = await until(frame => side(frame).includes('№39 → №38 → №27 → №22'), 'transitive-chain');
  if (!installed) {
    assert(joined(side(frame)).includes(joined(compactText(title))));
    assert(joined(side(frame)).includes(joined(compactText(reason))));
    assert(!side(frame).includes('КОНЕЦ ПРИЧИНЫ'));
  }
  await capture('compact-chain.png');
  await drive(proof, 'refresh');
  await until(frame => side(frame).includes('▶ №39 ·') && side(frame).includes('№39 → №38 → №27 → №22'), 'selection-after-refresh');
  await drive(proof, 'close'); await drive(proof, 'open');
  await until(frame => side(frame).includes('▶ №39 ·'), 'selection-after-reopen');
  await drive(proof, 'enter');
  await until(frame => frame.text.includes('Подробности задачи') && frame.text.includes('Полная причина:'), 'full-details');
  if (!installed) await until(frame => joined(frame.text).includes('КОНЕЦПРИЧИНЫ'), 'untruncated-reason');
  await capture('full-details.png');
  await seek(32); await until(frame => side(frame).includes('№32 → ['), 'branched-chain');
  await capture('branching.png');
  if (!installed) {
    tasks[2].block.observation = { state: 'Unknown', pendingIds: null, integratedIds: null };
    await save(); await seek(39); await drive(proof, 'refresh');
    await until(frame => side(frame).includes('№39 → №38 → №27 → ?'), 'unknown-stops-path');
    await capture('unknown-chain.png');
    await control({ failStatus: true }); await drive(proof, 'refresh');
    await until(frame => side(frame).includes('Последние данные'), 'failed-read-is-historical');
    await control({}); tasks[2] = task(27, [22]); projection.status.tasks = tasks; await save(); await drive(proof, 'refresh');
    await until(frame => side(frame).includes('№39 → №38 → №27 → №22'), 'recovery');
    await seek(34); await until(frame => side(frame).includes('Очередь сборок: 2 из 3'), 'fifo-preserved');
    await capture('resource-queue.png');
  }
  assert.deepEqual((await api('get', `/api/session/${session}/message?limit=3&order=desc&type=user`)).data.map(item => item.id), before);
  await writeFile(join(proof, 'result.json'), JSON.stringify({ rendererAssertionsPassed: true, visibleUiPassed: false,
    requiresVisualReview: !rendererOnly, rendererOnly, installedProductionUi: installed, controlledProjection: !installed,
    candidate, session, promptsSent: 0, screenshots: shots }, null, 2));
  console.log(JSON.stringify({ rendererAssertionsPassed: true, installedProductionUi: installed, screenshots: shots }));
  }
} finally {
  if (rendererOnly) {
    if (launch.attempted) await terminal('Close');
  } else {
    const cleanup = await cleanupAttemptedClient(launch, {
      readJSON: async path => JSON.parse(await readFile(path, 'utf8')),
      probe: async path => JSON.parse(await run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', 'Process', '-StatePath', path])),
      close: (path, saved) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', 'Close', '-StatePath', path,
        '-LaunchId', saved.launchId, '-ExpectedClientPid', String(saved.pid), '-ExpectedClientStarted', saved.started, '-ExpectedClientExe', saved.exe]),
    });
    await writeFile(join(proof, 'cleanup.json'), JSON.stringify(cleanup, null, 2));
    assert.notEqual(cleanup.state, 'UnknownLaunch', cleanup.error);
  }
}
