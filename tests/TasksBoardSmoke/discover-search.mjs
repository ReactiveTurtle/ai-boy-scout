import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [project, directory] = process.argv.slice(2);
assert(/^[0-9a-f-]{36}$/i.test(project ?? '') && directory);
const output = resolve(directory), base = 'http://127.0.0.1:5207';
const get = async path => {
  const response = await fetch(base + path, { signal: AbortSignal.timeout(15000), redirect: 'error' });
  assert.equal(response.status, 200, path + ': ' + response.status);
  return response.json();
};
await mkdir(output, { recursive: false });
const catalog = await get(`/api/plugin-catalog?projectId=${project}`);
const providers = [];
for (const row of catalog.plugins) {
  if (!row.contributionSlots?.includes('repository.content')) continue;
  const detail = await get(`/api/plugin-catalog/${encodeURIComponent(row.id)}?projectId=${project}`);
  const op = detail.api?.operations?.find(op => op.id === 'catalog.read' && op.method === 'GET' && op.readOnly === true);
  if (op) providers.push({ id: row.id, available: row.available, version: row.version, contractVersion: detail.contractVersion,
    declaresWorktrees: op.responseSchema?.properties?.snapshot?.properties?.worktrees?.type === 'array' });
}
const effective = await get(`/api/plugins/projects/${project}`);
const tasks = effective.plugins.find(row => row.id === 'tasks');
const trees = await get(`/api/plugins/tasks/projects/${project}/worktrees`);
const profile = await get(`/api/plugins/tasks/projects/${project}/ai-profiles/find-worktree`);
const result = { checkedAt: new Date().toISOString(), projectId: project, requests: 'GET only; no AI/session/link/refresh commands',
  tasks, providers, catalog: { loaded: trees.loaded, error: trees.error, observedAt: trees.observedAt, pluginId: trees.pluginId,
    count: trees.items?.length, fields: Object.keys(trees.items?.[0] ?? {}) },
  profile: { source: profile.source, revision: profile.revision, configured: !!profile.profile },
  limitation: 'Installed session execution was not exercised; source allowlist alone is not runtime proof.' };
await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
console.log(JSON.stringify(result, null, 2));
