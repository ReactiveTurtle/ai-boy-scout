import assert from 'node:assert/strict';
import { sameNavigationUrl } from './navigation-url.mjs';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = 'http://127.0.0.1:5187/projects/fixture/worktree';
const directory = 'D:\\fixture\\репозиторий & основной';
const requested = base + '?' + new URLSearchParams({ directory, tab: 'work' });
// Angular intentionally leaves colon literal and uses %20 instead of form-encoding '+'.
const angular = base + '?directory=' + encodeURIComponent(directory).replace(/%3A/gi, ':') + '&tab=work';
assert.notEqual(requested, angular); assert(sameNavigationUrl(angular, requested));
assert(sameNavigationUrl(base + '?tab=work&directory=' + encodeURIComponent(directory), requested));
assert(sameNavigationUrl(requested + '#fixture%3Aanchor', angular + '#fixture:anchor'));
for (const different of [
  requested.replace('/projects/fixture/', '/projects/foreign/'),
  requested.replace('/worktree?', '/extensions?'),
  base + '?' + new URLSearchParams({ directory: directory + '-other', tab: 'work' }),
  base + '?' + new URLSearchParams({ directory, tab: 'changes' }),
  requested + '&extra=value', requested + '&tab=work', requested + '#different',
  requested.replace('127.0.0.1:5187', '127.0.0.1:5188'),
]) assert.equal(sameNavigationUrl(different, requested), false, 'Route scope/values/multiplicity must remain exact');
assert.equal(sameNavigationUrl(base + '?item=first&item=second', base + '?item=second&item=first'), false, 'Repeated parameter value order must remain exact');
console.log('PASS navigation URL identity: equivalent Windows/Cyrillic query encoding accepted; wrong scope, values, extra/duplicate parameters and fragments rejected (unit test only).');
