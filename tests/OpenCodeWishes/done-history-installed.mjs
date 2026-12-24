import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const proof = resolve(process.argv[2]), session = process.argv[3], candidate = resolve(process.argv[4]);
await mkdir(proof);
const exec = promisify(execFile), state = join(proof, 'client.json'), directory = process.cwd();
const run = async (file, args) => (await exec(file, args, { timeout: 60000, windowsHide: true, encoding: 'utf8', maxBuffer: 2 * 1024 * 1024 })).stdout;
const api = async path => JSON.parse(await run('opencode', ['api', 'get', path]));
const terminal = (action, ...args) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', action, '-StatePath', state, ...args]);
const side = frame => frame.text.split('\n').map(line => Array.from(line).slice(-44).join('')).join('\n');
const until = async (test, name) => {
  for (let i = 0; i < 80; i++) { const frame = await drive(proof, 'snapshot', name); if (test(frame)) return frame; await setTimeout(300); }
  throw new Error(`Not observed: ${name}`);
};
const plugin = (await api(`/api/plugin?location[directory]=${encodeURIComponent(directory)}`)).data.find(item => item.id === 'boy-scout-wishes');
assert.equal(plugin?.state.status, 'active');
const release = JSON.parse(await readFile(join(plugin.source.path, 'release.json'), 'utf8'));
assert.equal(release.version, '0.3.8');
assert.equal(release.fingerprint, JSON.parse(await readFile(join(candidate, 'release.json'), 'utf8')).fingerprint);
const tasks = []; let offset = 0;
do {
  const page = JSON.parse(await run('pwsh', ['-NoProfile', '-File', join(release.repositoryRoot, 'scripts/wishes.ps1'), 'status', '-Json', '-Limit', '20', '-Offset', String(offset)]));
  tasks.push(...page.tasks); offset = page.nextOffset;
} while (offset != null);
const completed = tasks.filter(task => task.status === 'done').sort((a, b) => b.id - a.id);
assert(completed.length > 0);
assert(tasks.find(task => task.session === session));
const target = completed.find(task => task.id === 18) ?? completed.at(-1);
const before = (await api(`/api/session/${session}/message?limit=1&order=desc&type=user`)).data.map(item => item.id);
const shots = [], capture = async name => { await terminal('Capture', '-Output', join(proof, name)); shots.push(name); };
let launched = false;
try {
  await terminal('Launch', '-SessionId', session, '-Directory', directory, '-ProofDirectory', proof); launched = true;
  await until(frame => side(frame).includes(`Прочитано ${tasks.length} / ${tasks.length}`) && side(frame).includes('Фильтр: Все'), 'installed-all-pages-default');
  await drive(proof, 'open');
  for (let i = 0; i < tasks.length; i++) await drive(proof, 'up');
  if (process.argv.includes('--wait-foreground')) {
    // Explicit attended retry: wait for the human to focus OUR maximized window.
    // No activation workaround, input into another window or relaxed guard.
    const deadline = Date.now() + 60000;
    let focused = false;
    do {
      const path = join(proof, 'foreground.json');
      await terminal('Inspect', '-Output', path);
      const value = JSON.parse(await readFile(path, 'utf8'));
      if (value.maximized && value.window === value.foreground) { focused = true; break; }
      await setTimeout(500);
    } while (Date.now() < deadline);
    assert(focused, 'Focus the owned maximized test TUI; desktop guards remain required');
  }
  await capture('installed-main.png');
  let seen = [], frame;
  for (let i = 0; i <= tasks.length; i++) {
    frame = await drive(proof, 'snapshot', `walk-${i}`);
    const match = side(frame).match(/▶ №(\d+) ·/); assert(match, 'selected row remains visible');
    const id = Number(match[1]);
    if (seen.includes(id)) break;
    seen.push(id);
    if (i < tasks.length) await drive(proof, 'down');
  }
  const doneWalk = seen.filter(id => tasks.find(task => task.id === id)?.status === 'done');
  assert.deepEqual(doneWalk, completed.map(task => task.id), 'all completed tasks are the stable final group, including older pages');
  assert.deepEqual(seen.slice(-completed.length), doneWalk);
  await capture('installed-done-tail.png');
  // Return upwards to the real completed example without mutating its task/session.
  while (Number(side(frame).match(/▶ №(\d+) ·/)?.[1]) !== target.id) frame = await drive(proof, 'up');
  await capture('installed-done-example.png');
  const lines = frame.text.split('\n'), row = lines.findIndex(line => line.lastIndexOf(`№${target.id} ·`) > frame.geometry.columns - 44);
  assert(row >= 0);
  const column = Array.from(lines[row].slice(0, lines[row].lastIndexOf(`№${target.id} ·`))).length + 2;
  await terminal('Mouse', '-RealPointer', '-Click', '-Column', String(column), '-Row', String(row), '-Columns', String(frame.geometry.columns), '-Rows', String(frame.geometry.rows));
  await until(value => value.text.includes('Подробности задачи') && value.text.includes(target.commit), 'real-completed-commit-details');
  await capture('installed-done-details.png');
  await drive(proof, 'open');
  await drive(proof, 'refresh');
  await until(value => side(value).includes(`▶ №${target.id} · В main`), 'refresh-preserves-completed-selection');
  await terminal('Key', '-Key', 'Up');
  await until(value => !side(value).includes(`▶ №${target.id} ·`), 'real-keyboard-move');
  // Open the existing own session explicitly; do not navigate into a removed legacy worktree.
  for (let i = 0; i < tasks.length; i++) await drive(proof, 'up');
  frame = await drive(proof, 'snapshot', 'own-row');
  const own = tasks.find(task => task.session === session);
  for (let i = 0; !side(frame).includes(`▶ №${own.id} ·`) && i < tasks.length; i++) frame = await drive(proof, 'down');
  assert(side(frame).includes(`▶ №${own.id} ·`));
  await drive(proof, 'enter'); await drive(proof, 'session');
  await until(value => value.route.sessionID === session, 'explicit-existing-session');
  assert.deepEqual((await api(`/api/session/${session}/message?limit=1&order=desc&type=user`)).data.map(item => item.id), before);
  await writeFile(join(proof, 'result.json'), JSON.stringify({ rendererAssertionsPassed: true, visibleUiPassed: null,
    requiresVisualReview: true, actualInstalledRpc: true, installedVersion: release.version, fingerprint: release.fingerprint,
    session, tasks: tasks.length, completed: doneWalk, target: target.id, promptsSent: 0, screenshots: shots }, null, 2));
  console.log(JSON.stringify({ rendererAssertionsPassed: true, release, screenshots: shots, requiresVisualReview: true }));
} finally { if (launched) await terminal('Close'); }
