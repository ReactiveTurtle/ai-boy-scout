import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const proof = resolve(process.argv[2]), packagePath = resolve(process.argv[3] ?? 'opencode/plugins/wishes');
await mkdir(proof);
const source = process.cwd(), previous = process.argv[4] && resolve(process.argv[4]);
const savedNative = previous && JSON.parse(await readFile(join(previous, 'native-session.json'), 'utf8'));
const repo = savedNative?.location.directory ?? join(proof, 'repo'), client = join(proof, 'client.json');
const exec = promisify(execFile);
const run = async (file, args, cwd = source) => (await exec(file, args, { cwd, windowsHide: true, timeout: 60000, encoding: 'utf8', maxBuffer: 2 * 1024 * 1024 })).stdout;
if (!savedNative) {
  await mkdir(repo);
  await run('git', ['init', '-q', '-b', 'main'], repo);
  await writeFile(join(repo, '.gitignore'), '/.agent-work/\n/artifacts/\n');
  await run('git', ['add', '.gitignore'], repo);
  await run('git', ['-c', 'user.name=UI fixture', '-c', 'user.email=fixture@example.invalid', 'commit', '-qm', 'owned dependency view fixture'], repo);
}
const api = async (method, path, body) => JSON.parse(await run('opencode', ['api', method, path, ...(body ? ['--data', JSON.stringify(body)] : [])]));
// Empty UI fixture, not a queued task/worker. No prompt or replay is sent.
const native = savedNative ?? (await api('post', '/api/session', { title: 'Wish22 empty dependency UI fixture', agent: 'build', location: { directory: repo } })).data;
assert(native?.id);
await writeFile(join(proof, 'native-session.json'), JSON.stringify({ id: native.id, location: native.location }));
await writeFile(join(proof, 'fixture.json'), JSON.stringify({ mode: 'projection', repositoryRoot: repo, packagePath }));
await writeFile(join(proof, 'control.json'), '{}');
const stamp = '2026-12-19T12:00:00Z';
let observation = { state: 'Pending', checkedAt: stamp, pendingIds: [17, 18], integratedIds: [], message: 'Ожидается интеграция: 17, 18.', nextAction: 'Дождаться интеграции зависимостей в main.' };
const project = () => writeFile(join(proof, 'projection.json'), JSON.stringify({
  status: { capabilities: { dependencyObservation: 'wish-dependencies-v1' }, observedAt: observation.checkedAt,
    processor: { state: 'Running', issues: [] }, supervision: {}, tasks: [{ id: 19, title: 'Собственный fixture: актуальные зависимости', status: 'blocked', session: native.id,
      block: { id: 'original-fixture-block', kind: 'wish-dependency', dependsOn: [17, 18], reason: 'Исходная причина сохранена', observation } }] },
  details: { 19: { sessionID: native.id, state: 'idle', observedAt: stamp, permissions: [], forms: [], lastMessage: '' } },
}));
await project();
const terminal = (action, ...args) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', action, '-StatePath', client, ...args]);
const side = frame => frame.text.split('\n').map(line => Array.from(line).slice(-44).join('')).join('\n');
const panel = frame => frame.text.split('\n').map(line => line.includes('│') ? line.slice(line.indexOf('│') + 1) : '').join('\n');
const until = async (check, name) => {
  for (let i = 0; i < 80; i++) { const frame = await drive(proof, 'snapshot', name); if (check(frame)) return frame; await setTimeout(200); }
  throw new Error(`Not observed: ${name}`);
};
const screenshots = [];
const capture = async name => { await terminal('Capture', '-Output', join(proof, name)); screenshots.push(name); };
let launched = false;
try {
  await terminal('Launch', '-SessionId', native.id, '-Directory', repo, '-ProofDirectory', proof); launched = true;
  await until(frame => side(frame).includes('Ожидает №17, №18'), 'initial-both-pending');
  await drive(proof, 'open');
  // Exercise ordinary hide/show as well: capture must show the native sidebar,
  // not merely a correct renderer buffer after a console-helper attachment.
  await drive(proof, 'sidebar'); await drive(proof, 'open');
  await until(frame => side(frame).includes('Ожидает №17, №18'), 'restored-sidebar');
  await capture('initial-sidebar.png');
  observation = { ...observation, pendingIds: [17], integratedIds: [18], message: 'Ожидается интеграция: 17.', checkedAt: '2026-12-19T12:01:00Z' };
  await project();
  // Automatic visible-view polling, no manual refresh, status mutation or prompt.
  await until(frame => side(frame).includes('Ожидает №17') && !side(frame).includes('Ожидает №17, №18'), 'automatic-partial-integration');
  await drive(proof, 'sidebar'); await drive(proof, 'open');
  await until(frame => side(frame).includes('Ожидает №17') && !side(frame).includes('Ожидает №17, №18'), 'restored-partial-sidebar');
  await capture('partial-sidebar.png');
  // Capture can move native focus; restore our public queue command before input.
  await drive(proof, 'open'); await terminal('Key', '-Key', 'Enter');
  await until(frame => panel(frame).includes('Исходные зависимости: №17, №18') && panel(frame).includes('Интеграция подтверждена: №18'), 'original-and-integrated-details');
  await capture('partial-details.png');
  observation = { state: 'Unknown', pendingIds: null, integratedIds: null, checkedAt: '2026-12-19T12:02:00Z', message: 'Fixture: main временно недоступна', nextAction: 'Восстановить проверку; затем повторить.' };
  await project(); await drive(proof, 'refresh');
  await until(frame => panel(frame).includes('Последняя успешная проверка, не текущий допуск:') && panel(frame).includes('Интеграция подтверждена: №18') && panel(frame).includes('main временно недоступна'), 'unknown-keeps-last-good');
  await capture('unknown-details.png');
  await writeFile(join(proof, 'control.json'), JSON.stringify({ failStatus: true })); await drive(proof, 'refresh');
  await until(frame => panel(frame).includes('Own controlled queue read failure') && panel(frame).includes('Интеграция подтверждена: №18'), 'owner-read-failure');
  await capture('read-error-details.png');
  await writeFile(join(proof, 'control.json'), '{}');
  observation = { state: 'Ready', pendingIds: [], integratedIds: [17, 18], checkedAt: '2026-12-19T12:03:00Z', message: 'Интеграция зависимостей подтверждена.', nextAction: 'Проверить сессию, worktree и свободный слот перед продолжением.' };
  await project(); await drive(proof, 'refresh');
  await until(frame => panel(frame).includes('Зависимости готовы; проверяется допуск') && panel(frame).includes('Интеграция подтверждена: №17, №18') && !panel(frame).includes('Последняя успешная проверка, не текущий допуск:'), 'ready-not-execution');
  await capture('ready-details.png');
  assert.deepEqual((await api('get', `/api/session/${native.id}/message?limit=1&order=desc`)).data, []);
  await writeFile(join(proof, 'result.json'), JSON.stringify({ rendererAssertionsPassed: true, visibleUiPassed: null, screenshotsRequireReview: true, controlledProjection: true, installedRpc: false, packagePath, session: native.id, promptsSent: 0, screenshots }, null, 2));
  console.log(`PASS dependency native TUI: ${proof}`);
} finally { if (launched) await terminal('Close'); }
