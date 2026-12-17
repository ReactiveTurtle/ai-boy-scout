import assert from 'node:assert/strict';
import { test } from 'node:test';
import { Reads } from '../src/reads.mjs';

const gate = () => { let release; const promise = new Promise(resolve => { release = resolve; }); return { promise, release }; };
test('one shared active read, bounded waiting, coalescing, independent errors and retry', async () => {
  const reads = new Reads({ waiting: 1 }); const held = gate(); let calls = 0;
  const first = reads.get('a', async () => { calls++; await held.promise; return 'ok'; });
  const same = reads.get('a', () => assert.fail('duplicate read'));
  const second = reads.get('b', async () => 'second');
  await assert.rejects(reads.get('c', () => 'overflow'), /занято/);
  assert.equal(first, same); assert.equal(reads.active, 1);
  held.release(); assert.equal(await first, 'ok'); assert.equal(await second, 'second');
  assert.equal(await reads.get('a', () => assert.fail('cache')), 'ok'); assert.equal(calls, 1);
  await assert.rejects(reads.get('bad', () => { throw new Error('failure'); }), /failure/);
  assert.equal(await reads.get('bad', () => 'retry'), 'retry'); reads.close();
});
test('slow element does not hold a second worker or lose the early result', async () => {
  const reads = new Reads({ concurrency: 2 }); const held = gate();
  const slow = reads.get('slow', () => held.promise);
  assert.equal(await reads.get('fast', () => 'ready'), 'ready');
  assert.equal(reads.active, 1); held.release('done'); assert.equal(await slow, 'done'); reads.close();
});
test('dispose cancels active work and rejects waiting without starting it', async () => {
  const reads = new Reads(); let starts = 0;
  const active = reads.get('a', signal => new Promise((resolve, reject) => {
    signal.addEventListener('abort', () => reject(new Error('aborted')), { once: true });
  }));
  const waiting = reads.get('b', () => { starts++; });
  await Promise.resolve(); reads.close();
  await assert.rejects(active, /aborted/); await assert.rejects(waiting, /отключён/);
  await assert.rejects(reads.get('c', () => 1), /отключён/); assert.equal(starts, 0);
});
test('cache size stays bounded', async () => {
  const reads = new Reads({ capacity: 2 });
  for (let i = 0; i < 10; i++) await reads.get(String(i), () => i);
  assert.equal(reads.entries.size, 2); reads.close();
});
