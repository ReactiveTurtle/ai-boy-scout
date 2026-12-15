import assert from 'node:assert/strict';
import { test } from 'node:test';
import { importSmWeb } from './sm-source.mjs';
const { readLaunchLinks, linksPrefix } = await importSmWeb('links.mjs');
const at = '2026-11-26T14:00:00.000Z';
const line = (links, time = at) => linksPrefix + JSON.stringify({ version: 1, at: time, links });
const service = output => ({ state: 'Running', processIds: [123], output });
const link = url => ({ label: 'Открыть', url });

test('explicit links preserve actual localhost ports, Swagger paths and local alias without inferring a component name', () => {
  const items = [link('http://localhost:54321/extranet/swagger/index.html'), { label: 'Открыть ServiceManagement', url: 'http://travelline:55555/secure/servicemanagement/' }];
  assert.deepEqual(readLaunchLinks(service([line(items)])), items);
  assert.deepEqual(readLaunchLinks({ ...service([line(items)]), name: 'unrelated-service' }), items);
  assert.deepEqual(readLaunchLinks(service(['API at http://localhost:1234', 'SM_COMPONENT_MANIFEST=anything'])), []);
});
test('terminal, no live process and error states cannot display a saved old-generation URL', () => {
  const value = service([line([link('http://localhost:12345/')])]);
  for (const state of ['Starting', 'Stopping', 'Stopped', 'Exited', 'Failed', 'Unknown', 'Conflict', 'WaitingForLaunch']) assert.deepEqual(readLaunchLinks({ ...value, state }), []);
  assert.deepEqual(readLaunchLinks({ ...value, processIds: [] }), []);
  assert.deepEqual(readLaunchLinks({ ...value, error: 'Unconfirmed generation' }), []);
});
test('latest declaration and explicit revocation win, not delayed old stdout', () => {
  const old = line([link('http://localhost:12345/')]), current = line([link('http://localhost:23456/')], '2026-11-26T14:00:01Z');
  assert.equal(readLaunchLinks(service([current, old]))[0].url, 'http://localhost:23456/');
  assert.deepEqual(readLaunchLinks(service([old, line([], '2026-11-26T14:00:02Z')])), []);
});
test('unsafe schemes, remote FQDN, credentials, query, fragments, invalid or oversized records are rejected', () => {
  for (const url of ['javascript:alert(1)', 'file:///C:/secret', 'data:text/html,hi', '//localhost:1234/', 'http://example.com:1234/', 'http://user:pass@localhost:1234/',
    'http://localhost:1234/?token=secret', 'http://localhost:1234/#script', 'http://localhost:70000/', 'http://localhost:0/', 'http://localhost:1234/\nx', 'http://localhost:1234/\\evil'])
    assert.deepEqual(readLaunchLinks(service([line([link(url)])])), [], url);
  for (const item of [line(Array(5).fill(link('http://localhost:1234/'))), line([link('http://localhost:1234/'), link('http://localhost:1234/')]),
    linksPrefix + '{}', linksPrefix + 'not json', line([link('http://localhost:1234/')], 'not-a-date'), line([{ label: 'x'.repeat(81), url: 'http://localhost:1234/' }])])
    assert.deepEqual(readLaunchLinks(service([item])), []);
});
