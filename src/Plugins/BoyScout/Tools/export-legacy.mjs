import { DatabaseSync } from 'node:sqlite';
import { mkdir, writeFile, stat } from 'node:fs/promises';
import { resolve, join, normalize } from 'node:path';
import { createHash } from 'node:crypto';

// Offline read-only export, never a second active store or a migration of the source.
// Every table is preserved in archive.json, including unknown future history tables.
const args = process.argv.slice(2), option = name => args[args.indexOf(name) + 1];
if (!args.includes('--database') || !args.includes('--output')) throw new Error('Use --database <reports.db> --output <NEW directory>. Source is opened read-only.');
const database = resolve(option('--database')), output = resolve(option('--output'));
await stat(database); await mkdir(output, { recursive: false });
const db = new DatabaseSync(database, { readOnly: true });
const wire = value => typeof value === 'bigint' ? value.toString() : value instanceof Uint8Array ? { base64: Buffer.from(value).toString('base64') } : value;
const stringify = value => JSON.stringify(value, (_, item) => wire(item), 2);
try {
  db.exec('BEGIN');
  const version = db.prepare('PRAGMA user_version').get().user_version;
  if (version > 17) throw new Error('Newer source schema; inspect it before export. No partial import allowed.');
  const schema = db.prepare('SELECT type,name,tbl_name,sql FROM sqlite_master ORDER BY type,name').all();
  const tables = {};
  for (const { name } of db.prepare("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name").all()) {
    const statement = db.prepare('SELECT * FROM "' + name.replaceAll('"', '""') + '"'); statement.setReadBigInts(true);
    tables[name] = statement.all().map(row => Object.fromEntries(Object.entries(row).map(([key, value]) => [key, wire(value)])));
  }
  db.exec('COMMIT');
  if (!Array.isArray(tables.reports)) throw new Error('Source does not contain reports.');
  const archive = { format: 'boy-scout-legacy-v1', database, version: Number(version), integerEncoding: 'decimal-string', blobEncoding: 'base64-object', schema, tables };
  const archiveJson = stringify(archive), sourceId = createHash('sha256').update(archiveJson).digest('hex');
  await writeFile(join(output, 'archive.json'), archiveJson, { flag: 'wx' });
  const groups = new Map();
  for (const report of tables.reports) {
    const key = String(report.project_id ?? report.project);
    if (!groups.has(key)) groups.set(key, []); groups.get(key).push(report);
  }
  // Projects with no reports may still own history/settings. Export those too.
  for (const project of tables.projects ?? []) if (!groups.has(String(project.id))) groups.set(String(project.id), []);
  const manifest = { sourceId, sourceDatabase: database, schemaVersion: Number(version), archive: 'archive.json', reports: tables.reports.length, projects: [] };
  for (const [key, reports] of groups) {
    const aliases = (tables.project_paths ?? []).filter(row => String(row.project_id) === key);
    const sourcePath = aliases.find(row => String(row.is_primary) === '1')?.path ?? aliases[0]?.path ?? reports[0]?.project;
    if (!sourcePath) throw new Error('Project has no recoverable path: ' + key + '. Full archive is saved; no path was guessed.');
    const seqs = new Set(reports.map(row => String(row.sequence)));
    const proposalIds = new Set((tables.task_proposals ?? []).filter(row => seqs.has(String(row.report_sequence))).map(row => String(row.id)));
    const scoped = {};
    for (const [name, rows] of Object.entries(tables)) {
      scoped[name] = rows.filter(row => name === 'projects' ? String(row.id) === key :
        'project_id' in row ? String(row.project_id) === key :
        'report_sequence' in row ? seqs.has(String(row.report_sequence)) :
        'proposal_id' in row ? proposalIds.has(String(row.proposal_id)) :
        'local_note_id' in row ? reports.some(report => row.local_note_id === 'BSR-' + String(report.sequence).padStart(6, '0')) : false);
    }
    const items = reports.map(row => {
      const history = {};
      const taskSequences = new Set((tables.report_tasks ?? []).filter(link => String(link.report_sequence) === String(row.sequence)).map(link => String(link.task_sequence)));
      for (const [name, rows] of Object.entries(scoped)) {
        const linked = rows.filter(record => name === 'reports' ? String(record.sequence) === String(row.sequence) :
          name === 'tasks' ? taskSequences.has(String(record.sequence)) :
          'report_sequence' in record ? String(record.report_sequence) === String(row.sequence) :
          'proposal_id' in record ? (tables.task_proposals ?? []).some(proposal => String(proposal.id) === String(record.proposal_id) && String(proposal.report_sequence) === String(row.sequence)) :
          'local_note_id' in record ? record.local_note_id === 'BSR-' + String(row.sequence).padStart(6, '0') : false);
        if (linked.length) history[name] = linked;
      }
      return { id: 'BSR-' + String(row.sequence).padStart(6, '0'), sequence: Number(row.sequence), project: row.project,
        title: row.title, observation: row.observation, location: row.location ?? null, impact: row.impact ?? null,
        suggestedAction: row.suggested_action ?? null, discoveredDuring: row.discovered_during ?? null,
        status: row.status, createdAt: row.created_at, updatedAt: row.updated_at, history };
    });
    const file = 'project-' + createHash('sha256').update(key).digest('hex').slice(0, 16) + '.json';
    await writeFile(join(output, file), stringify({ sourceId: sourceId + ':' + key, sourcePath: normalize(sourcePath), items, tables: scoped }), { flag: 'wx' });
    manifest.projects.push({ legacyProjectId: key, sourcePath, aliases: aliases.map(row => row.path), reports: items.length, file });
  }
  await writeFile(join(output, 'manifest.json'), stringify(manifest), { flag: 'wx' });
  console.log(JSON.stringify({ output, sourceId, reports: manifest.reports, projects: manifest.projects.length, sourceModified: false }));
} finally { db.close(); }
