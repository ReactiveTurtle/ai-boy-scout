import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const proof = resolve(process.argv[2]), session = process.argv[3];
assert(session?.startsWith('ses_'));
await mkdir(proof);
const exec = promisify(execFile), state = join(proof, 'client.json');
const run = async (file, args) => (await exec(file, args, { timeout: 60000, windowsHide: true, encoding: 'utf8', maxBuffer: 2 * 1024 * 1024 })).stdout;
const api = async path => JSON.parse(await run('opencode', ['api', 'get', path]));
const terminal = (action, ...args) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', action, '-StatePath', state, ...args]);
const wait = async (test, name) => {
  for (let i = 0; i < 80; i++) {
    const frame = await drive(proof, 'snapshot', name);
    if (test(frame)) return frame;
    await setTimeout(300);
  }
  throw new Error(`Not observed: ${name}`);
};
const blocked = [], screenshots = [];
const sidebarText = frame => frame.text.split('\n').map(line => Array.from(line).slice(-44).join('')).join('\n');
const panelText = frame => frame.text.split('\n').map(line => line.includes('│') ? line.slice(line.indexOf('│') + 1) : '').join('\n');
const capture = async name => {
  for (let attempt = 0; attempt < 3; attempt++) {
    try { await terminal('Capture', '-Output', join(proof, name)); screenshots.push(name); return; }
    catch (error) {
      if (attempt < 2 && /Could not focus the owned TUI window|lost foreground before capture/.test(error.stderr || '')) { await setTimeout(300); continue; }
      blocked.push({ action: `capture ${name}`, reason: error.stderr || error.message }); return;
    }
  }
};
const before = (await api(`/api/session/${session}/message?limit=1&order=desc&type=user`)).data.map(item => item.id);
const catalog = (await api(`/api/plugin?location[directory]=${encodeURIComponent(process.cwd())}`)).data;
const plugin = catalog.find(item => item.id === 'boy-scout-wishes');
assert.equal(plugin?.state.status, 'active');
const release = JSON.parse(await readFile(join(plugin.source.path, 'release.json'), 'utf8'));
assert.equal(release.version, JSON.parse(await readFile('opencode/plugins/wishes/plugin.json', 'utf8')).version);
let launched = false;
try {
  await terminal('Launch', '-SessionId', session, '-Directory', process.cwd(), '-ProofDirectory', proof); launched = true;
  let ready = false;
  for (let i = 0; i < 120; i++) {
    ready = await readFile(join(proof, 'driver-ready.json'), 'utf8').then(() => true).catch(error => { if (error.code === 'ENOENT') return false; throw error; });
    if (ready) break;
    await setTimeout(500);
  }
  assert(ready, 'Owned TUI driver did not initialize within 60 seconds');
  await wait(frame => sidebarText(frame).includes('Выбрать задачу /wishes'), 'queue');
  await drive(proof, 'open');
  await capture('queue.png');
  await terminal('Key', '-Key', 'Down');
  await drive(proof, 'enter');
  const details = await wait(frame => panelText(frame).includes('Подробности задачи'), 'details');
  assert(!panelText(details).includes('Фильтр:'), 'Details must not contain a second queue');
  await capture('details.png');
  await drive(proof, 'open');
  await drive(proof, 'filter');
  await wait(frame => frame.text.includes('Показать задачи') && frame.text.includes('Ожидает ответа') && frame.text.includes('Отменено') && frame.text.includes('Историческая проверка'), 'filters');
  await capture('filters.png');
  await terminal('Key', '-Key', 'Escape');
  await drive(proof, 'open');
  await drive(proof, 'next');
  await wait(frame => sidebarText(frame).includes('21–'), 'historical-page');
  await capture('historical-page.png');
  await drive(proof, 'previous');
  await wait(frame => sidebarText(frame).includes('1–20'), 'first-page-restored');
  await drive(proof, 'filter');
  await wait(frame => frame.text.includes('Показать задачи'), 'filter-all-dialog');
  await terminal('Key', '-Key', 'Text', '-Text', 'Все на странице');
  await terminal('Key', '-Key', 'Enter');
  await wait(frame => sidebarText(frame).includes('Фильтр: Все'), 'all-page');
  await drive(proof, 'next');
  await wait(frame => sidebarText(frame).includes('Историческая проверка'), 'historical-records');
  await capture('historical-records.png');
  await drive(proof, 'previous');
  await wait(frame => sidebarText(frame).includes('1–20'), 'all-page-restored');
  const projection = JSON.parse(await run('pwsh', ['-NoProfile', '-File', join(release.repositoryRoot, 'scripts/wishes.ps1'), 'status', '-Json', '-Limit', '20']));
  const ownIndex = projection.tasks.findIndex(task => task.session === session);
  assert(ownIndex >= 0, 'Owned task must be on the initial bounded page');
  for (let i = 0; i < ownIndex; i++) await terminal('Key', '-Key', 'Down');
  const ownId = projection.tasks[ownIndex].id;
  const ownFrame = await wait(frame => sidebarText(frame).includes(`▶ №${ownId}`), 'owned-task-selected');
  const lines = ownFrame.text.split('\n'), row = lines.findIndex(line => line.lastIndexOf(`№${ownId} ·`) > ownFrame.geometry.columns - 44);
  assert(row >= 0, 'Selected row must be visible after keyboard scrolling');
  const column = Array.from(lines[row].slice(0, lines[row].lastIndexOf(`№${ownId} ·`))).length + 2;
  let clicked = false;
  try {
    await terminal('Mouse', '-RealPointer', '-Click', '-Column', String(column), '-Row', String(row), '-Columns', String(ownFrame.geometry.columns), '-Rows', String(ownFrame.geometry.rows));
    clicked = true;
  } catch (error) { blocked.push({ action: 'real mouse task click', reason: error.stderr || error.message }); }
  if (!clicked) await terminal('Key', '-Key', 'Enter');
  await wait(frame => panelText(frame).includes(`№${ownId} ·`) && panelText(frame).includes('Enter Открыть исходную сессию'), 'owned-task-details');
  await capture('owned-task-details.png');
  await drive(proof, 'session');
  assert.equal((await drive(proof, 'snapshot', 'existing-session-navigation')).route.sessionID, session);
  const otherIndex = projection.tasks.findIndex(task => task.session?.startsWith('ses_') && task.session !== session && ['active', 'waiting', 'blocked'].includes(task.status));
  assert(otherIndex >= 0, 'Use another already saved current native session; never create one here');
  const otherTask = projection.tasks[otherIndex];
  const otherBefore = (await api(`/api/session/${otherTask.session}/message?limit=1&order=desc&type=user`)).data.map(item => item.id);
  await drive(proof, 'open');
  for (let i = ownIndex; i < otherIndex; i++) await terminal('Key', '-Key', 'Down');
  for (let i = ownIndex; i > otherIndex; i--) await terminal('Key', '-Key', 'Up');
  await wait(frame => sidebarText(frame).includes(`▶ №${otherTask.id}`), 'other-existing-task-selected');
  await terminal('Key', '-Key', 'Enter');
  await wait(frame => panelText(frame).includes(`№${otherTask.id} ·`) && /Сессия (выполняется|сейчас не выполняется)/.test(panelText(frame)), 'other-existing-session-ready');
  await drive(proof, 'session');
  await wait(frame => frame.route.sessionID === otherTask.session, 'other-existing-session-opened');
  assert.deepEqual((await api(`/api/session/${otherTask.session}/message?limit=1&order=desc&type=user`)).data.map(item => item.id), otherBefore);
  await drive(proof, 'return');
  await wait(frame => frame.route.sessionID === session, 'returned-to-owned-session');
  assert.deepEqual((await api(`/api/session/${session}/message?limit=1&order=desc&type=user`)).data.map(item => item.id), before);
  await writeFile(join(proof, 'result.json'), JSON.stringify({ rendererAssertionsPassed: true, visibleUiPassed: !blocked.length, installedVersion: release.version,
    fingerprint: release.fingerprint, session, promptsSent: 0, screenshots, blocked }, null, 2));
  console.log(JSON.stringify({ rendererAssertionsPassed: true, screenshots, blocked }));
} finally { if (launched) await terminal('Close'); }
