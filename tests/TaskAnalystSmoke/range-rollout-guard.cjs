// Read-only preservation gate. Native active response must be freshly captured with `opencode api get /api/session/active`.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');
const { DatabaseSync, backup } = require('node:sqlite');
(async () => {
  assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Use invoke-verify.ps1.');
  const [mode, taskUrl, output, activeFile] = process.argv.slice(2);
  assert.ok(['capture', 'verify', 'verify-enabled'].includes(mode) && activeFile);
  await fs.mkdir(output, { recursive: true });
  const url = new URL(taskUrl); assert.equal(url.hostname, '127.0.0.1');
  const api = url.origin + '/api' + url.pathname + '/analyses';
  const get = async target => { const r = await fetch(target, { signal: AbortSignal.timeout(30000), cache: 'no-store' }); assert.ok(r.ok, `GET ${target}: ${r.status}`); return r.json(); };
  const hash = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
  const activeStat = await fs.stat(activeFile); assert.ok(Date.now() - activeStat.mtimeMs < 60000, 'Native active preflight is fresh.');
  const active = JSON.parse((await fs.readFile(activeFile, 'utf8')).replace(/^\uFEFF/, '')).data;
  assert.ok(active && !Array.isArray(active));
  const db = new DatabaseSync(path.join(process.env.LOCALAPPDATA, 'todo-graph-v2/todo-graph.db'), { readOnly: true });
  let rows, passes, native, integrity;
  try {
    rows = db.prepare('SELECT * FROM task_analyses WHERE ProjectId=? AND TaskId=? ORDER BY Id').all(
      url.pathname.split('/')[2].toUpperCase(), url.pathname.split('/')[4].toUpperCase());
    assert.ok(rows.length >= 7 && rows.every(r => ['Paused', 'Completed', 'Partial', 'Failed'].includes(r.Status)));
    passes = db.prepare('SELECT p.* FROM task_analysis_passes p JOIN task_analyses a ON a.Id=p.AnalysisId WHERE a.ProjectId=? AND a.TaskId=? ORDER BY p.Id').all(rows[0].ProjectId, rows[0].TaskId);
    const chatIds = new Set([...rows.map(r => r.ChatId), ...passes.flatMap(p => [p.ChatId, p.OutputRepairChatId])].filter(Boolean));
    native = db.prepare('SELECT ChatId, OpenCodeSessionId FROM chats').all().filter(c => chatIds.has(c.ChatId));
    assert.equal(native.length, chatIds.size, 'Every relevant chat is registered, none guessed.');
    assert.ok(native.every(c => !Object.hasOwn(active, c.OpenCodeSessionId)), 'All analysis root/review/repair chats are native inactive.');
    assert.ok(rows.every(r => r.ActiveTaskId === null && r.LeaseUntil <= Date.now()), 'No active host owner.');
    assert.ok(passes.filter(p => p.AnalysisId === 7).every(p => p.Status !== 'CreatingChat' && p.Status !== 'OutcomeUnknown'), 'No ambiguous creation/outcome.');
    integrity = db.prepare('PRAGMA integrity_check').get(); assert.equal(Object.values(integrity)[0], 'ok');
    if (mode === 'capture') {
      const destination = path.join(output, 'before-update.db');
      await fs.access(destination).then(() => { throw new Error('Do not overwrite a previous backup.'); }, error => { if (error.code !== 'ENOENT') throw error; });
      await backup(db, destination);
      const saved = new DatabaseSync(destination, { readOnly: true });
      try { assert.equal(Object.values(saved.prepare('PRAGMA integrity_check').get())[0], 'ok'); } finally { saved.close(); }
    }
  } finally { db.close(); }
  const analyses = [];
  for (const row of rows) {
    const detail = await get(api + '/' + row.Id), notes = []; let after = null;
    assert.equal(detail.analysis.status, row.Status);
    do { const page = await get(api + '/' + row.Id + '/notes' + (after == null ? '' : '?after=' + after)); notes.push(...page.items); after = page.nextCursor; } while (after != null);
    const cleanRow = { ...row }; for (const key of ['ExecutionVersion', 'ConcurrencyLimit', 'ExecutionEpoch']) delete cleanRow[key];
    if (mode === 'verify-enabled' && row.Id === 7) for (const key of ['Revision', 'ControlRequestId', 'ControlAction']) delete cleanRow[key];
    const normalizedNotes = notes.map(n => { const copy = { ...n }; delete copy.completionSequence; return copy; });
    analyses.push({ id: row.Id, row: cleanRow, report: hash(detail.report), files: hash(detail.files), notes: hash(normalizedNotes),
      passes: hash(passes.filter(p => p.AnalysisId === row.Id)), noteCount: notes.length, budget: detail.progress?.budgetPasses ?? row.BudgetPasses, processed: detail.progress?.processedCharacters ?? null });
    if (row.Id === 7) {
      assert.equal(detail.analysis.status, 'Paused');
      if (mode === 'verify') { assert.equal(detail.analysis.executionVersion, 1); assert.equal(detail.canEnableParallel, true); }
      if (mode === 'verify-enabled') {
        assert.equal(detail.analysis.executionVersion, 2);
        const accepted = []; let cursor = 0;
        do { const page = await get(api + '/7/notes?afterCompletion=' + cursor); accepted.push(...page.items); cursor = page.nextCompletionCursor; } while (cursor != null);
        assert.equal(new Set(accepted.map(n => n.id)).size, notes.length);
        assert.equal(hash(accepted.map(n => { const v = { ...n }; delete v.completionSequence; return v; }).sort((a, b) => a.id - b.id)), hash(normalizedNotes));
      }
    }
  }
  const original = passes.find(p => p.Id === 543 && p.AnalysisId === 7);
  assert.ok(original?.OriginalAnswer && original.OutputRepairState === 'Completed');
  assert.equal(crypto.createHash('sha256').update(original.OriginalAnswer).digest('hex').toUpperCase(), '83E611AE27058329E0BF0D8407B6ED6827179F0485584B726E59B0B7C3F8E2E9');
  const discovery = await get(url.origin + '/api' + url.pathname.split('/tasks/')[0] + '/application');
  const runtimes = await Promise.all(discovery.tasks.map(t => get(url.origin + t.statusUrl)));
  assert.ok(runtimes.every(r => !r.canStop && !r.services.some(s => s.processIds?.length || ['Running', 'Starting', 'WaitingForLaunch'].includes(s.state))), 'Application runtimes are inactive; none stopped here.');
  await fs.mkdir(output, { recursive: true }); const baseline = path.join(output, 'range-before.json');
  if (mode === 'capture') await fs.writeFile(baseline, JSON.stringify({ analyses }, null, 2), { flag: 'wx' });
  else {
    const before = JSON.parse(await fs.readFile(baseline, 'utf8'));
    if (mode === 'verify-enabled') for (const item of before.analyses.filter(a => a.id === 7)) for (const key of ['Revision', 'ControlRequestId', 'ControlAction']) delete item.row[key];
    assert.deepEqual({ analyses }, before, 'All old records/notes/inputs/originals/files/coverage/budget remain unchanged.');
  }
  const result = { status: 'PASS', mode, checkedAt: new Date().toISOString(), nativeChatsInactive: native.length, analyses: analyses.map(a => ({ id: a.id, notes: a.noteCount, processed: a.processed, budget: a.budget })), integrity, hostWrites: 0 };
  await fs.writeFile(path.join(output, `range-${mode}-result.json`), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result));
})().catch(error => { console.error(error); process.exitCode = 1; });
