import assert from 'node:assert/strict';
import { mkdir, readFile, readdir, writeFile } from 'node:fs/promises';
import { resolve, dirname, join } from 'node:path';
import { createHash } from 'node:crypto';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Read-only publication confirmation; no browser scenario.');
const prepared = resolve(process.argv[2]), output = resolve(process.argv[3]), web = resolve('src/TodoGraph.Api/wwwroot');
await mkdir(dirname(output), { recursive: true }); await mkdir(output);
const base = 'http://127.0.0.1:5207', hash = bytes => createHash('sha256').update(bytes).digest('hex');
async function bytes(path) { const response = await fetch(base + path, { redirect: 'error', signal: AbortSignal.timeout(10000) }); assert.equal(response.status, 200, path); return Buffer.from(await response.arrayBuffer()); }
const catalog = JSON.parse((await bytes('/api/plugins')).toString('utf8')), plugin = catalog.plugins.find(item => item.id === 'git-worktrees');
const receipt = JSON.parse(await readFile(join(prepared, 'release-preparation.json'), 'utf8'));
assert.equal(plugin.version, receipt.version); assert.equal(plugin.runtimeMode, 'isolated-v1'); assert.equal(plugin.ownerProjectId, null);
const pluginHash = hash(await bytes(plugin.contributions[0].entry)); assert.equal(pluginHash, receipt.uiSha256, 'Served plugin differs from the prepared UI');
const root = await bytes('/'); assert(root.toString('utf8').includes('app-root'));
const projectAssets = [];
for (const name of await readdir(web)) {
  if (!name.endsWith('.js')) continue;
  const content = await readFile(join(web, name));
  if (!content.toString('utf8').includes('project-open-button')) continue;
  const servedHash = hash(await bytes('/' + name)); assert.equal(servedHash, hash(content)); projectAssets.push({ path: '/' + name, sha256: servedHash });
}
assert(projectAssets.length > 0, 'Published project UI chunk not found');
assert.equal(JSON.parse((await bytes('/api/health')).toString('utf8')).status, 'ok');
await writeFile(join(output, 'result.json'), JSON.stringify({ installed: true, version: plugin.version, pluginHash, projectAssets, health: 'ok', noServerWrites: true, browserTestSkippedByUser: true, uiRendered: false, confirms: 'Publication and served assets only; no claim that browser interaction passed.' }, null, 2));
console.log(`Confirmed installed ${plugin.id}${plugin.version}, exact prepared plugin UI and project UI assets served; API healthy. Browser interaction NOT checked by user decision.`);
