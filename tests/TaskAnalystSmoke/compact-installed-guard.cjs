// GET-only preservation/preflight for an explicitly paused analysis. Never dispatch a live model.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');

(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const [mode, taskUrl, idText, output] = process.argv.slice(2);
  if (!['capture', 'verify'].includes(mode) || !output) throw new Error('capture|verify <task-url> <paused-analysis-id> <output-directory>');
  const url = new URL(taskUrl), id = Number(idText), api = url.origin + '/api' + url.pathname + '/analyses';
  assert.ok(url.hostname === '127.0.0.1' && Number.isSafeInteger(id));
  async function get(target) {
    const response = await fetch(target, { signal: AbortSignal.timeout(20000), cache: 'no-store' });
    if (!response.ok) throw new Error(`GET failed (${response.status}): ${target}`);
    return response.json();
  }
  const digest = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
  const detail = await get(`${api}/${id}`), notes = [];
  assert.equal(detail.analysis.status, 'Paused'); assert.equal(detail.continuationId, null);
  let after = null;
  do {
    const page = await get(`${api}/${id}/notes${after == null ? '' : '?after=' + after}`);
    notes.push(...page.items); after = page.nextCursor;
  } while (after != null);
  const analysis = { ...detail.analysis }; delete analysis.projectionVersion;
  const list = await get(api);
  const state = { taskUrl, id, analysisSha256: digest(analysis), reportSha256: digest(detail.report),
    filesSha256: digest(detail.files), notesSha256: digest(notes), noteCount: notes.length,
    ids: list.items.map(x => x.id), processedCharacters: detail.progress.processedCharacters, budgetPasses: detail.progress.budgetPasses,
    projectionVersion: detail.analysis.projectionVersion ?? 1 };
  const projectApi = url.origin + '/api' + url.pathname.split('/tasks/')[0];
  const discovery = await get(projectApi + '/application');
  const runtime = await Promise.all(discovery.tasks.map(async task => {
    const status = await get(url.origin + task.statusUrl);
    return { taskId: task.taskId, canStop: status.canStop,
      activeServices: status.services.filter(service => service.processIds?.length || ['Running', 'Starting', 'WaitingForLaunch'].includes(service.state)).length };
  }));
  assert.ok(runtime.every(task => !task.canStop && task.activeServices === 0), 'Runtime must be inactive; this check never stops it.');
  await fs.mkdir(output, { recursive: true });
  const baseline = path.join(output, 'paused-before.json');
  if (mode === 'capture') await fs.writeFile(baseline, JSON.stringify(state, null, 2), { flag: 'wx' });
  else {
    const before = JSON.parse(await fs.readFile(baseline, 'utf8')); before.projectionVersion ??= 1;
    assert.deepEqual(state, before, 'Paused analysis/report/files/ALL notes and analysis IDs remain unchanged.');
    assert.equal(detail.canOptimize, true);
  }
  const result = { status: 'PASS', mode, checkedAt: new Date().toISOString(), id, noteCount: notes.length,
    runtimeTasksChecked: runtime.length, active: [], writesToHost: 0, liveModelStarted: false, successorCreated: false };
  await fs.writeFile(path.join(output, `paused-${mode}-result.json`), JSON.stringify(result, null, 2));
  console.log(JSON.stringify(result));
})().catch(error => { console.error(error); process.exitCode = 1; });
