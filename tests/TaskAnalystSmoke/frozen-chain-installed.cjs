// GET-only fingerprints of ALL stopped/terminal analyses and ALL their notes, not computed ETA/capability metadata.
const fs = require('node:fs/promises');
const path = require('node:path');
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
(async () => {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
  const [mode, taskUrl, output] = process.argv.slice(2);
  if (!['capture', 'verify'].includes(mode) || !output) throw new Error('capture|verify <task-url> <output-directory>');
  const url = new URL(taskUrl); assert.equal(url.hostname, '127.0.0.1');
  const api = url.origin + '/api' + url.pathname + '/analyses';
  async function get(target) {
    const r = await fetch(target, { cache: 'no-store', signal: AbortSignal.timeout(20000) });
    if (!r.ok) throw new Error(`GET ${target}: ${r.status}`); return r.json();
  }
  const rows = []; let before = null;
  do { const page = await get(api + (before == null ? '' : '?before=' + before)); rows.push(...page.items); before = page.nextCursor; } while (before != null);
  assert.ok(rows.every(row => ['Paused', 'Partial', 'Completed', 'Failed'].includes(row.status)), 'Freeze only inactive analyses; never pause them here.');
  const analyses = [];
  for (const row of rows) {
    const detail = await get(api + '/' + row.id), notes = []; let after = null;
    assert.equal(detail.analysis.status, row.status);
    do { const page = await get(api + '/' + row.id + '/notes' + (after == null ? '' : '?after=' + after)); notes.push(...page.items); after = page.nextCursor; } while (after != null);
    const value = { analysis: detail.analysis, report: detail.report, files: detail.files, notes, gaps: detail.gaps };
    analyses.push({ id: row.id, status: row.status, noteCount: notes.length,
      sha256: crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex') });
  }
  await fs.mkdir(output, { recursive: true }); const baseline = path.join(output, 'frozen-chain-before.json');
  const state = { taskUrl, analyses };
  if (mode === 'capture') await fs.writeFile(baseline, JSON.stringify(state, null, 2), { flag: 'wx' });
  else assert.deepEqual(state, JSON.parse(await fs.readFile(baseline, 'utf8')), 'Every original analysis/report/file/ALL notes/gaps remains unchanged.');
  const result = { status: 'PASS', mode, checkedAt: new Date().toISOString(), analyses: analyses.map(({ id, status, noteCount }) => ({ id, status, noteCount })), writesToHost: 0 };
  await fs.writeFile(path.join(output, `frozen-chain-${mode}-result.json`), JSON.stringify(result, null, 2)); console.log(JSON.stringify(result));
})().catch(error => { console.error(error); process.exitCode = 1; });
