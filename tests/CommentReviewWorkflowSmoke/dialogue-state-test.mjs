import assert from 'node:assert/strict';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const { build } = await import(pathToFileURL(resolve('src/TodoGraph.WebApp/node_modules/esbuild/lib/main.js')));
const bundle = await build({ stdin: { contents: `import '@angular/compiler'; export { signal } from '@angular/core'; export { CommentDiscussionViewModel } from './src/app/pages/worktree-page/entities/comment-discussion.view-model';`, resolveDir: resolve('src/TodoGraph.WebApp') }, bundle: true, write: false, format: 'esm', platform: 'node' });
const { CommentDiscussionViewModel, signal } = await import('data:text/javascript;base64,' + Buffer.from(bundle.outputFiles[0].text).toString('base64'));
const storage = new Map(); let timers = 0, writes = 0;
globalThis.sessionStorage = { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value), removeItem: key => storage.delete(key) };
globalThis.window = { setTimeout: () => ++timers, clearTimeout: () => {} };
const action = (id, sequence, status, kind = 'Accept') => ({ request: { requestId: id, replySequence: sequence, action: kind, text: 'human ' + id }, createdAt: '2026-11-26T08:00:00Z', error: null,
  replyText: 'Exact saved answer ' + sequence, receipt: { requestId: id }, execution: status ? { id: sequence, status, result: null } : null });
let data = { items: [action('old-7', 7, 'Cancelled'), action('old-11', 11, 'Cancelled'), action('current-27', 27, 'Blocked')], runId: null };
const target = signal({ latestReply: { sequence: 27, reply: 'Exact saved answer 27' }, resolved: false });
const api = { discussion: async () => data, commentAction: async () => { writes++; throw new Error('Read selection must not write'); } };
const vm = new CommentDiscussionViewModel(api, 'project', 'comment', 'directory', target, () => ({ model: 'fixture/model', variant: '' }), async () => {});
try {
  await vm.load();
  const visible = () => [...vm.previousTurns().flatMap(turn => turn.actions), ...vm.currentActions()].map(item => item.request.requestId);
  assert.deepEqual(visible(), ['old-7', 'old-11', 'current-27'], 'A short chat retains its complete saved conversation without a current/history switch');
  assert.deepEqual(vm.previousTurns().map(turn => turn.sequence), [7, 11]); assert.equal(vm.currentActions()[0].execution.status, 'Blocked');
  vm.edit('Keep my unsent clarification'); vm.showPreviousMessages();
  assert.equal(vm.text(), 'Keep my unsent clarification');

  data = { ...data, items: [action('old-running', 7, 'Running'), action('latest-completed', 27, 'Completed')] }; await vm.load();
  assert.deepEqual(visible(), ['old-running', 'latest-completed'], 'An older live correction is never hidden by a newer analysis/result');
  assert.equal(vm.previousTurns()[0].replyText, 'Exact saved answer 7');
  data = { ...data, items: [{ ...action('unconfirmed', 11, null), receipt: null }, action('latest-completed', 27, 'Completed')] }; await vm.load();
  assert.deepEqual(visible(), ['unconfirmed', 'latest-completed'], 'A lost acknowledgement remains visible without creating a new request');

  data = { ...data, items: [action('old-uncertain', 7, 'Uncertain'), action('latest-completed', 27, 'Completed')] }; await vm.load();
  assert.deepEqual(visible(), ['old-uncertain', 'latest-completed']);
  data = { ...data, items: [action('old-stopped', 7, 'Cancelled'), action('latest-completed', 27, 'Completed')] }; await vm.load();
  assert.deepEqual(visible(), ['old-stopped', 'latest-completed'], 'A short chat does not silently remove a confirmed old human action');

  target.set({ latestReply: { sequence: 28, reply: 'New analysis 28' }, resolved: false });
  assert.equal(vm.currentReplySequence(), 28); assert.equal(vm.currentActions().length, 0);
  assert.deepEqual(vm.previousTurns().map(turn => turn.sequence), [7, 27], 'Correction for answer 27 is not falsely attached to answer 28');
  data = { ...data, items: [...data.items, action('same-answer-reject', 27, null, 'Reject')] }; await vm.load();
  assert.deepEqual(vm.previousTurns().map(turn => turn.sequence), [7, 27]);
  assert.equal(vm.previousTurns()[1].actions.length, 2, 'One exact saved answer groups multiple addressed decisions');
  assert.equal(vm.previousTurns()[1].replyText, 'Exact saved answer 27');
  data = { ...data, items: [action('human-question', 27, null, 'Reply')] }; await vm.load();
  assert.equal(vm.previousTurns()[0].actions[0].request.text, 'human human-question', 'The actual human question remains before the newer coordinator answer by default');
  assert.equal(vm.previousTurns()[0].actions[0].label, 'Сообщение');
  target.set({ latestReply: { sequence: 60, reply: 'New analysis 60' }, resolved: false });
  data = { ...data, items: Array.from({ length: 40 }, (_, index) => action('history-' + index, index + 1, null, 'Reply')) };
  data.items[2] = action('old-uncertain', 3, 'Uncertain');
  data.items[3] = { ...action('unconfirmed', 4, null, 'Reply'), receipt: null };
  await vm.load();
  assert.equal(vm.previousTurns()[0].sequence, 1, 'The initial saved analysis and human message stay visible even in a long chat');
  assert(vm.previousTurns().some(turn => turn.sequence === 3) && vm.previousTurns().some(turn => turn.sequence === 4), 'Pagination cannot hide old uncertain or unconfirmed operations');
  assert(vm.hiddenPreviousTurns() > 0, 'Older messages are available through bounded presentation, not an unbounded default transcript');
  const hidden = vm.hiddenPreviousTurns(); vm.showPreviousMessages(); assert(vm.hiddenPreviousTurns() < hidden);
  while (vm.hiddenPreviousTurns()) vm.showPreviousMessages();
  assert.equal(vm.previousTurns().length, 40); assert.equal(vm.text(), 'Keep my unsent clarification');
  assert.equal(writes, 0);
  console.log('PASS chat state: initial analysis and actual human messages retained, chronological addressed groups, bounded older messages, live/uncertain/unconfirmed operations and drafts preserved; no API writes.');
} finally { vm.dispose(); }
