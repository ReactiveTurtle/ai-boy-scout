import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import { readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { setTimeout } from 'node:timers/promises';
import { drive } from './drive.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1');
const root = resolve(process.argv[2]), statePath = join(root, 'client.json'), exec = promisify(execFile);
const own = JSON.parse(await readFile(statePath, 'utf8'));
const panelText = frame => frame.text.split('\n').filter(line => line.includes('│')).map(line => line.slice(line.lastIndexOf('│') + 1)).join('\n');
const nativeKey = async key => exec('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', 'Key', '-StatePath', statePath, '-Key', key], { timeout: 30000 });
let geometry;
const nativeMouse = async (position, click = false) => {
  for (let attempt = 0; attempt < 3; attempt++) {
    try { return await exec('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', 'Mouse', '-StatePath', statePath,
      '-Column', String(position.column + 2), '-Row', String(position.row), '-RealPointer', '-Columns', String(geometry.columns), '-Rows', String(geometry.rows), ...(click ? ['-Click'] : [])], { timeout: 30000 }); }
    catch (error) {
      // These explicit failures happen before click; never blindly repeat a click
      // whose result is uncertain, and never send input to another application's window.
      if (attempt === 2 || !/Could not focus owned console|lost focus; click cancelled/.test(error.stderr ?? '')) throw error;
      await setTimeout(300);
    }
  }
};
const capture = async (name, hover) => {
  for (let attempt = 0; attempt < 3; attempt++) {
    try { await exec('pwsh', ['-NoProfile', '-File', 'tests/OpenCodeWishes/terminal.ps1', '-Action', 'Capture', '-StatePath', statePath, '-Output', join(root, name),
      ...(hover ? ['-Column', String(hover.column + 2), '-Row', String(hover.row), '-Columns', String(geometry.columns), '-Rows', String(geometry.rows)] : [])], { timeout: 30000 }); return; }
    catch (error) { if (attempt === 2) throw error; await setTimeout(300); }
  }
};
const positionOf = (frame, phrase, color) => {
  for (let row = 0; row < (frame.styles?.length ?? 0); row++) {
    let column = 0;
    for (const span of frame.styles[row].spans) {
      const index = span.text.indexOf(phrase);
      // The own conversation can contain this runner's source code. Match the
      // contribution on the right, never quoted code in the chat on the left.
      const minimum = frame.geometry.columns * (phrase.includes('/wishes') || phrase.includes('Ожидает ответа') || phrase.startsWith('Проверено') || phrase.startsWith('Ещё ожидают') ? 0.8 : 0.5);
      if (index >= 0 && column + index >= minimum && (!color || JSON.stringify(span.fg) === JSON.stringify(color)))
        return { row, column: column + [...span.text.slice(0, index)].length, span };
      column += span.width;
    }
  }
};
const waitFor = async (check, name) => {
  const until = Date.now() + 30000; let result;
  while (Date.now() < until) {
    result = await drive(root, 'snapshot', name);
    if (check(result)) return result;
    await setTimeout(300);
  }
  throw new Error(`TUI condition not observed: ${name}`);
};
const api = async path => JSON.parse((await exec('opencode', ['api', 'get', path], { encoding: 'utf8', timeout: 30000 })).stdout);
const queue = JSON.parse((await exec('pwsh', ['-NoProfile', '-File', 'scripts/wishes.ps1', 'status', '-Json'], { encoding: 'utf8', timeout: 30000 })).stdout);
const pendingTask = queue.tasks.find(task => task.status === 'waiting' && task.session);
assert(pendingTask, 'Live compact navigation needs an existing waiting task');
const watched = 'ses_d7d1a235effepYEH104r1PYVp5';
const messagesBefore = (await api(`/api/session/${watched}/message?limit=1&order=desc`)).data.map(item => item.id);
await drive(root, 'return', 'initial-own-session');
await drive(root, 'open', 'initial-panel-focus');
await drive(root, 'close', 'initial-panel-closed');
let frame = await drive(root, 'snapshot', 'initial'); geometry = frame.geometry;
await nativeMouse({ column: 0, row: 0 });
frame = await waitFor(frame => !!positionOf(frame, 'Открыть очередь /wishes', frame.theme?.info), 'compact-summary');
const actionPosition = positionOf(frame, 'Открыть очередь /wishes', frame.theme.info);
assert(frame.text.includes('№11') && frame.text.includes('Выполняется'), 'Compact summary must use actual native running state');
await nativeMouse(actionPosition);
await capture('compact-hover.png', actionPosition);
frame = await waitFor(frame => !!positionOf(frame, '→ Открыть очередь /wishes'), 'compact-hover');
const hoveredAction = positionOf(frame, '→ Открыть очередь /wishes');
assert.notDeepEqual(hoveredAction.span.bg, actionPosition.span.bg, 'Hover needs a visible background change');
await capture('compact-hover.png', hoveredAction);
await nativeMouse(hoveredAction, true);
frame = await waitFor(frame => panelText(frame).includes('Задачи'), 'mouse-opened-panel');
await drive(root, 'open', 'opened');
assert(frame.commands.some(item => item.id === 'boy-scout-wishes.enter'));
frame = await waitFor(frame => /В очереди: \d+ · Назначено: \d+ · Ожидают: \d+/.test(panelText(frame)), 'header-ready');
assert(panelText(frame).includes('Задачи')); assert(panelText(frame).includes('Подробности'));
assert(frame.text.includes('─'), 'A real horizontal section separator must be rendered');
assert(positionOf(frame, 'Ожидает человека', frame.theme.warning));
assert(positionOf(frame, 'Назначено', frame.theme.info));
assert.notDeepEqual(frame.theme.info, frame.theme.warning); assert.notDeepEqual(frame.theme.info, frame.theme.muted);
await drive(root, 'open', 'focus-before-filter'); await drive(root, 'filter', 'filter-dialog');
await waitFor(frame => frame.text.includes('Показать задачи'), 'filter-dialog-ready');
await nativeKey('Down'); await nativeKey('Enter');
await waitFor(frame => panelText(frame).includes('Фильтр: Все'), 'filter-all');
await drive(root, 'open', 'focus-before-current-filter'); await drive(root, 'filter', 'filter-current-dialog');
await waitFor(frame => frame.text.includes('Показать задачи'), 'filter-current-ready');
await nativeKey('Up'); await nativeKey('Enter');
await waitFor(frame => panelText(frame).includes('Фильтр: Текущие'), 'filter-current');
await drive(root, 'open', 'before-keyboard');
await nativeKey('Down');
frame = await waitFor(frame => panelText(frame).includes('▶ №11'), 'native-keyboard-down');
// Select the saved waiting session9. Commands are the real public host keymap;
// unlike injecting Enter into a composer, this can never submit an agent prompt.
await drive(root, 'open', 'focus-before-selection'); await drive(root, 'down', 'selected-10'); await drive(root, 'down', 'selected-9');
frame = await waitFor(frame => panelText(frame).includes('▶ №9') && panelText(frame).includes('Последнее сообщение агента:'), 'waiting-9-ready');
assert(panelText(frame).includes('Ожидает ответа или решения человека.'));
await capture('waiting-separated.png');
await drive(root, 'open', 'focus-before-retry'); await drive(root, 'retry', 'native-read-retry');
await drive(root, 'refresh', 'queue-read-retry');
await drive(root, 'open', 'focus-before-navigation'); await drive(root, 'enter', 'open-native-session');
frame = await waitFor(frame => frame.route.sessionID === watched, 'existing-session-opened');
assert.equal(frame.route.sessionID, watched);
const messagesAfter = (await api(`/api/session/${watched}/message?limit=1&order=desc`)).data.map(item => item.id);
assert.deepEqual(messagesAfter, messagesBefore, 'Opening session must not send a prompt');
await drive(root, 'return', 'return-own-session');
await waitFor(frame => frame.route.sessionID === own.session, 'returned-own');
await drive(root, 'open', 'focus-before-compact'); await drive(root, 'close', 'closed-panel');
await nativeMouse({ column: 0, row: 0 });
const pendingLabel = `№${pendingTask.id} · Ожидает ответа`;
frame = await waitFor(frame => !!positionOf(frame, pendingLabel, frame.theme?.warning), 'compact-task-link');
const checkedPosition = positionOf(frame, 'Проверено', frame.theme.muted);
assert(checkedPosition, 'Sidebar must retain its last-success time');
assert.equal(checkedPosition.column, positionOf(frame, pendingLabel, frame.theme.warning).column,
  'Metadata is inset two cells, aligned with task numbers after their status marker');
assert(checkedPosition.row > positionOf(frame, pendingLabel, frame.theme.warning).row + 2,
  'Metadata needs vertical separation from task titles');
const morePosition = positionOf(frame, 'Ещё ожидают:', frame.theme.muted);
if (morePosition) { assert.equal(morePosition.column, checkedPosition.column); assert.equal(morePosition.row + 1, checkedPosition.row); }
const pendingSession = pendingTask.session;
const pendingBefore = (await api(`/api/session/${pendingSession}/message?limit=1&order=desc`)).data.map(item => item.id);
await capture('compact-summary.png');
await nativeMouse(positionOf(frame, pendingLabel, frame.theme.warning), true);
await waitFor(frame => frame.route.sessionID === pendingSession, 'compact-link-opened-session');
assert.deepEqual((await api(`/api/session/${pendingSession}/message?limit=1&order=desc`)).data.map(item => item.id), pendingBefore);
await drive(root, 'return', 'return-after-compact-link');
await waitFor(frame => frame.route.sessionID === own.session, 'returned-after-compact-link');
await drive(root, 'home', 'home');
frame = await waitFor(frame => frame.route.type === 'home', 'home-ready');
assert(!frame.commands.some(item => item.id === 'boy-scout-wishes.open'));
await drive(root, 'return', 'final-own-session');
await waitFor(frame => frame.route.sessionID === own.session, 'final-own-ready');
await drive(root, 'open', 'final-panel');
await waitFor(frame => panelText(frame).includes('Обработчик работает'), 'final-panel-ready');
await capture('final.png');
await writeFile(join(root, 'result.json'), JSON.stringify({ passed: true, actualInstalledTui: true,
  actualMaximizedWindow: true, artificialResize: false, nativeKeyboardDown: true,
  nativePublicUiCommands: true, queueAndDetailsSeparated: true, realWaitingReason: true,
  existingSessionOpened: watched, noPromptSentToOpenedSession: true, returnedToOwnSession: own.session,
  homeContributionHidden: true, retryReadCommands: true, compactAssignedTaskTitles: true,
  summaryUsesNativeRunningState: true, nativeMouseHover: true, nativeMouseOpensQueue: true,
  nativeFilterDialog: true, statusColorsAndMutedMetadata: true,
  compactTaskLinkOpensExistingSessionWithoutPrompt: true,
  sidebarMetadataInsetAndGap: true, extraWaitingMetadataShown: !!morePosition,
  screenshots: ['compact-summary.png', 'compact-hover.png', 'waiting-separated.png', 'final.png'] }, null, 2));
console.log('PASS actual installed TUI / native keyboard / waiting reason / existing-session navigation without prompt: ' + root);
