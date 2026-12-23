import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
import { orderBlocked } from '../../opencode/plugins/wishes/src/tui-controller.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const proof = resolve(process.argv[2]), session = process.argv[3], directory = process.cwd();
await mkdir(proof);
const exec = promisify(execFile), state = join(proof, 'client.json');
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
assert.equal(release.version, '0.3.7');
assert.equal(release.fingerprint, JSON.parse(await readFile('artifacts/wish24-package-037/release.json', 'utf8')).fingerprint);
const projection = JSON.parse(await run('pwsh', ['-NoProfile', '-File', join(release.repositoryRoot, 'scripts/wishes.ps1'), 'status', '-Json', '-Limit', '20']));
const own = projection.tasks.find(task => task.session === session); assert(own);
const before = (await api(`/api/session/${session}/message?limit=1&order=desc&type=user`)).data.map(item => item.id);
const shots = [], capture = async name => { await terminal('Capture', '-Output', join(proof, name)); shots.push(name); };
const filter = async (title, label = title) => {
  await drive(proof, 'open'); await drive(proof, 'filter');
  await until(frame => frame.text.includes('Показать задачи'), 'filter-dialog');
  await terminal('Key', '-Key', 'Text', '-Text', title); await terminal('Key', '-Key', 'Enter');
  await until(frame => side(frame).includes(`Фильтр: ${label}`), 'filter-applied');
};
let launched = false;
try {
  await terminal('Launch', '-SessionId', session, '-Directory', directory, '-ProofDirectory', proof); launched = true;
  await until(frame => side(frame).includes('Выполняются'), 'installed-confirmed-execution');
  await drive(proof, 'open');
  await terminal('Key', '-Key', 'Up');
  const first = await until(frame => side(frame).includes(`▶ №${own.id}`), 'own-execution-first');
  assert(side(first).indexOf(`№${own.id}`) < side(first).indexOf('Ожидают ответа'));
  await capture('installed-running-first.png');
  const lines = first.text.split('\n'), row = lines.findIndex(line => line.lastIndexOf(`№${own.id} ·`) > first.geometry.columns - 44);
  assert(row >= 0);
  const column = Array.from(lines[row].slice(0, lines[row].lastIndexOf(`№${own.id} ·`))).length + 2;
  await terminal('Mouse', '-RealPointer', '-Click', '-Column', String(column), '-Row', String(row), '-Columns', String(first.geometry.columns), '-Rows', String(first.geometry.rows));
  await until(frame => frame.text.includes('Подробности задачи') && frame.text.includes(`№${own.id} · Назначено`), 'mouse-details');
  await drive(proof, 'session');
  assert.equal((await drive(proof, 'snapshot', 'explicit-existing-session')).route.sessionID, session);
  await filter('Заблокировано');
  const expected = orderBlocked(projection.tasks.filter(task => task.status === 'blocked').sort((a, b) => b.id - a.id)).map(task => task.id);
  for (let i = 0; i < expected.length; i++) {
    await until(frame => side(frame).includes(`▶ №${expected[i]} ·`), `blocked-order-${i}`);
    if (i === 0 || expected[i] === 26) await capture(`installed-blocked-${expected[i]}.png`);
    if (i + 1 < expected.length) await terminal('Key', '-Key', 'Down');
  }
  const selected = expected.at(-1);
  await drive(proof, 'refresh');
  await until(frame => side(frame).includes(`▶ №${selected} ·`), 'poll-keeps-selected-id');
  await filter('Все на странице', 'Все'); await drive(proof, 'next');
  await until(frame => side(frame).includes('21–'), 'history-page');
  await capture('installed-history.png');
  await filter('Историческая проверка');
  await until(frame => side(frame).includes('Историческая проверка') && side(frame).includes('№4'), 'history-still-accessible');
  assert.deepEqual((await api(`/api/session/${session}/message?limit=1&order=desc&type=user`)).data.map(item => item.id), before);
  await writeFile(join(proof, 'result.json'), JSON.stringify({ rendererAssertionsPassed: true, visibleUiPassed: null,
    requiresVisualReview: true, actualInstalledRpc: true, installedVersion: release.version, fingerprint: release.fingerprint,
    session, observedBlockedOrder: expected, promptsSent: 0, screenshots: shots }, null, 2));
  console.log(JSON.stringify({ rendererAssertionsPassed: true, release, screenshots: shots, requiresVisualReview: true }));
} finally { if (launched) await terminal('Close'); }
