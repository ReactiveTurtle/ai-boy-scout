import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFile, readdir, mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [preparedRoot, destination] = process.argv.slice(2);
assert(preparedRoot && destination, 'Usage: publication.mjs <prepared-root> <NEW-output>');
const prepared = resolve(preparedRoot), output = resolve(destination);
await mkdir(output, { recursive: false });
const hash = bytes => createHash('sha256').update(bytes).digest('hex');
async function get(path) {
  const response = await fetch('http://127.0.0.1:5207' + path, { redirect: 'error', signal: AbortSignal.timeout(10000) });
  assert.equal(response.status, 200, path); return Buffer.from(await response.arrayBuffer());
}
const manifest = JSON.parse(await readFile(join(prepared, 'git-worktrees/plugin.json'), 'utf8'));
const catalog = JSON.parse((await get('/api/plugins')).toString());
const plugin = catalog.plugins.find(item => item.id === manifest.id);
assert.equal(plugin.version, manifest.version);
assert.equal(plugin.runtimeMode, 'isolated-v1'); assert.equal(plugin.ownerProjectId, null);
assert.equal(Date.parse(plugin.releasedAt), Date.parse(manifest.releasedAt));
const uiHash = hash(await get(plugin.contributions[0].entry));
assert.equal(uiHash, hash(await readFile(join(prepared, 'git-worktrees/ui/main.js'))));
const web = resolve('artifacts/todo-graph/wwwroot');
assert.equal(hash(await get('/')), hash(await readFile(join(web, 'index.html'))));
const projects = [];
for (const name of await readdir(web)) {
  if (!name.endsWith('.js')) continue;
  const content = await readFile(join(web, name));
  if (!content.toString().includes('project-open-button')) continue;
  if (!/\.pinned\?`Открепить`:`Закрепить`/u.test(content.toString())) continue;
  const servedHash = hash(await get('/' + name)); assert.equal(servedHash, hash(content));
  projects.push({ file: name, hash: servedHash });
}
assert(projects.length > 0, 'Published project visible unpin label was not found');
assert.equal(JSON.parse((await get('/api/health')).toString()).status, 'ok');
await writeFile(join(output, 'result.json'), JSON.stringify({ published: true, version: plugin.version, releasedAt: plugin.releasedAt, uiHash, projects, health: 'ok', browserVerified: false, verifies: 'Publication and served assets only, not rendering or interaction.' }, null, 2));
console.log(`Confirmed installed ${manifest.id}${manifest.version}, exact prepared UI, served host project unpin label, release metadata and health. NOT a browser PASS.`);
