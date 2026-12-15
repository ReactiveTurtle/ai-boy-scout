import { readFile, writeFile } from 'node:fs/promises';
import { resolve, join, basename } from 'node:path';
import { createHash } from 'node:crypto';

const args = process.argv.slice(2), option = name => args[args.indexOf(name) + 1];
if (!args.includes('--export')) throw new Error('Use --export <export-directory> [--api http://127.0.0.1:5207] [--apply]. Default is a read-only plan.');
const directory = resolve(option('--export')), origin = new URL(args.includes('--api') ? option('--api') : 'http://127.0.0.1:5207');
if (!['127.0.0.1', 'localhost', '[::1]'].includes(origin.hostname) || origin.protocol !== 'http:') throw new Error('Only trusted local TodoGraph HTTP is supported.');
const manifest = JSON.parse(await readFile(join(directory, 'manifest.json')));
const same = (a, b) => resolve(a).replace(/[\\/]+$/, '').toLocaleLowerCase('en-US') === resolve(b).replace(/[\\/]+$/, '').toLocaleLowerCase('en-US');
const idFor = value => { const hex = createHash('sha256').update(value).digest('hex').slice(0, 32); return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`; };
async function request(path, body) {
  const response = await fetch(new URL(path, origin), { method: body === undefined ? 'GET' : 'POST', headers: body === undefined ? {} : { 'Content-Type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body), redirect: 'error', signal: AbortSignal.timeout(35000) });
  const text = await response.text(); if (!response.ok) throw new Error(`${path}: HTTP ${response.status}: ${text}`); return JSON.parse(text);
}
let projects = await request('/api/projects'); const actions = [];
for (const source of manifest.projects) {
  const paths = [source.sourcePath, ...source.aliases];
  const matches = projects.filter(project => paths.some(path => same(path, project.fullPath)));
  if (matches.length > 1) throw new Error('Ambiguous project aliases: ' + source.sourcePath + '. No arbitrary selection.');
  actions.push({ sourcePath: source.sourcePath, reports: source.reports, file: source.file, projectId: matches[0]?.id ?? null, action: matches.length ? 'ImportIntoExisting' : 'RegisterOriginalProjectAndImport' });
}
if (!args.includes('--apply')) { console.log(JSON.stringify({ apply: false, reports: manifest.reports, actions }, null, 2)); process.exit(0); }
// Every historical project remains addressable, including missing old directories.
// No folder, worktree, launch profile, AI permission or task is created by registration.
const ledgerPath = join(directory, 'import-ledger.json');
let ledger; try { ledger = JSON.parse(await readFile(ledgerPath)); } catch (error) { if (error.code !== 'ENOENT') throw error; ledger = { sourceId: manifest.sourceId, operations: [] }; }
if (ledger.sourceId !== manifest.sourceId) throw new Error('Ledger belongs to another immutable export.');
for (const action of actions) {
  try {
    if (!action.projectId) {
      // Re-read after a previous uncertain create; do not blindly repeat it.
      projects = await request('/api/projects'); const existing = projects.filter(project => same(project.fullPath, action.sourcePath));
      if (existing.length > 1) throw new Error('Duplicate host project paths require a human selection.');
      const project = existing[0] ?? await request('/api/projects', { name: basename(action.sourcePath.replaceAll('\\', '/')) || action.sourcePath, fullPath: action.sourcePath });
      action.projectId = project.id;
    }
    const body = JSON.parse(await readFile(join(directory, action.file)));
    const requestId = idFor('boy-scout-import-v1:' + manifest.sourceId + ':' + action.file + ':' + action.projectId);
    let receipt;
    // Explicit invocation may repeat only the exact durable request with its stable ID.
    receipt = await request(`/api/plugins/boy-scout/projects/${action.projectId}/import`, { ...body, requestId });
    if (receipt.requestId !== requestId || receipt.state !== 'Completed') throw new Error('Import receipt is not confirmed.');
    const base = `/api/plugins/boy-scout/projects/${action.projectId}`;
    const observed = await request(base + '/reports?limit=100');
    if (observed.total < action.reports) throw new Error('Saved report total is incomplete.');
    for (const original of body.items) {
      const current = await request(base + '/reports/' + encodeURIComponent(original.id));
      for (const key of ['id', 'project', 'title', 'observation', 'location', 'impact', 'suggestedAction', 'discoveredDuring', 'status', 'createdAt', 'updatedAt'])
        if (current[key] !== original[key]) throw new Error('Imported field mismatch: ' + original.id + ':' + key);
      if (JSON.stringify(current.legacy) !== JSON.stringify(original.history)) throw new Error('Imported historical graph differs: ' + original.id);
    }
    const processing = await request(base + '/processing'); if (processing.enabled) throw new Error('Import unexpectedly enabled AI processing.');
    const result = { ...action, requestId, verifiedReports: body.items.length, completedAt: new Date().toISOString() };
    ledger.operations = [...ledger.operations.filter(row => row.file !== action.file), result];
    await writeFile(ledgerPath, JSON.stringify(ledger, null, 2)); console.log(JSON.stringify({ projectId: action.projectId, imported: body.items.length, sourcePath: action.sourcePath, verified: true }));
  } catch (error) {
    ledger.lastError = { ...action, message: error.message, at: new Date().toISOString() }; await writeFile(ledgerPath, JSON.stringify(ledger, null, 2));
    throw new Error('Import stopped. Source/export/ledger retained; rerun the SAME export to reconcile. ' + error.message);
  }
}
ledger.completedAt = new Date().toISOString(); ledger.verifiedReports = ledger.operations.reduce((sum, row) => sum + row.verifiedReports, 0);
if (ledger.verifiedReports !== manifest.reports) throw new Error('Export total does not match verified imports.');
await writeFile(ledgerPath, JSON.stringify(ledger, null, 2)); console.log(JSON.stringify({ completed: true, reports: ledger.verifiedReports, projects: ledger.operations.length, ledgerPath }));
