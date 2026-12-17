import { Rpc } from '@opencode/plugin/rpc';
const input = extra => ({ type: 'object', properties: {
  directory: { type: 'string', minLength: 1, maxLength: 4096 },
  offset: { type: 'integer', minimum: 0, maximum: 100000 }, ...extra },
  required: ['directory', ...Object.keys(extra)], additionalProperties: false });
const errors = { unavailable: { type: 'object', properties: { reason: { type: 'string' } }, required: ['reason'], additionalProperties: false } };
export const Wishes = Rpc.define({ id: 'boy-scout-wishes', methods: {
  status: { input: input({}), output: { type: 'object', required: ['contract', 'tasks', 'observedAt'],
    properties: { contract: { const: 'wish-queue-status-v1' }, tasks: { type: 'array', items: { type: 'object' } }, observedAt: { type: 'string' } } }, errors },
  detail: { input: input({ taskId: { type: 'integer', minimum: 1 } }), output: { type: 'object',
    required: ['sessionID', 'directory', 'state', 'observedAt', 'permissions', 'forms', 'lastMessage'],
    properties: { sessionID: { type: 'string' }, directory: { type: 'string' }, state: { enum: ['running', 'idle'] },
      observedAt: { type: 'string' }, permissions: { type: 'array', items: { type: 'object' } },
      forms: { type: 'array', items: { type: 'object' } }, lastMessage: { type: 'string' } } }, errors },
}, events: {} });
