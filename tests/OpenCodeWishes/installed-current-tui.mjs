import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const source = process.cwd(), proof = resolve(process.argv[2]), session = process.argv[3];
assert(session?.startsWith('ses_'), 'Pass the existing owned session; this runner never creates sessions');
await mkdir(proof);
const state = join(proof, 'client.json'), exec = promisify(execFile);
const run = async (file, args) => (await exec(file, args, { cwd: source, windowsHide: true, encoding: 'utf8', timeout: 60000, maxBuffer: 2 * 1024 * 1024 })).stdout;
const api = async path => JSON.parse(await run('opencode', ['api', 'get', path]));
const terminal = (action, ...args) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', action, '-StatePath', state, ...args]);
const capture = async name => {
  for (let attempt = 0; attempt < 3; attempt++) {
    try { await terminal('Capture', '-Output', join(proof, name)); return; }
    catch (error) {
      // These failures happen before capture; retain all foreground/identity guards.
      if (attempt === 2 || !/Could not focus the owned TUI window|lost foreground before capture/.test(error.stderr ?? '')) throw error;
      await setTimeout(300);
    }
  }
};
const wait = async (predicate, name) => {
  const end = Date.now() + 45000;
  while (Date.now() < end) { const frame = await drive(proof, 'snapshot', name); if (predicate(frame)) return frame; await setTimeout(300); }
  throw new Error(`Installed TUI condition not observed: ${name}`);
};
const catalog = (await api(`/api/plugin?location[directory]=${encodeURIComponent(source)}`)).data;
const plugin = catalog.find(item => item.id === 'boy-scout-wishes');
assert.equal(plugin?.state.status, 'active');
const release = JSON.parse(await readFile(join(plugin.source.path, 'release.json'), 'utf8'));
const expected = JSON.parse(await readFile('opencode/plugins/wishes/plugin.json', 'utf8'));
assert.equal(release.version, expected.version);
const before = (await api(`/api/session/${session}/message?limit=1&order=desc&type=user`)).data.map(item => item.id);
let launched = false;
try {
  await terminal('Launch', '-SessionId', session, '-Directory', source, '-ProofDirectory', proof); launched = true;
  await wait(frame => frame.commands.some(item => item.id === 'boy-scout-wishes.open'), 'installed-menu');
  await drive(proof, 'open', 'installed-opened');
  await wait(frame => frame.text.includes('Обработчик работает') && frame.text.includes('Задачи') && frame.text.includes('Подробности'), 'installed-queue');
  await capture('installed-queue.png');
  await drive(proof, 'open', 'focus-before-filter'); await drive(proof, 'filter', 'installed-filter');
  await wait(frame => frame.text.includes('Заблокированы') && frame.text.includes('Отложены') && frame.text.includes('Отменены'), 'installed-new-status-filters');
  await capture('installed-filters.png');
  await terminal('Key', '-Key', 'Escape');
  await drive(proof, 'open', 'focus-before-close'); await drive(proof, 'close', 'installed-sidebar');
  await wait(frame => frame.text.includes('Очередь задач') && frame.text.includes('Открыть очередь /wishes'), 'installed-sidebar-ready');
  await capture('installed-sidebar.png');
  assert.deepEqual((await api(`/api/session/${session}/message?limit=1&order=desc&type=user`)).data.map(item => item.id), before);
  await writeFile(join(proof, 'result.json'), JSON.stringify({ passed: true, actualInstalledTui: true, version: release.version, fingerprint: release.fingerprint,
    actualMaximizedWindow: true, injectedFixture: false, newStatusFilters: true, existingSession: session, promptsSent: 0,
    blockedRows: 'Verified separately on own real FIFO fixture, not fabricated in the production registry',
    screenshots: ['installed-queue.png', 'installed-filters.png', 'installed-sidebar.png'] }, null, 2));
  console.log(`PASS installed current TUI ${release.version}: ${proof}`);
} finally { if (launched) await terminal('Close'); }
