import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createQueueController } from '../src/tui-controller.mjs';
const flush = () => new Promise(resolve => setImmediate(resolve));
test('compact summary previews assigned tasks only; clicking a saved task opens its existing session', async () => {
  const tasks = [{ id: 12, status: 'waiting', session: 'native12' }, { id: 11, status: 'active', session: 'native11' }];
  const previews = [], opened = []; let state;
  const controller = createQueueController({ call: async (method, input) => {
    if (method === 'status') return { tasks, observedAt: '2026-12-17T00:00:00Z' };
    if (method === 'answerTime') return { sessionID: `native${input.taskId}`, lastAnswerAt: null, observedAt: new Date().toISOString() };
    previews.push(input.taskId); return { sessionID: `native${input.taskId}`, state: 'running' };
  }, changed: value => { state = value; }, openSession: id => opened.push(id), interval: () => 1, cancelInterval: () => {} });
  const detach = controller.attach('summary');
  controller.select({ sessionID: 'own', location: { directory: 'D:/owned' } }); await flush();
  assert.deepEqual(previews, [11]); assert.equal(state.details[11].value.state, 'running'); assert.deepEqual(opened, []);
  await controller.openTask(tasks[0]); assert.deepEqual(opened, ['native12']);
  detach(); controller.dispose();
});
