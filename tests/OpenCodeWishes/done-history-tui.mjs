import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
import { waitForeground } from './wait-foreground.mjs';
import { reuseScrollFixture } from './scroll-fixture.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const proof = resolve(process.argv[2]), packagePath = resolve(process.argv[3]), previous = process.argv[4] && resolve(process.argv[4]);
await mkdir(proof);
const exec = promisify(execFile), state = join(proof, 'client.json');
const run = async (file, args, cwd = process.cwd()) => (await exec(file, args,
  { cwd, windowsHide: true, timeout: 60000, encoding: 'utf8', maxBuffer: 2 * 1024 * 1024 })).stdout;
const api = async (method, path, body) => JSON.parse(await run('opencode', ['api', method, path, ...(body ? ['--data', JSON.stringify(body)] : [])]));
let repo, session;
if (previous) ({ repo, session } = await reuseScrollFixture(previous, { api, run, proof }));
else {
  repo = join(proof, 'repo'); await mkdir(repo);
  await run('git', ['init', '-q', '-b', 'main'], repo);
  await writeFile(join(repo, '.gitignore'), '/.agent-work/\n/artifacts/\n');
  await run('git', ['add', '.gitignore'], repo);
  await run('git', ['-c', 'user.name=UI fixture', '-c', 'user.email=fixture@example.invalid', 'commit', '-qm', 'owned Done fixture'], repo);
  session = (await api('post', '/api/session', { title: 'Wish26 Done history fixture', agent: 'build', location: { directory: repo } })).data.id;
}
await writeFile(join(proof, 'owned.json'), JSON.stringify({ repo, session }));
const tasks = Array.from({ length: 42 }, (_, i) => ({ id: 42 - i,
  status: i >= 20 ? 'done' : ['active', 'waiting', 'blocked', 'new', 'deferred', 'cancelled', 'review'][i % 7],
  title: `Fixture ${42 - i}: полное название задачи очереди`, session, agent: 'own-fixture',
  branch: `fixture/task-${42 - i}`, commit: i >= 20 ? 'a'.repeat(40) : '',
  block: i < 20 && i % 7 === 2 ? { reason: 'Own fixture dependency', kind: 'wish-dependency', dependsOn: [99],
    observation: { state: 'Pending', pendingIds: [99], integratedIds: [], checkedAt: new Date().toISOString() } } : null }));
const projection = { status: { observedAt: new Date().toISOString(), capabilities: { dependencyObservation: 'wish-dependencies-v1' },
  processor: { state: 'Unknown', issues: [] }, supervision: {}, tasks }, details: Object.fromEntries(tasks.map(task => [task.id,
    { sessionID: session, state: task.id === 42 ? 'running' : 'idle', forms: [], permissions: [], observedAt: new Date().toISOString() }])) };
const save = () => writeFile(join(proof, 'projection.json'), JSON.stringify(projection));
const control = value => writeFile(join(proof, 'control.json'), JSON.stringify(value));
await save(); await control({ statusDelay: 1000 });
await writeFile(join(proof, 'fixture.json'), JSON.stringify({ mode: 'projection', repositoryRoot: repo, packagePath, freshTimestamps: true }));
const terminal = (action, ...args) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', action, '-StatePath', state, ...args]);
const side = frame => frame.text.split('\n').map(line => Array.from(line).slice(-44).join('')).join('\n');
const until = async (test, name) => {
  for (let i = 0; i < 70; i++) { const frame = await drive(proof, 'snapshot', name); if (test(frame)) return frame; await setTimeout(200); }
  throw new Error(`Not observed: ${name}`);
};
const shots = [], capture = async name => { await terminal('Capture', '-Output', join(proof, name)); shots.push(name); };
let launched = false;
try {
  await terminal('Launch', '-SessionId', session, '-Directory', repo, '-ProofDirectory', proof); launched = true;
  await until(frame => side(frame).includes('Фильтр: Все'), 'default-main-list');
  await until(frame => side(frame).includes('Прочитано 42 / 42'), 'all-three-pages-loaded');
  await waitForeground(terminal, proof);
  await drive(proof, 'open');
  for (let i = 0; i < 42; i++) await drive(proof, 'up');
  await until(frame => side(frame).includes('▶ №42') && side(frame).includes('Выполняются'), 'mixed-running-first');
  await capture('mixed-main.png');
  // The actual owner status, not idle native activity, moves the selected row to Done.
  tasks[0].status = 'done'; tasks[0].commit = 'b'.repeat(40); await save(); await control({});
  await drive(proof, 'refresh');
  await until(frame => side(frame).includes('▶ №42 · В main') && side(frame).includes('Завершены'), 'selected-transition-to-done');
  await capture('selected-done.png');
  for (let i = 0; i < 42; i++) await drive(proof, 'down');
  const last = await until(frame => side(frame).includes('▶ №1 · В main'), 'oldest-done-in-main');
  await capture('history-tail.png');
  const lines = last.text.split('\n'), row = lines.findIndex(line => line.lastIndexOf('№1 ·') > last.geometry.columns - 44);
  assert(row >= 0);
  // Click inside the owned row, away from the leading selection/gutter cells.
  const column = last.geometry.columns - 15;
  await terminal('Mouse', '-RealPointer', '-Click', '-Column', String(column), '-Row', String(row), '-Columns', String(last.geometry.columns), '-Rows', String(last.geometry.rows));
  await until(frame => frame.text.includes('Подробности задачи') && frame.text.includes('fixture/task-1') && frame.text.includes('a'.repeat(40)), 'mouse-old-page-details-commit');
  await capture('history-details.png');
  await drive(proof, 'session');
  assert.equal((await drive(proof, 'snapshot', 'existing-native-session')).route.sessionID, session);
  await drive(proof, 'open');
  await control({ failStatusOffset: 20 }); await drive(proof, 'refresh');
  await until(frame => side(frame).includes('Ошибка чтения') && side(frame).includes('▶ №1'), 'failed-older-page-last-good');
  await capture('history-error.png');
  await control({}); await drive(proof, 'refresh');
  await until(frame => !side(frame).includes('Ошибка чтения') && side(frame).includes('▶ №1'), 'history-recovery');
  await terminal('Key', '-Key', 'Up');
  await until(frame => side(frame).includes('▶ №2'), 'real-keyboard-selection');
  assert.deepEqual((await api('get', `/api/session/${session}/message?limit=1&order=desc&type=user`)).data, []);
  await writeFile(join(proof, 'result.json'), JSON.stringify({ controlledProjection: true, actualInstalledRpc: false,
    rendererAssertionsPassed: true, visibleUiPassed: null, requiresVisualReview: true, packagePath, session, promptsSent: 0, screenshots: shots }, null, 2));
  console.log(JSON.stringify({ rendererAssertionsPassed: true, screenshots: shots, requiresVisualReview: true }));
} finally { if (launched) await terminal('Close'); }
