import { Rpc } from '@opencode/plugin/rpc';
const input = extra => ({ type: 'object', properties: {
  directory: { type: 'string', minLength: 1, maxLength: 4096 },
  offset: { type: 'integer', minimum: 0, maximum: 100000 }, ...extra },
  required: ['directory', ...Object.keys(extra)], additionalProperties: false });
const errors = { unavailable: { type: 'object', properties: { reason: { type: 'string' } }, required: ['reason'], additionalProperties: false } };
const target = { directory: { type: 'string', minLength: 1, maxLength: 4096 },
  taskId: { type: 'integer', minimum: 1, maximum: 999999 }, requestId: { type: 'string', minLength: 32, maxLength: 32 } };
const operationInput = extra => ({ type: 'object', properties: { ...target, ...extra }, required: [...Object.keys(target), ...Object.keys(extra)], additionalProperties: false });
const resolution = { anyOf: [{ type: 'null' }, { type: 'object', additionalProperties: false,
  required: ['requestId', 'resolvedAt', 'warning', 'decision', 'outcome', 'historicalScopeProven'], properties: {
    requestId: target.requestId, resolvedAt: { type: 'string' }, warning: { type: 'string' },
    decision: { const: 'InterruptedUnknown' }, outcome: { const: 'Unknown' }, historicalScopeProven: { const: false },
  } }] };
export const operationMethods = {
  inspectOperation: {
    description: 'Read-only fresh inspection of one original workspace operation. Historical resolution is not fresh admission; never retries a command.',
    input: operationInput({}), output: { type: 'object', additionalProperties: false,
      required: ['taskId', 'requestId', 'command', 'revision', 'checkedAt', 'executionState', 'outcome', 'reasonCode', 'transitionEligible', 'transitionAllowed', 'transitionBasis', 'lastResolution', 'canResolve'],
      properties: { taskId: target.taskId, requestId: target.requestId, command: { type: 'string' }, revision: { type: 'string', minLength: 64, maxLength: 64 },
        checkedAt: { type: 'string' }, executionState: { enum: ['Running', 'Quiescent', 'Unknown'] }, outcome: { type: 'string' },
        reasonCode: { type: 'string' }, message: { type: 'string' }, nextAction: { type: 'string' },
        transitionEligible: { type: 'boolean' }, transitionAllowed: { type: 'boolean' }, transitionBasis: { type: 'string' },
        lastResolution: resolution, canResolve: { type: 'boolean' } },
    }, errors,
  },
  resolveInterrupted: {
    description: 'Explicit human decision for this exact task/original ID only after fresh LegacyScopeIncomplete inspection. Requires reason and informed Unknown-scope confirmation. No command, stop, prompt or task transition. After response loss inspect original ID; never resubmit.',
    input: operationInput({ expectedRevision: { type: 'string', minLength: 64, maxLength: 64 }, reason: { type: 'string', minLength: 1, maxLength: 2000 },
      acceptUnknownScope: { const: true }, confirmed: { const: true } }),
    output: { type: 'object', additionalProperties: false, required: ['state', 'resolution'],
      properties: { state: { enum: ['confirmed', 'unconfirmed'] }, resolution } }, errors,
  },
};
export const Wishes = Rpc.define({ id: 'boy-scout-wishes', methods: {
  ...operationMethods,
  answerTime: { description: 'Read-only bounded window: at most 10 newest assistant messages, no cursor walk. Null means no confirmed text-answer time in this window, not no prior answer. Shares the native two-reader budget.',
    input: input({ taskId: { type: 'integer', minimum: 1 } }), output: { type: 'object', additionalProperties: false,
      required: ['sessionID', 'observedAt', 'lastAnswerAt'], properties: { sessionID: { type: 'string' }, observedAt: { type: 'string' },
        lastAnswerAt: { anyOf: [{ type: 'string' }, { type: 'null' }] } } }, errors },
  status: { input: input({}), output: { type: 'object', required: ['contract', 'tasks', 'observedAt'],
    properties: { contract: { const: 'wish-queue-status-v1' }, tasks: { type: 'array', items: { type: 'object' } }, observedAt: { type: 'string' } } }, errors },
  detail: { input: input({ taskId: { type: 'integer', minimum: 1 } }), output: { type: 'object',
    required: ['sessionID', 'directory', 'state', 'observedAt', 'permissions', 'forms', 'lastMessage'],
    properties: { sessionID: { type: 'string' }, directory: { type: 'string' }, state: { enum: ['running', 'idle'] },
      observedAt: { type: 'string' }, permissions: { type: 'array', items: { type: 'object' } },
      forms: { type: 'array', items: { type: 'object' } }, lastMessage: { type: 'string' } } }, errors },
}, events: {} });
