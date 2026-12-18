import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const source = process.cwd(), proof = resolve(process.argv[2]), packagePath = resolve(process.argv[3] ?? 'opencode/plugins/wishes');
await mkdir(proof);
const repo = join(proof, 'repo'), state = join(proof, 'client.json');
await mkdir(repo);
const exec = promisify(execFile);
const run = async (file, args, cwd = source) => (await exec(file, args, { cwd, windowsHide: true, timeout: 60000, encoding: 'utf8', maxBuffer: 2 * 1024 * 1024 })).stdout;
await run('git', ['init', '-q', '-b', 'main'], repo);
await writeFile(join(repo, '.gitignore'), '/.agent-work/\n/artifacts/\n');
await run('git', ['add', '.gitignore'], repo);
await run('git', ['-c', 'user.name=UI fixture', '-c', 'user.email=fixture@example.invalid', 'commit', '-qm', 'owned UI fixture root'], repo);
const api = async (method, path, body) => JSON.parse(await run('opencode', ['api', method, path, ...(body ? ['--data', JSON.stringify(body)] : [])]));
// Dedicated empty native fixture session; never prompt, claim or add production wishes.
const created = (await api('post', '/api/session', { title: 'Wish21 read-only TUI projection fixture', agent: 'build', location: { directory: repo } })).data;
assert(created?.id);
await writeFile(join(proof, 'native-session.json'), JSON.stringify({ id: created.id, location: created.location }));
const tasks = Array.from({ length: 28 }, (_, i) => {
  const id = 28 - i, status = id === 28 ? 'new' : id >= 21 ? 'active' : id >= 14 ? 'waiting' : id >= 11 ? 'blocked' : id === 10 ? 'deferred' : id === 9 ? 'cancelled' : id >= 5 ? 'done' : 'review';
  return { id, title: `Fixture ${id}: ${status}`, status, session: created.id, agent: 'fixture',
    resumeDelivery: id === 27 ? { state: 'Unknown', id: 'msg_own_fixture_original' } : null,
    stateReason: status === 'deferred' ? 'Отложено по решению человека' : status === 'cancelled' ? 'Отменено; история сохранена' : '',
    block: status === 'blocked' ? { kind: 'wish-dependency', dependsOn: [5, 6], reason: `Причина ${id}: ждём интеграцию`, observation: { state: 'Blocked', nextAction: 'Дождитесь интеграции №5 и №6', checkedAt: '2026-12-18T09:00:00Z' } } : null };
});
const projection = { status: { observedAt: '2026-12-18T09:00:00Z', processor: { state: 'Unknown', issues: [], error: 'Fixture: состояние обработчика не подтверждено' }, supervision: {}, tasks },
  details: Object.fromEntries(tasks.map(task => [task.id, { sessionID: created.id, state: task.id % 2 ? 'idle' : 'running', observedAt: '2026-12-18T09:00:00Z', permissions: [], forms: [], lastMessage: `Сохранённое сообщение ${task.id}` }])) };
await writeFile(join(proof, 'projection.json'), JSON.stringify(projection));
await writeFile(join(proof, 'fixture.json'), JSON.stringify({ mode: 'projection', repositoryRoot: repo, packagePath }));
await writeFile(join(proof, 'control.json'), JSON.stringify({ detailDelay: 4000 }));
const terminal = (action, ...args) => run('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', action, '-StatePath', state, ...args]);
const side = frame => frame.text.split('\n').map(line => Array.from(line).slice(-44).join('')).join('\n');
const panel = frame => frame.text.split('\n').map(line => line.includes('│') ? line.slice(line.indexOf('│') + 1) : '').join('\n');
const until = async (check, name) => {
  for (let i = 0; i < 80; i++) { const frame = await drive(proof, 'snapshot', name); if (check(frame)) return frame; await setTimeout(200); }
  throw new Error(`Not observed: ${name}`);
};
const blocked = [], screenshots = [];
const capture = async name => {
  for (let attempt = 0; attempt < 3; attempt++) {
    try { await terminal('Capture', '-Output', join(proof, name)); screenshots.push(name); return; }
    catch (error) {
      if (attempt < 2 && /Could not focus the owned TUI window|lost foreground before capture/.test(error.stderr || '')) { await setTimeout(300); continue; }
      blocked.push({ action: name, reason: error.stderr || error.message }); return;
    }
  }
};
const filter = async (title, label = title) => {
  await drive(proof, 'open'); await drive(proof, 'filter');
  await until(frame => frame.text.includes('Показать задачи'), `dialog-${label}`);
  await terminal('Key', '-Key', 'Text', '-Text', title);
  await terminal('Key', '-Key', 'Enter');
  await until(frame => side(frame).includes(`Фильтр: ${label}`), `filter-${label}`);
};
let launched = false;
try {
  await terminal('Launch', '-SessionId', created.id, '-Directory', repo, '-ProofDirectory', proof); launched = true;
  await until(frame => side(frame).includes('№28') && side(frame).includes('Активность сессии не проверена'), 'queue-before-delayed-preview');
  await until(frame => side(frame).includes('Доставка продолжения: Unknown'), 'unconfirmed-delivery-visible-separately');
  await drive(proof, 'open');
  // Real key events, including rows beyond the old compact 3+2 limit.
  for (let i = 0; i < 7; i++) await terminal('Key', '-Key', 'Down');
  await until(frame => side(frame).includes('▶ №21'), 'keyboard-beyond-old-limit');
  await terminal('Key', '-Key', 'Enter');
  await until(frame => panel(frame).includes('№21 · Назначено'), 'selected-only-details');
  await until(frame => panel(frame).includes('Сессия сейчас не выполняется'), 'native-idle-distinct-from-assignment');
  await capture('assigned-details.png');
  await filter('Ожидает ответа');
  for (let i = 0; i < 6; i++) await terminal('Key', '-Key', 'Down');
  const waitingFrame = await until(frame => side(frame).includes('▶ №14'), 'waiting-beyond-old-limit');
  assert(waitingFrame.styles.flatMap(line => line.spans).some(span => span.text.includes('№14') && JSON.stringify(span.fg) === JSON.stringify(waitingFrame.theme.warning)));
  await writeFile(join(proof, 'control.json'), JSON.stringify({ statusDelay: 4000 }));
  await drive(proof, 'refresh');
  await terminal('Key', '-Key', 'Up');
  await until(frame => side(frame).includes('▶ №15') && side(frame).includes('Проверено'), 'navigation-during-delayed-refresh');
  await writeFile(join(proof, 'control.json'), '{}');
  await filter('Заблокировано');
  const red = await until(frame => side(frame).includes('Причина 13'), 'blocked-red');
  const spans = red.styles.flatMap(line => line.spans);
  assert(spans.some(span => span.text.includes('№13') && JSON.stringify(span.fg) === JSON.stringify(red.theme.error)), 'Blocked label must use semantic error');
  assert(spans.some(span => span.text.includes('Причина 13') && JSON.stringify(span.fg) === JSON.stringify(red.theme.error)), 'Blocked reason must use semantic error');
  await capture('blocked-sidebar.png');
  await terminal('Key', '-Key', 'Enter');
  await until(frame => panel(frame).includes('Ожидает №5, №6') && panel(frame).includes('Дождитесь интеграции'), 'dependency-details');
  await capture('dependency-details.png');
  await drive(proof, 'open');
  await writeFile(join(proof, 'control.json'), JSON.stringify({ failStatus: true }));
  await drive(proof, 'refresh');
  await until(frame => side(frame).includes('Ошибка чтения') && side(frame).includes('Причина 13'), 'last-good-with-error');
  await capture('last-good-error.png');
  await writeFile(join(proof, 'control.json'), '{}');
  await drive(proof, 'refresh');
  await until(frame => !side(frame).includes('Ошибка чтения') && side(frame).includes('Причина 13'), 'read-recovered');
  await filter('Назначено');
  await writeFile(join(proof, 'control.json'), JSON.stringify({ failDetail: true }));
  await drive(proof, 'refresh');
  await until(frame => side(frame).includes('Сессия: Unknown') && side(frame).includes('Последнее подтверждение'), 'native-error-keeps-last-good');
  await writeFile(join(proof, 'control.json'), '{}');
  await drive(proof, 'refresh');
  await until(frame => !side(frame).includes('Сессия: Unknown') && side(frame).includes('Сессия:'), 'native-read-recovered');
  for (const title of ['Отложено', 'Отменено']) {
    await filter(title); await terminal('Key', '-Key', 'Enter');
    const frame = await until(frame => panel(frame).includes(title === 'Отложено' ? 'Отложено по решению' : 'Отменено; история'), `details-${title}`);
    assert(frame.styles.flatMap(line => line.spans).some(span => span.text.includes(`№${title === 'Отложено' ? 10 : 9}`) && JSON.stringify(span.fg) === JSON.stringify(frame.theme.muted)));
  }
  await filter('Все на странице', 'Все');
  await drive(proof, 'next');
  await until(frame => side(frame).includes('21–28'), 'historical-page');
  await filter('Историческая проверка');
  await until(frame => side(frame).includes('№4') && side(frame).includes('№1'), 'all-historical-rows');
  await capture('historical-rows.png');
  await terminal('Key', '-Key', 'Enter');
  await until(frame => panel(frame).includes('Историческая запись'), 'historical-details');
  await drive(proof, 'session');
  assert.equal((await drive(proof, 'snapshot', 'existing-session-navigation')).route.sessionID, created.id);
  await drive(proof, 'open');
  await drive(proof, 'sidebar');
  await until(frame => !side(frame).includes('Очередь задач'), 'sidebar-hidden');
  await drive(proof, 'open');
  await until(frame => side(frame).includes('Очередь задач'), 'wishes-restores-sidebar');
  assert.deepEqual((await api('get', `/api/session/${created.id}/message?limit=1&order=desc`)).data, []);
  await writeFile(join(proof, 'result.json'), JSON.stringify({ rendererAssertionsPassed: true, actualInstalledRpc: false, controlledProjection: true, productionQueueTouched: false,
    packagePath, nativeFixtureSession: created.id, promptsSent: 0, visibleUiPassed: !blocked.length, screenshots, blocked }, null, 2));
  console.log(JSON.stringify({ rendererAssertionsPassed: true, screenshots, blocked }));
} finally { if (launched) await terminal('Close'); }
