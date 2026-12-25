import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { randomUUID } from 'node:crypto';
import { drive } from './drive.mjs';
import { reuseScrollFixture } from './scroll-fixture.mjs';
import { cleanupAttemptedClient } from './runtime-safety.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const proof = resolve(process.argv[2]), packagePath = resolve(process.argv[3]), previous = process.argv[4] && resolve(process.argv[4]);
const rendererOnly = process.argv.includes('--renderer-only');
const clientArgument = process.argv.find(arg => arg.startsWith('--client-proof='));
const clientProof = clientArgument ? resolve(clientArgument.slice('--client-proof='.length)) : previous;
await mkdir(proof);
const exec = promisify(execFile), state = join(proof, 'client.json');
const run = async (file, args, cwd = process.cwd()) => (await exec(file, args,
  { cwd, windowsHide: true, timeout: 60000, encoding: 'utf8', maxBuffer: 2 * 1024 * 1024 })).stdout;
const api = async (method, path, body) => JSON.parse(await run('opencode', ['api', method, path, ...(body ? ['--data', JSON.stringify(body)] : [])]));
let repo, session;
if (previous) ({ repo, session } = await reuseScrollFixture(previous, { api, run, proof, clientProof }));
else {
  repo = join(proof, 'repo'); await mkdir(repo);
  await run('git', ['init', '-q', '-b', 'main'], repo);
  await writeFile(join(repo, '.gitignore'), '/.agent-work/\n/artifacts/\n');
  await run('git', ['add', '.gitignore'], repo);
  await run('git', ['-c', 'user.name=UI fixture', '-c', 'user.email=fixture@example.invalid', 'commit', '-qm', 'owned answer-time fixture'], repo);
  session = (await api('post', '/api/session', { title: 'Wish40 answer time fixture', agent: 'build', location: { directory: repo } })).data.id;
}
await writeFile(join(proof, 'owned.json'), JSON.stringify({ repo, session }));
const base = Date.now() - 86400000, at = hours => new Date(base + hours * 3600000).toISOString();
const tasks = [1, 2, 3, 5, 6, 7, 8, 9, 10].map(id => ({ id,
  status: id <= 3 ? 'waiting' : id <= 6 ? 'active' : id <= 8 ? 'blocked' : id === 9 ? 'done' : 'new',
  title: `Fixture ${id}: сортировка по ответу чата`, session, agent: 'own-fixture',
  block: id === 7 ? { reason: 'Ожидает №8', kind: 'wish-dependency', dependsOn: [8],
    observation: { state: 'Pending', pendingIds: [8], integratedIds: [], checkedAt: at(1) } } : null }));
const projection = { status: { observedAt: new Date().toISOString(), capabilities: { dependencyObservation: 'wish-dependencies-v1' },
  processor: { state: 'Unknown', issues: [] }, supervision: {}, tasks }, details: Object.fromEntries(tasks.map(task => [task.id,
    { sessionID: session, state: task.status === 'active' ? 'running' : 'idle', forms: [], permissions: [], observedAt: new Date().toISOString() }])),
  answers: { 1: null, 2: at(3), 3: at(3), 5: at(5), 6: at(1), 7: at(1), 8: at(8), 9: at(1), 10: at(1) } };
const save = () => writeFile(join(proof, 'projection.json'), JSON.stringify(projection));
const control = value => writeFile(join(proof, 'control.json'), JSON.stringify(value));
await save(); await control({ answerTimeDelay: 100 });
await writeFile(join(proof, 'fixture.json'), JSON.stringify({ mode: 'projection', repositoryRoot: repo, packagePath, freshTimestamps: true }));
const terminal = (action, ...args) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', action, '-StatePath', state,
  ...(rendererOnly ? [] : ['-StrictInteractiveGuard']), ...args]);
const side = frame => frame.text.split('\n').map(line => Array.from(line).slice(-44).join('')).join('\n');
const until = async (test, name) => {
  for (let i = 0; i < 70; i++) { const frame = await drive(proof, 'snapshot', name); if (test(frame)) return frame; await setTimeout(200); }
  throw new Error(`Not observed: ${name}`);
};
const chosen = id => until(frame => side(frame).includes(`▶ №${id} ·`), `selected-${id}`);
const shots = [], capture = async name => { if (!rendererOnly) { await terminal('Capture', '-Output', join(proof, name)); shots.push(name); } };
let launched = false;
const launch = { attempted: false, statePath: state, launchId: randomUUID() };
try {
  if (rendererOnly) { await terminal('Launch', '-SessionId', session, '-Directory', repo, '-ProofDirectory', proof); launched = true; }
  else {
    const server = (await run('opencode', ['service', 'status'])).trim();
    assert.match(server, /^http:\/\/127\.0\.0\.1:\d+$/);
    const exe = (await run('pwsh', ['-NoProfile', '-Command', '(Get-Command opencode).Source'])).trim();
    Object.assign(launch, { session, exe, attempted: true });
    await terminal('Launch', '-SessionId', session, '-Directory', repo, '-ProofDirectory', proof, '-ExpectedServiceUrl', server, '-LaunchId', launch.launchId);
  }
  await until(frame => side(frame).includes('Прочитано 9 / 9'), 'all-visible');
  if (!rendererOnly) {
    const client = JSON.parse(await readFile(state, 'utf8'));
    assert.equal(client.launchId, launch.launchId); assert.equal(client.session, session); assert.equal(client.exe, launch.exe);
    // Exactly one supported focus attempt for this original owned launch; a
    // refusal/later focus loss never enables fallback activation or capture.
    await terminal('FocusOwned', '-LaunchId', launch.launchId, '-ExpectedClientPid', String(client.pid),
      '-ExpectedClientStarted', client.started, '-ExpectedClientExe', client.exe);
  }
  await setTimeout(1500); await drive(proof, 'open');
  for (let i = 0; i < 12; i++) await drive(proof, 'up');
  if (!rendererOnly && process.argv.includes('--wait-foreground')) {
    const deadline = Date.now() + 60000; let focused = false;
    do {
      const path = join(proof, 'foreground.json'); await terminal('Inspect', '-Output', path);
      const value = JSON.parse(await readFile(path, 'utf8'));
      if (value.maximized && value.window === value.foreground) { focused = true; break; }
      await setTimeout(500);
    } while (Date.now() < deadline);
    assert(focused, 'Focus the owned maximized test TUI; desktop guards remain required');
  }
  await chosen(6); await capture('old-running-first.png');
  for (const id of [5, 3, 2, 1, 8, 7, 10, 9]) { await drive(proof, 'down'); await chosen(id); }
  await capture('done-last.png');
  for (let i = 0; i < 6; i++) await drive(proof, 'up'); await chosen(3);
  projection.answers[3] = at(6); await save(); await control({}); await drive(proof, 'refresh');
  // Wait for this source update, not merely a fixed delay/unchanged selection.
  const updatedDate = new Date(at(6)).toLocaleString('ru-RU');
  await until(frame => side(frame).includes(updatedDate), 'new-answer-date');
  await chosen(3); await capture('updated-answer-selection.png');
  await drive(proof, 'up'); await chosen(2);
  await control({ failAnswer: true }); await drive(proof, 'refresh'); await setTimeout(1000);
  await chosen(2); await until(frame => side(frame).includes('Время ответа: не подтверждено'), 'answer-failure');
  await capture('unknown-answer-time.png');
  await control({}); await drive(proof, 'refresh');
  await until(frame => side(frame).includes(updatedDate), 'recovered-answer-date');
  await chosen(2);
  if (rendererOnly) await drive(proof, 'down'); else await terminal('Key', '-Key', 'Down');
  await chosen(3);
  await drive(proof, 'enter'); await until(frame => frame.text.includes('последним 10 сообщениям'), 'bounded-window-explained');
  await capture('answer-details.png');
  assert.deepEqual((await api('get', `/api/session/${session}/message?limit=1&order=desc&type=user`)).data, []);
  await writeFile(join(proof, 'result.json'), JSON.stringify({ controlledProjection: true, installedRpc: false,
    rendererAssertionsPassed: true, visibleUiPassed: rendererOnly ? false : null, requiresVisualReview: true, rendererOnly, packagePath, session, promptsSent: 0, screenshots: shots }, null, 2));
  console.log(JSON.stringify({ rendererAssertionsPassed: true, screenshots: shots, requiresVisualReview: true }));
} finally {
  if (rendererOnly) { if (launched) await terminal('Close'); }
  else {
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
