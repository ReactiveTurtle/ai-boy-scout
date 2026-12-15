import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, readFile, readdir, writeFile } from 'node:fs/promises';
import { join, resolve, relative } from 'node:path';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1. Actual updates run outside this wrapper.');
const [action, outputArg] = process.argv.slice(2);
assert(['capture', 'check'].includes(action) && outputArg, 'Pass capture|check and a unique evidence directory.');
const output = resolve(outputArg), base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const root = resolve('artifacts/todo-graph/plugins');
const hash = bytes => createHash('sha256').update(bytes).digest('hex');

async function get(path) {
  const response = await fetch(base + path, { signal: AbortSignal.timeout(30000) });
  assert.equal(response.status, 200, path);
  assert(response.headers.get('content-type')?.startsWith('application/json'), 'Not JSON: ' + path);
  return response.json();
}

async function snapshot() {
  assert.equal((await get('/api/health')).status, 'ok');
  const catalog = await get('/api/plugins');
  assert.deepEqual(catalog.errors, []);
  const packages = {}, markers = {}, settings = [];
  async function collect(folder, pluginRoot, destination) {
    for (const entry of await readdir(folder, { withFileTypes: true })) {
      assert(!entry.isSymbolicLink(), 'Unexpected link in installed package inventory');
      const path = join(folder, entry.name);
      if (entry.isDirectory()) await collect(path, pluginRoot, destination);
      else if (entry.isFile()) destination[relative(pluginRoot, path).replaceAll('\\', '/')] = hash(await readFile(path));
      else assert.fail('Unexpected inventory entry: ' + path);
    }
  }
  for (const plugin of [...catalog.plugins].sort((a, b) => a.id.localeCompare(b.id))) {
    const directory = join(root, plugin.id), files = {};
    for (const entry of await readdir(directory, { withFileTypes: true })) {
      assert(!entry.isSymbolicLink(), 'Unexpected link: ' + plugin.id);
      const path = join(directory, entry.name);
      if (entry.isDirectory() && ['ui', 'licenses'].includes(entry.name)) await collect(path, directory, files);
      else if (entry.isFile() && (entry.name === 'plugin.json' || entry.name === 'THIRD-PARTY-NOTICES.md' || /\.(dll|pdb|deps\.json)$/i.test(entry.name))) files[entry.name] = hash(await readFile(path));
    }
    packages[plugin.id] = { version: plugin.version, ownerProjectId: plugin.ownerProjectId, runtimeMode: plugin.runtimeMode, files: Object.fromEntries(Object.entries(files).sort()) };
    for (const name of ['.todograph-installation.json', 'disabled']) {
      try { markers[plugin.id + '/' + name] = hash(await readFile(join(directory, name))); }
      catch (error) { if (error.code !== 'ENOENT') throw error; markers[plugin.id + '/' + name] = null; }
    }
  }
  const projects = await get('/api/projects');
  assert(Array.isArray(projects));
  for (const project of projects.sort((a, b) => a.id.localeCompare(b.id))) {
    const state = await get('/api/plugins/projects/' + project.id);
    settings.push({ projectId: project.id, plugins: state.plugins.map(p => ({ id: p.id, configuredEnabled: p.configuredEnabled })).sort((a, b) => a.id.localeCompare(b.id)) });
  }
  return { capturedAt: new Date().toISOString(), packages, markers, settings };
}

const current = await snapshot();
if (action === 'capture') {
  await mkdir(resolve(output, '..'), { recursive: true });
  await mkdir(output); // Refuse to overwrite an earlier before-capture.
  await writeFile(join(output, 'before.json'), JSON.stringify(current, null, 2));
  console.log('CAPTURE installed code, ownership, disabled markers and project settings: ' + output);
} else {
  const before = JSON.parse(await readFile(join(output, 'before.json'), 'utf8'));
  await writeFile(join(output, 'after.json'), JSON.stringify(current, null, 2));
  for (const key of ['packages', 'markers', 'settings']) assert.deepEqual(current[key], before[key], 'Unexpected installed change: ' + key);
  await writeFile(join(output, 'preservation-result.json'), JSON.stringify({ passed: true, packageCount: Object.keys(current.packages).length, codeAndSettingsUnchanged: true, runtimeDataByteEqualityClaimed: false, noApiWrites: true }, null, 2));
  console.log('PASS installed code/settings preservation: ' + output);
}
