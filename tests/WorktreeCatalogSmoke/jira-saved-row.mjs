import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.argv[2]);
await mkdir(output);
const origin = 'http://127.0.0.1:5207';
const project = '37db93da-0111-4b8f-ba22-db7b003d91bb';
const key = 'TRAVELLINE-35160';
const read = async path => {
  const response = await fetch(origin + path, { signal: AbortSignal.timeout(7000) });
  assert.equal(response.status, 200, path);
  return response.json();
};
const slot = '.row-tags tg-contribution-slot[slot-name="repository.row-tags"]';
const samePath = (a, b) => a.replaceAll('/', '\\').replace(/\\+$/, '').toLowerCase() ===
  b.replaceAll('/', '\\').replace(/\\+$/, '').toLowerCase();
const result = { project, key, mode: 'live', outcome: 'FAIL', blockedWrites: [], screenshots: [] };
let owned, page, positiveRow;
try {
  const tags = await read(`/api/plugins/tasks/projects/${project}/jira/worktree-tags`);
  assert.equal(tags.projectId, project);
  const saved = tags.links.filter(link => link.key === key);
  assert.equal(saved.length, 1, 'Expected one real saved Jira pair');
  const [link] = saved;
  const jira = new URL(link.url);
  assert.equal(jira.protocol, 'https:');
  assert.equal(jira.username + jira.password + jira.search + jira.hash, '');
  assert.ok(jira.pathname.endsWith(`/browse/${key}`));
  const catalog = await read(`/api/plugins/git-worktrees/projects/${project}/catalog`);
  const rows = catalog.snapshot.worktrees.filter(row => row.exists && !row.prunable);
  const exact = rows.filter(row => samePath(row.path, link.directory) && row.branch === link.branch);
  assert.equal(exact.length, 1, 'Saved path and branch must identify one live row');
  result.savedRow = { branch: link.branch, path: exact[0].path };
  const negative = rows.find(row => row.branch && row.branch !== link.branch &&
    rows.filter(other => other.branch === row.branch).length === 1 &&
    !tags.links.some(other => samePath(other.directory, row.path) && other.branch === row.branch));

  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ??
    'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'));
  if (process.argv[3] === '--resume-owned-r2') {
    const profile = resolve('artifacts/ITR-044-jira-live-5abee6d2-r2/normal-chrome-profile');
    const [port, path] = (await readFile(join(profile, 'DevToolsActivePort'), 'utf8')).trim().split(/\r?\n/);
    assert.ok(/^\d{1,5}$/.test(port) && Number(port) > 0 && Number(port) < 65536);
    assert.match(path, /^\/devtools\/browser\/[\da-f-]{36}$/i);
    const version = await fetch(`http://127.0.0.1:${port}/json/version`, { signal: AbortSignal.timeout(3000) }).then(r => r.json());
    assert.match(version.Browser, /^Chrome\//);
    assert.equal(version.webSocketDebuggerUrl, `ws://127.0.0.1:${port}${path}`);
    const browser = await chromium.connectOverCDP(version.webSocketDebuggerUrl);
    owned = { browser, close: async () => {
      try { await (await browser.newBrowserCDPSession()).send('Browser.close'); }
      finally { await browser.close(); }
    } };
  } else owned = await launchChrome(chromium, output, { startupTimeout: 45000 });
  const context = await owned.browser.newContext({ viewport: null, serviceWorkers: 'block' });
  await context.route('**/*', route => {
    const request = route.request();
    const url = new URL(request.url());
    if (url.origin !== origin) return route.abort();
    if (['GET', 'HEAD', 'OPTIONS'].includes(request.method())) return route.continue();
    result.blockedWrites.push(`${request.method()} ${url.pathname}`);
    return route.abort();
  });
  page = await context.newPage();
  if (process.env.ITR044_DIAGNOSTIC === '1') {
    result.network = [];
    const interesting = path => /\/api\/(?:plugin-catalog(?:\/tasks)?$|plugins\/(?:projects\/|(?:tasks|git-worktrees)\/(?:assets\/ui\/main\.js|projects\/.*(?:worktree-tags|catalog)$)))/.test(path);
    page.on('request', request => {
      const url = new URL(request.url());
      if (interesting(url.pathname)) result.network.push({ request: url.pathname, version: url.searchParams.get('v') });
    });
    page.on('response', async response => {
      const path = new URL(response.url()).pathname;
      if (!interesting(path)) return;
      const evidence = { response: path, status: response.status() };
      result.network.push(evidence);
      try {
        if (path.endsWith('/worktree-tags')) evidence.links = (await response.json()).links?.length;
        if (path.includes('/plugins/projects/')) evidence.plugins = (await response.json()).plugins?.filter(p => ['tasks', 'git-worktrees'].includes(p.id)).map(({ id, enabled, version }) => ({ id, enabled, version }));
      } catch { }
    });
    page.on('requestfailed', request => {
      const path = new URL(request.url()).pathname;
      if (interesting(path)) result.network.push({ failure: path, reason: request.failure()?.errorText });
    });
  }
  page.setDefaultTimeout(15000);
  await page.goto(`${origin}/projects/${project}`, { waitUntil: 'domcontentloaded', timeout: 20000 });
  const cards = page.locator('tg-worktree-catalog .worktree-card');
  const rowFor = branch => cards.filter({ has: page.getByRole('button', { name: `Копировать ветку ${branch}`, exact: true }) });
  positiveRow = rowFor(link.branch);
  await positiveRow.waitFor({ state: 'visible' });
  assert.equal(await positiveRow.count(), 1);
  const anchor = positiveRow.locator(slot).getByRole('link', { name: `Jira · ${key}`, exact: true });
  await anchor.waitFor({ state: 'visible' });
  assert.equal(await anchor.count(), 1);
  assert.ok((await anchor.getAttribute('href')) === link.url, 'Anchor href differs from the saved owner URL');
  result.exactAnchor = true;
  if (negative) {
    const row = rowFor(negative.branch);
    result.unlinkedRow = { path: negative.path, branch: negative.branch, status: 'awaiting-render' };
    await row.waitFor({ state: 'visible' });
    assert.equal(await row.count(), 1, 'Expected one displayed candidate for the unlinked branch');
    const contribution = await row.locator(slot).locator('tg-jira-worktree-tags').elementHandle({ timeout: 15000 });
    const ready = await page.waitForFunction(({ tag, path, branch, project }) => {
      const normalize = value => value?.replaceAll('\\', '/').replace(/\/+$/, '').replace(/[A-Z]/g, c => c.toLowerCase());
      const context = tag.context;
      const { directory, tree, projectId, active } = context ?? {};
      if (!tag.isConnected || projectId !== project || active === false || tree?.exists !== true ||
          tree.path !== directory || normalize(directory) !== normalize(path) || tree.branch !== branch) return false;
      const entry = tag.entry, snapshot = entry?.snapshot;
      const address = tag.address?.();
      // Check the component's accepted snapshot and settled render in the same synchronous poll.
      if (entry?.project !== project || address?.scope !== entry.scope || !snapshot || !entry.rows.has(tag) ||
          !(entry.validUntil > performance.now()) ||
          !tag.hasUpdated || tag.isUpdatePending || !tag.shadowRoot) return false;
      const indexedPath = snapshot.windows ? normalize(directory) : directory.replace(/\/+$/, '') || '/';
      return { snapshotHasLink: Boolean(snapshot.links.get(indexedPath)?.get(branch)?.size),
        jiraLinks: tag.shadowRoot.querySelectorAll('a[href]').length };
    }, { tag: contribution, path: negative.path, branch: negative.branch, project }, { timeout: 15000 });
    const rendered = await ready.jsonValue();
    await ready.dispose();
    await contribution.dispose();
    Object.assign(result.unlinkedRow, { status: 'rendered', ...rendered });
    assert.equal(rendered.snapshotHasLink, false, 'The browser owner snapshot no longer identifies this row as unlinked');
    assert.equal(rendered.jiraLinks, 0, 'Rendered Jira links on a confirmed unlinked row');
    Object.assign(result.unlinkedRow, { status: 'verified', jiraLinks: 0 });
  } else result.unlinkedRow = { status: 'unverified', reason: 'No distinct eligible unlinked row in the catalog' };
  await anchor.scrollIntoViewIfNeeded();
  const full = join(output, 'live-worktree-jira.png');
  await page.screenshot({ path: full });
  result.screenshots.push(full);
  const detail = join(output, 'live-worktree-jira-row.png');
  await positiveRow.screenshot({ path: detail });
  result.screenshots.push(detail);
  result.outcome = negative ? 'PASS' : 'UNVERIFIED';
} catch (error) {
  result.error = error.message;
  if (page) {
    if (result.network && await positiveRow?.count() === 1) {
      result.dom = await positiveRow.evaluate((row, expected) => {
        const find = (root, selector) => root?.querySelector(selector) ??
          [...root?.querySelectorAll('*') ?? []].map(node => node.shadowRoot && find(node.shadowRoot, selector)).find(Boolean);
        const slot = find(row, 'tg-contribution-slot[slot-name="repository.row-tags"]');
        const tag = find(slot?.shadowRoot ?? slot, 'tg-jira-worktree-tags') ?? find(slot, 'tg-jira-worktree-tags');
        const context = slot?.context, name = 'tg-contribution-slot', ctor = customElements.get(name);
        const source = ctor?.toString() ?? '';
        return { slotFound: Boolean(slot), slotRegistered: Boolean(ctor), slotUpgraded: slot?.constructor === ctor,
          optionalMarkerInConstructor: source.includes('optionalInformation'), prototype: ctor && Object.getOwnPropertyNames(ctor.prototype),
          tagRegistered: Boolean(customElements.get('tg-jira-worktree-tags')), tagMounted: Boolean(tag),
          anchorTexts: [...tag?.shadowRoot?.querySelectorAll('a') ?? []].map(a => a.textContent.trim()),
          context: context && { projectId: context.projectId, active: context.active, observed: context.worktreeObservedAt,
            ageMs: Number.isFinite(Date.parse(context.worktreeObservedAt)) ? Date.now() - Date.parse(context.worktreeObservedAt) : null,
            directoryMatches: context.directory?.toLowerCase() === expected.path.toLowerCase(), treePathMatches: context.tree?.path === context.directory,
            branchMatches: context.tree?.branch === expected.branch, exists: context.tree?.exists, available: context.tree?.available },
          slotText: (slot?.shadowRoot?.textContent ?? '').replace(/\s+/g, ' ').trim().slice(0, 180) };
      }, result.savedRow).catch(error => ({ probeError: error.message }));
    }
    const path = join(output, 'live-failure.png');
    try { if (await positiveRow?.count() === 1) await positiveRow.scrollIntoViewIfNeeded({ timeout: 2000 }); } catch { }
    try { await page.screenshot({ path, timeout: 5000 }); result.screenshots.push(path); } catch { }
  }
  throw error;
} finally {
  await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
  console.log(JSON.stringify(result));
  await owned?.close();
}
