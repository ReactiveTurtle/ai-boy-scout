// Read-only production queue + actual installed native TUI. No fixture injection,
// prompt, task mutation, reload or restart. Run only after an addressed installation.
import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join, dirname } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
import { waitForeground } from './wait-foreground.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const proof = resolve(process.argv[2]), session = process.argv[3], candidate = resolve(process.argv[4]);
await mkdir(dirname(proof), { recursive: true }); await mkdir(proof);
const exec = promisify(execFile), state = join(proof, 'client.json');
const run = async (file, args) => (await exec(file, args, { timeout: 60000, windowsHide: true, encoding: 'utf8', maxBuffer: 2 * 1024 * 1024 })).stdout;
const api = async path => JSON.parse(await run('opencode', ['api', 'get', path]));
const directory = process.cwd();
const plugin = (await api(`/api/plugin?location[directory]=${encodeURIComponent(directory)}`)).data.find(item => item.id === 'boy-scout-wishes');
assert.equal(plugin?.state.status, 'active');
const release = JSON.parse(await readFile(join(plugin.source.path, 'release.json'), 'utf8'));
assert.equal(release.version, '0.3.9');
assert.equal(release.fingerprint, JSON.parse(await readFile(join(candidate, 'release.json'), 'utf8')).fingerprint);
const tasks = []; let offset = 0;
do {
  const page = JSON.parse(await run('pwsh', ['-NoProfile', '-File', join(release.repositoryRoot, 'scripts/wishes.ps1'),
    'status', '-Json', '-Limit', '20', '-Offset', String(offset)]));
  tasks.push(...page.tasks); offset = page.nextOffset;
} while (offset != null);
const lastDone = tasks.filter(task => task.status === 'done').sort((a, b) => a.id - b.id)[0]?.id;
assert(Number.isInteger(lastDone), 'Need an existing completed queue tail; never mutate production tasks for testing');
const before = (await api(`/api/session/${session}/message?limit=1&order=desc&type=user`)).data.map(item => item.id);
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
  await setTimeout(400);
};
const screenshots = [], capture = async name => { await terminal('Capture', '-Output', join(proof, name)); screenshots.push(name); };
const reopen = async (before, name) => {
  const first = ids(before)[0];
  assert(Number.isInteger(first));
  const row = frame => side(frame).split('\n').findIndex(line => line.includes(`№${first} ·`));
  await drive(proof, 'sidebar');
  await until(frame => !side(frame).includes('Очередь задач'), `${name}-closed`);
  await capture(`${name}-closed.png`);
  await drive(proof, 'open');
  const after = await until(frame => side(frame).includes('Очередь задач') && ids(frame).length, `${name}-reopened`);
  assert.equal(ids(after)[0], first, 'Existing native list restores the old reader anchor, not selection');
  assert.equal(row(after), row(before), 'Existing native list restores the anchor offset');
  await capture(`${name}-reopened.png`);
};
let launched = false;
try {
  await terminal('Launch', '-SessionId', session, '-Directory', directory, '-ProofDirectory', proof); launched = true;
  const start = await until(frame => /Прочитано (\d+) \/ \1/.test(side(frame)), 'installed-loaded');
  await waitForeground(terminal, proof);
  await drive(proof, 'open');
  const selected = Number(side(await drive(proof, 'snapshot', 'initial-selection')).match(/▶ №(\d+)/)?.[1]);
  assert(Number.isInteger(selected));
  await wheel(start, -12);
  const middle = await until(frame => ids(frame).length && !ids(frame).includes(selected), 'installed-wheel-away');
  const middleIds = ids(middle);
  await capture('installed-middle-before.png');
  await drive(proof, 'refresh'); await setTimeout(5000);
  assert.deepEqual(ids(await drive(proof, 'snapshot', 'installed-refreshed')), middleIds);
  await setTimeout(16000);
  assert.deepEqual(ids(await drive(proof, 'snapshot', 'installed-auto-poll')), middleIds);
  await capture('installed-middle-after.png');
  await reopen(await drive(proof, 'snapshot', 'installed-middle-before-close'), 'installed-middle');
  for (let attempt = 0; attempt < 12; attempt++) {
    const frame = await drive(proof, 'snapshot', `installed-tail-wheel-${attempt}`);
    if (ids(frame).includes(lastDone) && !ids(frame).includes(selected)) break;
    await wheel(frame, -120);
  }
  const tail = await until(frame => ids(frame).includes(lastDone) && !ids(frame).includes(selected), 'installed-tail');
  const tailIds = ids(tail);
  await drive(proof, 'refresh'); await setTimeout(5000);
  assert.deepEqual(ids(await drive(proof, 'snapshot', 'installed-tail-refresh')), tailIds);
  await capture('installed-tail.png');
  await reopen(await drive(proof, 'snapshot', 'installed-tail-before-close'), 'installed-tail');
  await terminal('Key', '-Key', 'Down');
  await until(frame => /▶ №\d+/.test(side(frame)), 'installed-real-key-reveals-selection');
  for (let i = 0; i < 70; i++) await drive(proof, 'up');
  await until(frame => /▶ №\d+/.test(side(frame)), 'installed-intentional-start');
  await capture('installed-start.png');
  assert.deepEqual((await api(`/api/session/${session}/message?limit=1&order=desc&type=user`)).data.map(item => item.id), before);
  await writeFile(join(proof, 'result.json'), JSON.stringify({ rendererAssertionsPassed: true, actualInstalledRpc: true,
    release, session, promptsSent: 0, screenshots, requiresVisualReview: true }, null, 2));
  console.log('Installed native scroll assertions PASS; screenshots require visual review.');
} finally { if (launched) await terminal('Close'); }
