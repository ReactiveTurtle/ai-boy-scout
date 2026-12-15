const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const ts = require(path.resolve('src/TodoGraph.WebApp/node_modules/typescript'));
const source = fs.readFileSync('src/TodoGraph.WebApp/src/app/pages/process-page/entities/conditional-routes.ts', 'utf8');
const loaded = {};
new Function('exports', ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 } }).outputText)(loaded);
const { withConditionalRoute, withoutConditionalRoute } = loaded;
const initial = { routing: 'Conditions', transitions: [
  { id: 'publish', label: 'Publish', targetStageId: null, condition: 'Approved evidence', requiresApproval: true },
  { id: 'implement', label: 'Implement', targetStageId: 'work', condition: 'Work remains', requiresApproval: false },
], fields: [{ id: 'comment', label: 'Comment', kind: 'Text', required: false }], actions: [
  { id: 'own-approval', label: 'My custom approval label', isApproval: true, approvalTransitionId: 'publish' },
  { id: 'clarify', label: 'Clarify', isApproval: false },
] };
const original = structuredClone(initial);
const changed = withConditionalRoute(initial, 'publish', { condition: 'Updated evidence', label: 'Publish reviewed result' });
assert.equal(changed.actions[0].label, 'My custom approval label', 'custom action label never overwritten');
assert.deepEqual(changed.transitions[1], initial.transitions[1]); assert.deepEqual(changed.fields, initial.fields);
assert.deepEqual(initial, original, 'helper never mutates the input draft');
const enabled = withConditionalRoute(initial, 'implement', { requiresApproval: true });
assert.equal(enabled.actions.filter(action => action.approvalTransitionId === 'implement').length, 1);
assert.ok(enabled.actions.some(action => action.id === 'own-approval'));
const renamed = withConditionalRoute(enabled, 'implement', { label: 'Продолжить работу', id: 'continue-work' });
assert.equal(renamed.actions.find(action => action.approvalTransitionId === 'continue-work').label, 'Одобрить: Продолжить работу');
const disabled = withConditionalRoute(renamed, 'publish', { requiresApproval: false });
assert.ok(disabled.actions.every(action => action.approvalTransitionId !== 'publish'));
assert.ok(disabled.actions.some(action => action.approvalTransitionId === 'continue-work'));
const deleted = withoutConditionalRoute(renamed, 'continue-work');
assert.deepEqual(deleted.actions, initial.actions); assert.deepEqual(deleted.fields, initial.fields);
assert.equal(deleted.transitions.length, 1);
const longId = 'r'.repeat(64), candidate = { routing: 'Conditions', fields: [], actions: [{ id: ('approve_' + longId).slice(0, 52), label: 'Existing action', isApproval: false }],
  transitions: [{ id: longId, label: 'Очень длинная подпись '.repeat(20), targetStageId: null, condition: 'Actual evidence', requiresApproval: false }] };
const bounded = withConditionalRoute(candidate, longId, { requiresApproval: true });
const action = bounded.actions.find(action => action.isApproval);
assert.match(action.id, /^[a-z][a-z0-9_-]{0,63}$/); assert.ok(action.label.length <= 200); assert.notEqual(action.id, candidate.actions[0].id);
const countBased = { routing: 'OutgoingCount', fields: [], actions: [], transitions: [{ id: 'next', targetStageId: 'target', requiresApproval: false, afterSourceInstructions: 'After work' }] };
const countApproved = withConditionalRoute(countBased, 'next', { requiresApproval: true });
assert.equal(countApproved.actions[0].label, 'Одобрить: безусловный переход');
const branched = withConditionalRoute(countApproved, 'next', { condition: 'Проверки завершены' });
assert.equal(branched.actions[0].label, 'Одобрить: Проверки завершены');
const terminal = withConditionalRoute(branched, 'next', { condition: undefined, targetStageId: null, afterSourceInstructions: undefined });
assert.equal(terminal.actions[0].label, 'Одобрить: завершение процесса');
assert.ok(!JSON.stringify(terminal).includes('afterSourceInstructions'), 'explicit prompt clearing must survive serialization');
assert.ok(!('label' in terminal.transitions[0]), 'count-based approval must not create a transition name');
const customCount = { ...branched, actions: [{ ...branched.actions[0], label: 'Особая адресная кнопка' }] };
assert.equal(withConditionalRoute(customCount, 'next', { condition: 'Новое условие' }).actions[0].label, 'Особая адресная кнопка');
console.log('PASS: conditional action reconciliation preserves custom labels/IDs, neighboring routes, fields and ordinary actions; route rename/toggle/delete are addressed, immutable and ID/label bounded.');
console.log('PASS: count-based approvals derive from conditions/action, never transition names; generated labels follow cardinality/target changes, custom labels survive, prompt clearing serializes losslessly.');
