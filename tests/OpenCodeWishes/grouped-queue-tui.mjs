import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const proof = resolve(process.argv[2]), packagePath = resolve(process.argv[3] ?? 'opencode/plugins/wishes');
const previous = process.argv[4] && resolve(process.argv[4]);
await mkdir(proof);
const exec = promisify(execFile), state = join(proof, 'client.json');
const run = async (file, args, cwd = process.cwd()) => (await exec(file, args,
  { cwd, windowsHide: true, timeout: 60000, encoding: 'utf8', maxBuffer: 2 * 1024 * 1024 })).stdout;
const api = async (method, path, body) => JSON.parse(await run('opencode', ['api', method, path, ...(body ? ['--data', JSON.stringify(body)] : [])]));
let repo, session;
if (previous) ({ repo, session } = JSON.parse(await readFile(join(previous, 'owned.json'), 'utf8')));
else {
  repo = join(proof, 'repo'); await mkdir(repo);
  await run('git', ['init', '-q', '-b', 'main'], repo);
  await writeFile(join(repo, '.gitignore'), '/.agent-work/\n/artifacts/\n');
  await run('git', ['add', '.gitignore'], repo);
  await run('git', ['-c', 'user.name=UI fixture', '-c', 'user.email=fixture@example.invalid', 'commit', '-qm', 'owned grouping fixture'], repo);
  session = (await api('post', '/api/session', { title: 'Wish24 grouped queue fixture', agent: 'build', location: { directory: repo } })).data.id;
}
await writeFile(join(proof, 'owned.json'), JSON.stringify({ repo, session }));
const tasks = [
  { id: 9, status: 'new' }, { id: 8, status: 'blocked' }, { id: 7, status: 'active' },
  { id: 6, status: 'waiting' }, { id: 5, status: 'blocked' }, { id: 4, status: 'active' },
  { id: 3, status: 'active' }, { id: 2, status: 'deferred' }, { id: 1, status: 'done' },
].map(task => ({ ...task, title: `Fixture ${task.id}`, session, agent: 'own-fixture', block: task.status === 'blocked' ? {
  id: `own-block-${task.id}`, kind: 'wish-dependency', dependsOn: task.id === 8 ? [5] : [99],
  observation: { state: 'Pending', pendingIds: task.id === 8 ? [5] : [99], integratedIds: [], checkedAt: new Date().toISOString() },
} : null }));
const projection = { status: { observedAt: new Date().toISOString(), capabilities: { dependencyObservation: 'wish-dependencies-v1' },
  processor: { state: 'Unknown', issues: [] }, supervision: {}, tasks }, details: Object.fromEntries(tasks.map(task => [task.id,
    { sessionID: session, state: task.id === 7 ? 'running' : task.id === 3 ? 'unknown' : 'idle', forms: [], permissions: [], observedAt: new Date().toISOString() }])) };
const save = () => writeFile(join(proof, 'projection.json'), JSON.stringify(projection));
const control = value => writeFile(join(proof, 'control.json'), JSON.stringify(value));
await save(); await control({ detailDelay: 2000 });
await writeFile(join(proof, 'fixture.json'), JSON.stringify({ mode: 'projection', repositoryRoot: repo, packagePath, freshTimestamps: true }));
const terminal = (action, ...args) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', action, '-StatePath', state, ...args]);
const side = frame => frame.text.split('\n').map(line => Array.from(line).slice(-44).join('')).join('\n');
const until = async (test, name) => {
  for (let i = 0; i < 70; i++) { const frame = await drive(proof, 'snapshot', name); if (test(frame)) return frame; await setTimeout(200); }
  throw new Error(`Not observed: ${name}`);
};
const shots = [];
const capture = async name => { await terminal('Capture', '-Output', join(proof, name)); shots.push(name); };
const refresh = async (value = {}) => {
  await control(value); await setTimeout(5200); // Keep the production single-flight TTL.
  await drive(proof, 'refresh');
};
let launched = false;
try {
  await terminal('Launch', '-SessionId', session, '-Directory', repo, '-ProofDirectory', proof); launched = true;
  await until(frame => side(frame).includes('Ожидают ответа'), 'queue-before-preview');
  await drive(proof, 'open');
  await until(frame => side(frame).includes('Выполняются'), 'confirmed-running-first');
  if (process.argv.includes('--diagnose-capture')) {
    for (let i = 0; i < tasks.length; i++) await drive(proof, 'up');
    await capture('before-key-helper.png');
    await terminal('Key', '-Key', 'Down');
    await capture('after-key-helper.png');
    await writeFile(join(proof, 'result.json'), JSON.stringify({ captureDiagnostic: true, visibleUiPassed: null, requiresVisualReview: true, screenshots: shots }));
    process.exitCode = 0;
  } else {
  // Select the running row, then verify actual keyboard details and real mouse selection.
  for (let i = 0; i < tasks.length; i++) await terminal('Key', '-Key', 'Up');
  const first = await until(frame => side(frame).includes('▶ №7'), 'running-selected');
  assert(side(first).indexOf('№7') < side(first).indexOf('№6'));
  await capture('running-first.png');
  const lines = first.text.split('\n'), row = lines.findIndex(line => line.lastIndexOf('№7 ·') > first.geometry.columns - 44);
  assert(row >= 0);
  const column = Array.from(lines[row].slice(0, lines[row].lastIndexOf('№7 ·'))).length + 2;
  await terminal('Mouse', '-RealPointer', '-Click', '-Column', String(column), '-Row', String(row), '-Columns', String(first.geometry.columns), '-Rows', String(first.geometry.rows));
  await until(frame => frame.text.includes('Подробности задачи') && frame.text.includes('№7 · Назначено'), 'mouse-details');
  await drive(proof, 'open');
  await terminal('Key', '-Key', 'Down');
  await until(frame => side(frame).includes('▶ №6'), 'keyboard-human-wait');
  // A native transition moves another row; selected identity and focus remain.
  projection.details[7].state = 'idle'; await save(); await refresh();
  await until(frame => side(frame).includes('▶ №6') && !side(frame).includes('Выполняются'), 'idle-retains-selection');
  projection.details[7].state = 'running'; await save(); await refresh();
  await until(frame => side(frame).includes('▶ №6') && side(frame).includes('Выполняются'), 'running-retains-selection');
  await terminal('Key', '-Key', 'Down');
  const blocked = await until(frame => side(frame).includes('▶ №5'), 'blocker-before-dependent');
  assert(side(blocked).indexOf('№5') < side(blocked).indexOf('№8'));
  await capture('blocker-before-dependent.png');
  await refresh({ failDetail: true });
  await until(frame => side(frame).includes('Unknown') && !side(frame).includes('Выполняются'), 'native-failure-demotes-running');
  await capture('native-unknown.png');
  await refresh({ staleDetail: true });
  await until(frame => !side(frame).includes('Выполняются'), 'stale-is-not-running');
  await refresh();
  await until(frame => side(frame).includes('Выполняются'), 'native-recovered');
  await control({ failStatus: true }); await drive(proof, 'refresh');
  await until(frame => side(frame).includes('Ошибка чтения') && side(frame).includes('▶ №5'), 'queue-last-good-selection');
  await capture('last-good-error.png');
  await control({}); await drive(proof, 'refresh');
  await until(frame => !side(frame).includes('Ошибка чтения') && side(frame).includes('▶ №5'), 'queue-recovered');
  assert.deepEqual((await api('get', `/api/session/${session}/message?limit=1&order=desc&type=user`)).data, []);
  await writeFile(join(proof, 'result.json'), JSON.stringify({ controlledProjection: true, actualInstalledRpc: false,
    rendererAssertionsPassed: true, visibleUiPassed: null, requiresVisualReview: true, packagePath, session, promptsSent: 0, screenshots: shots }, null, 2));
  console.log(JSON.stringify({ rendererAssertionsPassed: true, screenshots: shots, requiresVisualReview: true }));
  }
} finally { if (launched) await terminal('Close'); }
