import assert from 'node:assert/strict';
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const baseline = JSON.parse(await readFile(resolve(process.env.DIFF_PROFILE_BASELINE ?? 'artifacts/plugin-workflow/loading-before/timing.json'), 'utf8'));
const project = baseline.projectId, directory = baseline.directory;
const output = resolve(process.env.DIFF_CONTENTION_OUTPUT ?? 'artifacts/plugin-workflow/loading-contention');
await mkdir(output, { recursive: true });
const result = { project, directory, cases: [], errors: [], writes: [] };
const save = () => writeFile(join(output, 'timing.json'), JSON.stringify(result, null, 2));
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const conditions = process.env.DIFF_CONTENTION_NORMAL_ONLY === '1' ? [[]] : [[], ['commit'], ['counts'], ['commit', 'counts']];
const paths = { commit: `/api/plugins/git-commit/projects/${project}/state`, counts: `/api/plugins/git-commit/projects/${project}/push-counts` };
function identity(snapshot) {
  return { state: snapshot.state, version: snapshot.version, files: snapshot.files.length,
    digest: createHash('sha256').update(JSON.stringify(snapshot.files)).digest('hex') };
}
try {
  for (let round = 0; round < 3; round++) {
    for (let step = 0; step < conditions.length; step++) {
      const heldNames = conditions[(step + round) % conditions.length], context = await browser.newContext({ viewport: null });
      let release;
      const gate = new Promise(resolve => { release = resolve; });
      const item = { round, condition: heldNames.join('+') || 'normal', requests: [], held: [] };
      const page = await context.newPage(); page.setDefaultTimeout(90000);
      const starts = new Map(), origin = performance.now();
      page.on('pageerror', error => result.errors.push(error.message));
      page.on('request', request => { if (request.url().includes('/api/')) starts.set(request, performance.now()); });
      page.on('requestfinished', request => { if (starts.has(request)) item.requests.push({ path: new URL(request.url()).pathname,
        startMs: starts.get(request) - origin, ms: performance.now() - starts.get(request) }); });
      await context.route('**/*', async route => {
        const request = route.request(), url = new URL(request.url());
        if (!['127.0.0.1', 'localhost', '[::1]'].includes(url.hostname)) return route.abort();
        const lineSources = request.method() === 'POST' && url.pathname === `/api/plugins/git-changes/projects/${project}/line-sources` && request.postDataJSON()?.directory === directory;
        if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method()) && !lineSources) { result.writes.push(url.pathname); return route.abort(); }
        const name = heldNames.find(name => url.pathname === paths[name] && url.searchParams.get('directory') === directory);
        if (name) { item.held.push(name); await gate; }
        return route.continue();
      });
      try {
        await page.goto(`${base}/projects/${project}/worktree?${new URLSearchParams({ directory, tab: 'changes' })}`);
        await page.waitForFunction(() => !!document.querySelector('tg-git-changes')?.shadowRoot?.querySelector('[data-code-row]'));
        item.firstCodeMs = performance.now() - origin;
        await page.waitForFunction(() => { const node = document.querySelector('tg-git-changes'); return node?.state && node.parentState && !node.loading && !node.parentLoading; });
        item.diffReadyMs = performance.now() - origin;
        const snapshots = await page.locator('tg-git-changes').evaluate(node => ({ staged: node.state.staged, unstaged: node.state.unstaged, parent: node.parentState, error: node.error, stale: node.stale }));
        assert(!snapshots.error && !snapshots.stale, 'Primary Diff must be current and usable');
        item.identity = Object.fromEntries(['staged', 'unstaged', 'parent'].map(key => [key, identity(snapshots[key])]));
        assert(Object.values(item.identity).every(snapshot => snapshot.state === 'Ready'));
        if (result.cases.length) assert.deepEqual(item.identity, result.cases[0].identity, 'Do not compare different snapshots');
        for (const name of heldNames) assert(item.held.includes(name), `Expected ${name} to be held before primary Diff became ready`);
        if (round === 0) await page.screenshot({ path: join(output, item.condition + '.png'), fullPage: true });
      } finally { release(); }
      // Complete the actual auxiliary reads before starting the next controlled condition.
      await page.waitForFunction(() => { const node = document.querySelector('tg-git-commit'), push = node?.shadowRoot?.querySelector('tg-git-push');
        return node?.state && !node.loading && push?.counts && !push.countsLoading; });
      item.allReadyMs = performance.now() - origin;
      result.cases.push(item); await save();
      console.log(JSON.stringify({ round, condition: item.condition, firstCodeMs: item.firstCodeMs, diffReadyMs: item.diffReadyMs, allReadyMs: item.allReadyMs }));
      await context.close();
    }
  }
  const median = values => values.slice().sort((a, b) => a - b)[Math.floor(values.length / 2)];
  result.summary = Object.fromEntries(conditions.map(names => names.join('+') || 'normal').map(condition => {
    const cases = result.cases.filter(item => item.condition === condition);
    return [condition, { firstCodeMs: median(cases.map(item => item.firstCodeMs)), diffReadyMs: median(cases.map(item => item.diffReadyMs)), allReadyMs: median(cases.map(item => item.allReadyMs)),
      countsMs: median(cases.map(item => item.requests.find(request => request.path === paths.counts)?.ms ?? NaN)) }];
  }));
  if (process.env.DIFF_CONTENTION_BASELINE) {
    const before = JSON.parse(await readFile(resolve(process.env.DIFF_CONTENTION_BASELINE), 'utf8'));
    assert.equal(result.project, before.project); assert.equal(result.directory, before.directory);
    for (const item of result.cases) assert.deepEqual(item.identity, before.cases[0].identity, 'Do not compare a different content snapshot');
    result.comparison = Object.fromEntries(['firstCodeMs', 'diffReadyMs', 'allReadyMs'].map(metric => [metric, {
      before: before.summary.normal[metric], after: result.summary.normal[metric],
      reductionPercent: 100 * (before.summary.normal[metric] - result.summary.normal[metric]) / before.summary.normal[metric],
    }]));
    const beforeCounts = median(before.cases.filter(item => item.condition === 'normal').map(item => item.requests.find(request => request.path === paths.counts).ms));
    result.comparison.countsMs = { before: beforeCounts, after: result.summary.normal.countsMs,
      reductionPercent: 100 * (beforeCounts - result.summary.normal.countsMs) / beforeCounts };
    console.log('COMPARISON', JSON.stringify(result.comparison));
  }
  assert.deepEqual(result.errors, []); assert.deepEqual(result.writes, []);
  console.log('SUMMARY', JSON.stringify(result.summary));
} catch (error) { result.failure = String(error); throw error; }
finally { await save(); await browser.close(); }
