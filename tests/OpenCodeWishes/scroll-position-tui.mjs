import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join, dirname } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
import { waitForeground } from './wait-foreground.mjs';
import { reuseScrollFixture } from './scroll-fixture.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const proof = resolve(process.argv[2]), packagePath = resolve(process.argv[3]), previous = process.argv[4] && resolve(process.argv[4]);
await mkdir(dirname(proof), { recursive: true }); await mkdir(proof);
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
  await run('git', ['-c', 'user.name=UI fixture', '-c', 'user.email=fixture@example.invalid', 'commit', '-qm', 'owned scroll fixture'], repo);
  session = (await api('post', '/api/session', { title: 'Wish41 scroll fixture', agent: 'build', location: { directory: repo } })).data.id;
}
await writeFile(join(proof, 'owned.json'), JSON.stringify({ repo, session }));
const tasks = Array.from({ length: 60 }, (_, i) => ({ id: 60 - i, status: 'waiting',
  title: `Fixture ${60 - i}: полное название задачи очереди`, session, agent: 'own-fixture' }));
const projection = { status: { observedAt: new Date().toISOString(), capabilities: {}, processor: { state: 'Unknown', issues: [] }, supervision: {}, tasks },
  details: Object.fromEntries(tasks.map(task => [task.id, { sessionID: session, state: 'idle', forms: [], permissions: [], observedAt: new Date().toISOString() }])) };
const save = () => writeFile(join(proof, 'projection.json'), JSON.stringify(projection));
await save(); await writeFile(join(proof, 'control.json'), '{}');
await writeFile(join(proof, 'fixture.json'), JSON.stringify({ mode: 'projection', repositoryRoot: repo, packagePath, freshTimestamps: true }));
const terminal = (action, ...args) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', action, '-StatePath', state, ...args]);
const side = frame => frame.text.split('\n').map(line => Array.from(line).slice(-44).join('')).join('\n');
const ids = frame => [...side(frame).matchAll(/№(\d+) ·/g)].map(match => Number(match[1]));
const until = async (test, name) => {
  for (let i = 0; i < 80; i++) { const frame = await drive(proof, 'snapshot', name); if (test(frame)) return frame; await setTimeout(200); }
  throw new Error(`Not observed: ${name}`);
};
const wheel = async (frame, amount) => {
  const row = frame.text.split('\n').findIndex(line => line.includes('Фильтр: Все')) + 8;
  await terminal('Mouse', '-RealPointer', '-Wheel', String(amount), '-Column', String(frame.geometry.columns - 15), '-Row', String(row),
    '-Columns', String(frame.geometry.columns), '-Rows', String(frame.geometry.rows));
  await setTimeout(300);
};
const screenshots = [], capture = async name => { await terminal('Capture', '-Output', join(proof, name)); screenshots.push(name); };
const reopen = async (before, name) => {
  const expected = ids(before), first = expected[0];
  assert(expected.length, 'Close a real scrolled list, not a loading/empty state');
  const row = frame => side(frame).split('\n').findIndex(line => line.includes(`№${first} ·`));
  // This is the real host sidebar close, not blur, a details-panel close or
  // replacing DTOs. /wishes must create/open its ordinary contribution again.
  await drive(proof, 'sidebar');
  await until(frame => !side(frame).includes('Очередь задач'), `${name}-closed`);
  await capture(`${name}-closed.png`);
  await drive(proof, 'open');
  const after = await until(frame => side(frame).includes('Очередь задач') && ids(frame).length, `${name}-reopened`);
  assert.deepEqual(ids(after), expected, 'Reopen restores the reading position, not an offscreen selected task');
  assert.equal(row(after), row(before), 'Reopen retains the exact visible anchor offset');
  await capture(`${name}-reopened.png`);
  return after;
};
let launched = false;
try {
  await terminal('Launch', '-SessionId', session, '-Directory', repo, '-ProofDirectory', proof); launched = true;
  const start = await until(frame => side(frame).includes('Прочитано 60 / 60'), 'loaded');
  await waitForeground(terminal, proof);
  await drive(proof, 'open');
  await wheel(start, -12);
  const middle = await until(frame => ids(frame).length && !ids(frame).includes(60), 'wheel-away-from-selected');
  const before = ids(middle);
  await capture('middle-before-refresh.png');
  await drive(proof, 'refresh');
  const refreshed = await until(frame => side(frame).includes('Прочитано 60 / 60'), 'refreshed');
  assert.deepEqual(ids(refreshed), before, 'Ordinary refresh must not reveal the offscreen selection at the top');
  // Wait through a genuine automatic poll as well as manual refresh.
  await setTimeout(16000);
  assert.deepEqual(ids(await drive(proof, 'snapshot', 'automatic-poll')), before);
  const reopened = await reopen(await drive(proof, 'snapshot', 'middle-before-close'), 'middle');
  await reopen(reopened, 'middle-repeat');
  tasks.unshift({ ...tasks[0], id: 61, title: 'Fixture 61: новая задача перед видимой областью' });
  tasks.find(task => task.id === 59).status = 'done';
  await save(); await drive(proof, 'refresh');
  await until(frame => side(frame).includes('Прочитано 61 / 61'), 'new-row-and-reorder-loaded');
  assert.deepEqual(ids(await drive(proof, 'snapshot', 'anchor-after-reorder')), before, 'Visible ID anchor must survive insertion and status reordering above it');
  await capture('middle-after-updates.png');
  for (let attempt = 0; attempt < 4; attempt++) {
    const frame = await drive(proof, 'snapshot', `tail-wheel-${attempt}`);
    if (ids(frame).includes(59) && side(frame).includes('Завершены')) break;
    await wheel(frame, -120);
  }
  const tail = await until(frame => ids(frame).includes(59) && side(frame).includes('Завершены'), 'wheel-to-end');
  const tailIds = ids(tail);
  tasks.unshift({ ...tasks[0], id: 62, title: 'Fixture 62: новая строка при чтении конца' });
  tasks.find(task => task.id === 57).status = 'new';
  await save();
  await drive(proof, 'refresh'); await setTimeout(1500);
  const updatedTail = await drive(proof, 'snapshot', 'tail-after-refresh');
  assert.equal(ids(updatedTail)[0], tailIds[0], 'Tail reader stays at the same first task while status changes insert content below it');
  assert.equal(side(updatedTail).split('\n').findIndex(line => line.includes(`№${tailIds[0]} ·`)),
    side(tail).split('\n').findIndex(line => line.includes(`№${tailIds[0]} ·`)), 'Anchor retains its exact screen row');
  await capture('tail-after-refresh.png');
  await reopen(updatedTail, 'tail');
  await terminal('Key', '-Key', 'Down');
  await until(frame => side(frame).includes('▶ №58'), 'keyboard-retains-selected-id-and-reveals-next');
  for (let i = 0; i < 65; i++) await drive(proof, 'up');
  const top = await until(frame => side(frame).includes('▶ №62'), 'intentional-return-to-start');
  await capture('intentional-start.png');
  const lines = top.text.split('\n'), row = lines.findIndex(line => line.lastIndexOf('№61 ·') > top.geometry.columns - 44);
  assert(row >= 0);
  await terminal('Mouse', '-RealPointer', '-Click', '-Column', String(top.geometry.columns - 15), '-Row', String(row),
    '-Columns', String(top.geometry.columns), '-Rows', String(top.geometry.rows));
  await until(frame => frame.text.includes('Подробности задачи') && frame.text.includes('№61 · Ожидает ответа'), 'mouse-select-and-open-details');
  await drive(proof, 'close');
  await until(frame => side(frame).includes('▶ №61'), 'mouse-selection-retained');
  assert.deepEqual((await api('get', `/api/session/${session}/message?limit=1&order=desc&type=user`)).data, []);
  await writeFile(join(proof, 'result.json'), JSON.stringify({ rendererAssertionsPassed: true, controlledProjection: true, session, packagePath, screenshots, promptsSent: 0, requiresVisualReview: true }, null, 2));
  console.log('Native scroll assertions PASS; screenshots require visual review.');
} finally { if (launched) await terminal('Close'); }
