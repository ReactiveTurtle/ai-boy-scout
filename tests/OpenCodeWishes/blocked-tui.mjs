import assert from 'node:assert/strict';
import { execFile, spawn } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile, copyFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { randomUUID } from 'node:crypto';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const source = process.cwd(), exec = promisify(execFile);
const proof = resolve(process.argv[2] ?? `artifacts/wishes-blocked-tui-${randomUUID()}`);
await mkdir(proof); // A previous/uncertain fixture is reconciled, never recreated.
const repo = join(proof, 'repo'), scripts = join(repo, 'scripts'), state = join(proof, 'client.json');
await mkdir(scripts, { recursive: true });
for (const name of ['wishes.ps1', 'workspace-lock.ps1', 'wish-lock-lifecycle.ps1', 'wish-pool.ps1', 'wish-pool-status.ps1', 'wish-pool-task.ps1', 'invoke-verify.ps1'])
  await copyFile(join(source, 'scripts', name), join(scripts, name));
const run = async (file, args, cwd = repo) => (await exec(file, args, { cwd, windowsHide: true, encoding: 'utf8', timeout: 30000, maxBuffer: 2 * 1024 * 1024 })).stdout.trim();
const git = (...args) => run('git', args);
await git('init', '-q', '-b', 'main');
await git('config', 'user.name', 'fixture'); await git('config', 'user.email', 'fixture@example.invalid');
await writeFile(join(repo, '.gitignore'), '/.agent-work/\n/artifacts/\n');
await git('add', '.'); await git('commit', '-qm', 'own queue UI fixture');
const cli = async (...args) => run('pwsh', ['-NoProfile', '-File', join(scripts, 'wishes.ps1'), ...args]);
const row = async id => JSON.parse(await cli('list', '-Id', String(id), '-Json'))[0];
const api = async (method, path, body) => JSON.parse(await run('opencode', ['api', method, path, ...(body ? ['--data', JSON.stringify(body)] : [])]));
const terminal = async (action, ...args) => run('pwsh', ['-NoProfile', '-File', join(source, 'tests/OpenCodeWishes/terminal.ps1'), '-Action', action, '-StatePath', state, ...args], source);
const until = async (check, message) => {
  const end = Date.now() + 45000;
  while (Date.now() < end) { const result = await check(); if (result) return result; await setTimeout(300); }
  throw new Error(message);
};
const childEnv = { ...process.env };
for (const key of ['BOY_SCOUT_VERIFY_SESSION', 'BOY_SCOUT_UPDATE_SESSION', 'BOY_SCOUT_PLUGIN_UPDATE_SESSION', 'BOY_SCOUT_LOCK_PARENT']) delete childEnv[key];
const children = [];
const child = (name, session, command) => {
  const process = spawn('pwsh', ['-NoProfile', '-File', join(scripts, 'invoke-verify.ps1'), '-SessionId', session, '-Command', command], { cwd: repo, env: childEnv, windowsHide: true });
  const record = { name, process, out: '', error: '', done: null };
  process.stdout.on('data', data => { record.out += data; }); process.stderr.on('data', data => { record.error += data; });
  record.done = new Promise((resolve, reject) => { process.once('error', reject); process.once('exit', code => resolve(code)); });
  children.push(record); return record;
};
let launched = false;
const release = join(proof, 'holder.release');
try {
  for (const title of ['Ожидание интеграции', 'Предшествующая задача', 'Ожидание сборки']) await cli('add', '-Title', title);
  const ticket = `pool-${randomUUID().replaceAll('-', '')}`;
  await cli('claim', '-Id', '1', '-Session', ticket, '-Agent', 'pool-1');
  const assigned = await row(1);
  const created = (await api('post', '/api/session', { agent: 'build', title: `Readonly wish13 UI fixture ${randomUUID()}`, model: { providerID: 'openai', id: 'gpt-6.1-sol' }, location: { directory: assigned.Worktree } })).data;
  assert(created?.id && created.location.directory === assigned.Worktree);
  await writeFile(join(proof, 'native-session.json'), JSON.stringify({ id: created.id, location: created.location, model: created.model }, null, 2));
  await cli('bind', '-Id', '1', '-Session', created.id, '-Reservation', ticket);
  await cli('block', '-Id', '1', '-Session', created.id, '-Reason', 'Ожидается интеграция предшествующей задачи №2', '-DependsOn', '2');
  await cli('claim', '-Id', '3', '-Session', 'ses_ownresourcefixture', '-Agent', 'pool-2');
  const ready = join(proof, 'holder.ready');
  child('holder', 'own_fixture_holder', `[IO.File]::WriteAllText('${ready}','ready'); $deadline=[DateTime]::UtcNow.AddMinutes(10); while (![IO.File]::Exists('${release}')) { if ([DateTime]::UtcNow -gt $deadline) { throw 'Own fixture timeout' }; Start-Sleep -Milliseconds 100 }`);
  await until(() => readFile(ready, 'utf8').catch(() => null), 'Own resource holder not ready');
  const waiter = child('waiter', 'ses_ownresourcefixture', `[IO.File]::AppendAllText('${join(proof, 'command.ran')}','once')`);
  await until(async () => (await row(3)).Status === 'blocked', 'Own waiter did not enter blocked');
  const original = await row(3);
  await writeFile(join(proof, 'fixture.json'), JSON.stringify({ repositoryRoot: repo, session: created.id, directory: assigned.Worktree }, null, 2));
  const before = (await api('get', `/api/session/${created.id}/message?limit=1&order=desc`)).data;
  await terminal('Launch', '-SessionId', created.id, '-Directory', assigned.Worktree, '-ProofDirectory', proof); launched = true;
  await until(async () => (await drive(proof, 'snapshot', 'loading')).commands.some(item => item.id === 'boy-scout-wishes.open'), 'Own production renderer did not register');
  await drive(proof, 'open', 'opened');
  const frame = await until(async () => {
    const frame = await drive(proof, 'snapshot', 'fifo-frame');
    return frame.text.includes('Очередь сборок: 1 из 1') && frame.text.includes('Владелец: own_fixture_holder') && frame.text.includes('Исходная заявка:') && frame;
  }, 'FIFO position/confirmed owner/original request not rendered');
  assert(frame.text.includes('Заблокировано: 2')); assert(frame.text.includes('не запускать команду повторно'));
  await until(async () => { const frame = await drive(proof, 'snapshot', 'independent-preview-error'); return frame.text.includes('Сессия: Не удалось') && frame.text.includes('Очередь сборок: 1 из 1') && frame; }, 'Failed preview hid ready block details');
  await terminal('Capture', '-Output', join(proof, 'fifo.png'));
  await writeFile(join(proof, 'control.json'), JSON.stringify({ failStatus: true }));
  await drive(proof, 'open', 'focus-before-failed-read');
  await drive(proof, 'refresh', 'failed-read');
  await until(async () => { const frame = await drive(proof, 'snapshot', 'last-good-error-frame'); return frame.text.includes('Own controlled queue read failure') && frame.text.includes('Очередь сборок: 1 из 1') && frame; }, 'Read failure lost last-good FIFO');
  await terminal('Capture', '-Output', join(proof, 'last-good-error.png'));
  await writeFile(join(proof, 'control.json'), JSON.stringify({ failStatus: false }));
  await drive(proof, 'open', 'focus-before-read-retry');
  await drive(proof, 'refresh', 'recovered-read');
  await until(async () => !(await drive(proof, 'snapshot', 'recovered-frame')).text.includes('Own controlled queue read failure'), 'Local read retry did not recover');
  await drive(proof, 'open', 'focus-before-dependency-selection');
  await drive(proof, 'down', 'selected-prerequisite');
  await until(async () => (await drive(proof, 'snapshot', 'prerequisite-selected')).text.includes('▶ №2'), 'First selection command did not own panel focus');
  await drive(proof, 'down', 'selected-dependency');
  await until(async () => { const frame = await drive(proof, 'snapshot', 'dependency-frame'); return frame.text.includes('▶ №1') && frame.text.includes('Ожидает №2') && frame; }, 'Dependency details not rendered');
  await terminal('Capture', '-Output', join(proof, 'dependency.png'));
  await drive(proof, 'open', 'focus-before-session-navigation');
  await drive(proof, 'enter', 'open-original-session');
  assert.deepEqual((await api('get', `/api/session/${created.id}/message?limit=1&order=desc`)).data, before, 'UI sent a prompt');
  assert.equal((await row(3)).Block.id, original.Block.id, 'UI recreated FIFO request');
  await drive(proof, 'open', 'focus-before-sidebar');
  await drive(proof, 'close', 'closed-panel');
  await until(async () => { const frame = await drive(proof, 'snapshot', 'sidebar-frame'); return frame.text.includes('Очередь сборок: 1 из 1') && frame.text.includes('Ожидает №2') && frame; }, 'Blocked sidebar not discoverable');
  await terminal('Capture', '-Output', join(proof, 'sidebar.png'));
  // Kill only our still-waiting inert wrapper; unknown must not look ready.
  waiter.process.kill(); await waiter.done;
  await drive(proof, 'open', 'unknown-panel'); await drive(proof, 'up', 'unknown-prerequisite'); await drive(proof, 'up', 'unknown-resource');
  await drive(proof, 'refresh', 'unknown-refresh');
  await until(async () => { const frame = await drive(proof, 'snapshot', 'unknown-frame'); return frame.text.includes('Состояние блокировки не подтверждено') && frame.text.includes('не считать заявку разблокированной') && frame; }, 'Dead original lease looked unblocked');
  await terminal('Capture', '-Output', join(proof, 'unknown.png'));
  await cli('defer', '-Id', '3', '-Session', 'ses_ownresourcefixture', '-Reason', 'Отложено человеком; исходная команда не повторяется');
  await drive(proof, 'open', 'focus-before-defer-read');
  await drive(proof, 'refresh', 'defer-refresh');
  await until(async () => { await drive(proof, 'refresh', 'defer-poll'); const frame = await drive(proof, 'snapshot', 'deferred-frame'); return frame.text.includes('Отложено человеком; исходная команда не повторяется') && frame; }, 'Deferred reason not discoverable');
  await terminal('Capture', '-Output', join(proof, 'deferred.png'));
  await cli('cancel', '-Id', '3', '-Session', 'ses_ownresourcefixture', '-Reason', 'Отменено человеком; рабочая копия и история сохранены');
  await drive(proof, 'open', 'focus-before-cancel-read');
  await drive(proof, 'refresh', 'cancel-refresh');
  await drive(proof, 'filter', 'cancel-filter');
  for (let index = 0; index < 5; index++) await terminal('Key', '-Key', 'Down');
  await terminal('Key', '-Key', 'Enter');
  await until(async () => { await drive(proof, 'refresh', 'cancel-poll'); const frame = await drive(proof, 'snapshot', 'cancelled-frame'); return frame.text.includes('Фильтр: Отменено') && frame.text.includes('Отменено человеком; рабочая копия и история сохранены') && frame; }, 'Cancelled filter/reason unavailable');
  await terminal('Capture', '-Output', join(proof, 'cancelled.png'));
  assert.equal((await row(3)).Block.id, original.Block.id); assert.equal((await row(3)).Status, 'cancelled');
  await writeFile(join(proof, 'result.json'), JSON.stringify({ passed: true, productionRenderer: true, ownCliAndRealFifo: true, actualMaximizedNativeTui: true,
    independentPreviewFailure: true, lastGoodOnReadFailure: true, localReadRetry: true, crashedWaiterUnknown: true, deferCancelReasons: true,
    installedRpc: false, productionQueueTouched: false, nativeFixtureSession: created.id, promptsSent: 0, screenshots: ['fifo.png', 'last-good-error.png', 'dependency.png', 'sidebar.png', 'unknown.png', 'deferred.png', 'cancelled.png'] }, null, 2));
  console.log(`PASS own actual maximized blocked TUI: ${proof}`);
} finally {
  if (launched) await terminal('Close').catch(error => writeFile(join(proof, 'close-error.txt'), error.message));
  await writeFile(release, 'release');
  for (const record of children) {
    const timer = new AbortController();
    try {
      await Promise.race([record.done, setTimeout(30000, null, { signal: timer.signal, ref: false }).then(async () => {
        if (record.process.exitCode === null && !record.process.signalCode && !record.process.killed) { record.process.kill(); await record.done; }
      })]);
    } finally { timer.abort(); }
    await writeFile(join(proof, `${record.name}.out.txt`), record.out); await writeFile(join(proof, `${record.name}.err.txt`), record.error);
  }
}
