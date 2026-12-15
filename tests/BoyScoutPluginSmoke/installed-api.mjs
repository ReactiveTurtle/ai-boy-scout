import assert from 'node:assert/strict';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [migration, destination] = process.argv.slice(2), output = resolve(destination);
await mkdir(output, { recursive: false });
async function get(path) { const response = await fetch('http://127.0.0.1:5207' + path, { signal: AbortSignal.timeout(15000), redirect: 'error' }); assert.equal(response.status, 200, path + ': ' + response.status); return response.json(); }
const catalog = await get('/api/plugins'), plugin = catalog.plugins.find(item => item.id === 'boy-scout');
assert.equal(plugin.version, '1.0.0'); assert.equal(plugin.runtimeMode, 'isolated-v1'); assert.equal(plugin.ownerProjectId, null);
const ledger = JSON.parse(await readFile(join(migration, 'import-ledger.json'))), manifest = JSON.parse(await readFile(join(migration, 'manifest.json')));
assert(ledger.completedAt); assert.equal(ledger.verifiedReports, manifest.reports); assert.equal(ledger.operations.length, manifest.projects.length);
const observed = [];
for (const operation of ledger.operations) {
  const root = `/api/plugins/boy-scout/projects/${operation.projectId}`;
  const listing = await get(root + '/reports?limit=1'), processing = await get(root + '/processing');
  assert.equal(listing.total, operation.verifiedReports); assert.equal(processing.enabled, false);
  const original = JSON.parse(await readFile(join(migration, operation.file)));
  const archive = await get(root + '/archive'), saved = archive.imports.find(item => item.sourceId === original.sourceId);
  assert(saved); assert.deepEqual(saved.tables, original.tables, 'Full raw project archive differs: ' + operation.sourcePath);
  observed.push({ projectId: operation.projectId, reports: listing.total, processingEnabled: processing.enabled, fullArchiveCompared: true });
}
const projects = await get('/api/projects'); assert.equal(projects.length, manifest.projects.length);
const asset = await fetch('http://127.0.0.1:5207' + plugin.contributions[0].entry); assert.equal(asset.status, 200); assert((await asset.text()).includes('tg-boy-scout'));
await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, reports: ledger.verifiedReports, projects: observed.length, observed, assetsServed: true, uiRendered: false, noAiStarted: true }, null, 2));
console.log(`PASS installed plugin1.0.0: ${ledger.verifiedReports} reports/${observed.length} projects, all original archive tables equal, all AI paused; assets served, UI NOT verified.`);
