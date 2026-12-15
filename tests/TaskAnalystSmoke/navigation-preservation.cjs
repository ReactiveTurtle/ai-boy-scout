// Read-only database/API/native gates for retiring full-scan dispatch. Never resumes or converts an analysis.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
const { DatabaseSync, backup } = require('node:sqlite');
(async () => {
  assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1.');
  const [mode, taskUrl, output, activeFile] = process.argv.slice(2);
  assert.ok(['capture', 'verify'].includes(mode));
  await fs.mkdir(output, { recursive: true });
  assert.ok(Date.now() - (await fs.stat(activeFile)).mtimeMs < 60000, 'Fresh native active response required.');
  const active = JSON.parse((await fs.readFile(activeFile, 'utf8')).replace(/^\uFEFF/, '')).data;
  assert.ok(active && !Array.isArray(active));
  const url = new URL(taskUrl); assert.equal(url.hostname, '127.0.0.1');
  const api = url.origin + '/api' + url.pathname + '/analyses';
  const get = async target => { const response = await fetch(target, { cache: 'no-store', signal: AbortSignal.timeout(30000) }); assert.ok(response.ok, `${target}: ${response.status}`); return response.json(); };
  const hash = x => crypto.createHash('sha256').update(JSON.stringify(x)).digest('hex');
  const db = new DatabaseSync(path.join(process.env.LOCALAPPDATA, 'todo-graph-v2/todo-graph.db'), { readOnly: true });
  let state, counts, nativeCount;
  try {
    assert.equal(db.prepare("SELECT count(*) n FROM task_analyses WHERE ActiveTaskId IS NOT NULL OR Status IN ('Analyzing','Pausing','Queued','Capturing','ChatQueued','CreatingChat')").get().n, 0,
      'Retirement requires all analyses already inactive; this script does not stop them.');
    assert.equal(Object.values(db.prepare('PRAGMA integrity_check').get())[0], 'ok');
    const rows = db.prepare('SELECT * FROM task_analyses WHERE ProjectId=? AND TaskId=? ORDER BY Id').all(url.pathname.split('/')[2].toUpperCase(), url.pathname.split('/')[4].toUpperCase());
    assert.equal(rows.find(r => r.Id === 7).Status, 'Paused');
    const ids = rows.map(r => r.Id), allPasses = db.prepare('SELECT * FROM task_analysis_passes ORDER BY Id').all().filter(p => ids.includes(p.AnalysisId));
    const chats = new Set([...rows.map(r => r.ChatId), ...allPasses.flatMap(p => [p.ChatId, p.OutputRepairChatId])].filter(Boolean));
    const native = db.prepare('SELECT ChatId,OpenCodeSessionId FROM chats').all().filter(c => chats.has(c.ChatId)); nativeCount = native.length;
    assert.equal(native.length, chats.size); assert.ok(native.every(c => !Object.hasOwn(active, c.OpenCodeSessionId)), 'Analysis native sessions must already be inactive.');
    const original = allPasses.find(p => p.Id === 543); assert.equal(crypto.createHash('sha256').update(original.OriginalAnswer).digest('hex').toUpperCase(), '83E611AE27058329E0BF0D8407B6ED6827179F0485584B726E59B0B7C3F8E2E9');
    state = rows.map(row => { const clean = { ...row }; delete clean.Mode;
      if (mode === 'verify') assert.equal(row.Mode, 'Archive', 'Historical record must not silently become navigation.');
      return { id: row.Id, row: hash(clean), passes: hash(allPasses.filter(p => p.AnalysisId === row.Id)),
        files: hash(db.prepare('SELECT * FROM task_analysis_files WHERE AnalysisId=? ORDER BY FileId').all(row.Id)),
        receipts: hash(db.prepare('SELECT * FROM task_analysis_receipts WHERE AnalysisId=? ORDER BY Id').all(row.Id)) }; });
    counts = rows.map(r => ({ id: r.Id, status: r.Status, revision: r.Revision, notes: allPasses.filter(p => p.AnalysisId === r.Id && p.Status === 'Completed').length }));
    if (mode === 'capture') await backup(db, path.join(output, 'before-update.db'));
  } finally { db.close(); }
  for (const record of state) {
    const detail = await get(api + '/' + record.id); const notes = []; let after = null;
    do { const p = await get(api + '/' + record.id + '/notes' + (after == null ? '' : '?after=' + after)); notes.push(...p.items); after = p.nextCursor; } while (after != null);
    record.report = hash(detail.report); record.notes = hash(notes); record.gaps = hash(detail.gaps);
    if (mode === 'verify') { assert.equal(detail.canContinue, false); assert.equal(detail.canOptimize, false); assert.equal(detail.canEnableParallel, false);
      if (detail.progress) { assert.equal(detail.progress.canPause, false); assert.equal(detail.progress.canResume, false); } }
  }
  const discovery = await get(url.origin + '/api' + url.pathname.split('/tasks/')[0] + '/application');
  const runtimes = await Promise.all(discovery.tasks.map(t => get(url.origin + t.statusUrl)));
  assert.ok(runtimes.every(r => !r.canStop && !r.services.some(s => s.processIds?.length || ['Running','Starting','WaitingForLaunch'].includes(s.state))), 'Runtime inactive; none stopped here.');
  const baseline = path.join(output, 'before.json');
  if (mode === 'capture') await fs.writeFile(baseline, JSON.stringify(state, null, 2), { flag: 'wx' });
  else assert.deepEqual(state, JSON.parse(await fs.readFile(baseline, 'utf8')), 'All historical SQL rows, passes, files, receipts, reports and API notes unchanged.');
  const result = { status: 'PASS', mode, checkedAt: new Date().toISOString(), nativeCount, analyses: counts, liveWrites: 0 };
  await fs.writeFile(path.join(output, `${mode}-result.json`), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result));
})().catch(e => { console.error(e); process.exitCode = 1; });
