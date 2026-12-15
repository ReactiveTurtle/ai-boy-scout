import assert from 'node:assert/strict';
import { navigateContribution } from '../../src/Plugins/UI/navigation.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');

const intent = { slot: 'worktree.tab', alias: 'fixture-review', query: { selection: 'item-42' }, fragment: 'fixture-anchor' };
const target = new EventTarget();
assert.equal(navigateContribution(target, intent), false, 'An absent host must not be reported as compatible');
let count = 0, received;
target.addEventListener('pluginnavigate', event => {
  count++; received = event.detail;
  assert.equal(event.cancelable, true); assert.equal(event.bubbles, true); assert.equal(event.composed, true);
  event.preventDefault();
});
assert.equal(navigateContribution(target, intent), true);
assert.deepEqual(received, intent); assert.notEqual(received, intent); assert.notEqual(received.query, intent.query);
received.query.selection = 'changed by consumer'; assert.equal(intent.query.selection, 'item-42', 'Dispatch must not expose the source input object');
const invalid = [
  null, [], { ...intent, url: 'https://example.invalid/' }, { ...intent, slot: 'project.tab' },
  { ...intent, alias: 'work' }, { ...intent, alias: 'changes' }, { ...intent, alias: 'Bad Alias' },
  { ...intent, alias: 'a'.repeat(65) }, { ...intent, query: null }, { ...intent, query: [] },
  ...['directory', 'projectId', 'tab', 'root', 'repositoryPath', 'DIRECTORY', 'constructor', 'prototype'].map(key => ({ ...intent, query: { [key]: 'override' } })),
  { ...intent, query: { value: 42 } }, { ...intent, query: { value: 'x'.repeat(1025) } }, { ...intent, query: { value: '\n' } },
  { ...intent, query: Object.fromEntries(Array.from({ length: 17 }, (_, index) => ['key' + index, 'value'])) },
  { ...intent, query: { a: 'x'.repeat(1024), b: 'x'.repeat(1024), c: 'x'.repeat(1024), d: 'x'.repeat(1024) } },
  { ...intent, fragment: 1 }, { ...intent, fragment: 'x'.repeat(257) }, { ...intent, fragment: '\0' },
  { ...intent, [Symbol('unknown')]: true },
];
for (const value of invalid) assert.equal(navigateContribution(target, value), false, 'Invalid/unsupported intent must not reach the host');
assert.equal(count, 1);
assert.equal(navigateContribution(null, intent), false);
assert.equal(navigateContribution({ dispatchEvent() { throw new Error('Not a DOM target'); } }, intent), false);
console.log('PASS navigation SDK: cancelable acceptance, copied data, unsupported/malformed/bounded/address-override rejection (EventTarget unit test, not browser).');
