// Read-only installed-host check; the isolated .NET smoke exercises recovery itself.
const fs = require('node:fs/promises');
const path = require('node:path');
const crypto = require('node:crypto');

async function main() {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
  const [mode, taskUrl, output] = process.argv.slice(2);
  if (!['capture', 'verify'].includes(mode) || !taskUrl || !output) throw new Error('capture|verify <task-url> <output-directory>');
  const url = new URL(taskUrl);
  const api = new URL(`/api${url.pathname.replace(/\/$/, '')}/analyses`, url.origin);
  async function get(target, json = true) {
    const response = await fetch(target, { signal: AbortSignal.timeout(15000), cache: 'no-store' });
    if (!response.ok) throw new Error(`GET ${target}: ${response.status}`);
    return json ? response.json() : response.text();
  }
  await fs.mkdir(output, { recursive: true });
  const digest = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
  function immutableDetail(detail) {
    // Additive API metadata is not a rewrite of historical reports or receipts.
    if (!detail.analysis.cumulative) {
      delete detail.analysis.cumulative; delete detail.analysis.projectionVersion; delete detail.analysis.revision; delete detail.analysis.pauseReason; delete detail.progress; delete detail.canOptimize;
      for (const file of detail.files) { delete file.projectionCharacters; delete file.projectionSha256; delete file.analysisThrough; }
    }
    return detail;
  }
  const beforeFile = path.join(output, 'before.json');
  if (mode === 'capture') {
    const list = await get(api);
    const analyses = [];
    for (const item of list.items.filter(item => ['Partial', 'Completed', 'Failed'].includes(item.status))) {
      const detail = await get(`${api}/${item.id}`);
      analyses.push({ id: item.id, hash: digest(immutableDetail(detail)), status: item.status, snapshotId: item.snapshotId });
    }
    if (!analyses.length) throw new Error('No terminal analysis to preserve.');
    await fs.writeFile(beforeFile, JSON.stringify({ taskUrl, capturedAt: new Date().toISOString(), analyses }, null, 2));
    console.log(`Captured ${analyses.length} immutable historical analyses: ${beforeFile}`);
    return;
  }
  const before = JSON.parse(await fs.readFile(beforeFile, 'utf8'));
  if (before.taskUrl !== taskUrl) throw new Error('Snapshot belongs to another task.');
  if ((await get(new URL('/api/health', url.origin))).status !== 'ok') throw new Error('API is not ready.');
  if (!(await get(new URL('/', url.origin), false)).includes('<html')) throw new Error('UI is not served.');
  for (const item of before.analyses) {
    if (digest(immutableDetail(await get(`${api}/${item.id}`))) !== item.hash) throw new Error(`Historical analysis #${item.id} changed.`);
  }
  const result = { status: 'PASS', checkedAt: new Date().toISOString(), taskUrl,
    apiReady: true, uiReady: true, immutableAnalyses: before.analyses.map(item => item.id),
    writesToHost: 0, liveModelAnalysisStarted: false,
    limitation: 'Recovery is exercised separately against the installed assembly hashes with a controlled native/model adapter.' };
  await fs.writeFile(path.join(output, 'installed-result.json'), JSON.stringify(result, null, 2));
  console.log(JSON.stringify(result, null, 2));
}
main().catch(error => { console.error(error); process.exitCode = 1; });
