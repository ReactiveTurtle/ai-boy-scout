import { test } from 'node:test';
import assert from 'node:assert/strict';
import { pluginReleaseDate } from '../../src/TodoGraph.WebApp/src/app/shared/plugins/plugin-release-date.ts';

test('release dates are UTC calendar values of each version, not local or installation clocks', () => {
  assert.equal(pluginReleaseDate('2026-12-14T23:59:59Z'), '14.12.2026');
  assert.equal(pluginReleaseDate('2026-12-15T00:00:00+00:00'), '15.12.2026');
  assert.equal(pluginReleaseDate('2026-12-14T09:30:00.1234567Z'), '14.12.2026');
});
test('missing and unusable metadata never fabricates a release date', () => {
  for (const value of [null, undefined, '', 'not-a-date']) assert.equal(pluginReleaseDate(value), null);
});
