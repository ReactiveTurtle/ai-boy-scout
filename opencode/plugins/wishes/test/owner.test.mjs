import assert from 'node:assert/strict';
import { test } from 'node:test';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { makeOwner, acquireOwner } from '../src/owner.mjs';

const root = fileURLToPath(new URL('../../../../', import.meta.url)).replace(/[\\/]$/, '');
const queue = { contract: 'wish-queue-status-v1', observedAt: '2026-12-17T00:00:00Z', tasks: [
  { id: 11, session: 'ses_owned' }, { id: 10, session: 'ses_slow' }, { id: 9, session: 'ses_fast' },
] };
test('location/reload leases share budgets, not old implementation objects; release is idempotent', async () => {
  let processes = 0;
  const run = async file => file === 'git' ? join(root, '.git') : (processes++, JSON.stringify(queue));
  const first = acquireOwner(root, run), second = acquireOwner(root, run);
  assert.notEqual(first.owner, second.owner);
  try {
    await Promise.all([first.owner.status({ directory: root }), second.owner.status({ directory: root })]);
    assert.equal(processes, 1); first.release(); first.release();
    assert.equal((await second.owner.status({ directory: root })).contract, 'wish-queue-status-v1');
  } finally { first.release(); second.release(); }
});
test('all concurrent callers share status subprocess; foreign Git repository is denied before reading queue', async () => {
  let processes = 0;
  const owner = makeOwner(root, async (file, args, { cwd }) => {
    if (file === 'git') return cwd === root ? join(root, '.git') : join(root, 'scripts');
    assert.equal(file, 'pwsh'); processes++; assert(args.includes('status')); assert(args.includes('-Json'));
    return JSON.stringify(queue);
  });
  try {
    const calls = Array.from({ length: 10 }, () => owner.status({ directory: root }));
    assert.equal((await Promise.all(calls)).length, 10); assert.equal(processes, 1);
    await assert.rejects(owner.status({ directory: join(root, 'scripts') }), /проекту-владельцу/);
    assert.equal(processes, 1);
  } finally { owner.close(); }
});
test('native read lane is bounded, validates saved task/session location, and never invokes writes', async () => {
  const owner = makeOwner(root, async (file, args) => {
    if (file === 'git') return join(root, '.git');
    if (file === 'pwsh') return JSON.stringify(queue);
    const path = args[2];
    assert.equal(file, 'opencode'); assert.equal(args[0], 'api'); assert.equal(args[1], 'get');
    if (path.endsWith('/active')) return JSON.stringify({ data: { ses_owned: { type: 'running' } } });
    if (path.endsWith('/permission')) return JSON.stringify({ data: [{ id: 'permission', action: 'shell', resources: ['git commit'] }] });
    if (path.endsWith('/form')) return JSON.stringify({ data: [{ id: 'form', title: 'Как продолжить?' }] });
    if (path.includes('/message?')) return JSON.stringify({ data: [{ content: [{ type: 'reasoning', text: 'not exposed' }, { type: 'text', text: 'Нужно решение человека' }] }] });
    active++; maximum = Math.max(maximum, active);
    if (path.endsWith('/ses_slow')) await held;
    active--; return JSON.stringify({ data: { location: { directory: root } } });
  });
  let active = 0, maximum = 0; let release;
  const held = new Promise(resolve => { release = resolve; });
  try {
    const slow = owner.detail({ directory: root, taskId: 10 });
    const fast = await owner.detail({ directory: root, taskId: 9 });
    assert.equal(fast.lastMessage, 'Нужно решение человека'); assert.equal(fast.forms[0].text, 'Как продолжить?');
    assert.equal(fast.state, 'idle'); assert(maximum <= 2);
    await assert.rejects(owner.detail({ directory: root, taskId: 99 }), /нет сохранённой/);
    const stillQueue = await owner.status({ directory: root }); assert.equal(stillQueue.tasks.length, 3);
    release(); await slow;
  } finally { release(); owner.close(); }
});
