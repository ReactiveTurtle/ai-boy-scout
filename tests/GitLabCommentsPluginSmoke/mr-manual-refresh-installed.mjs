import assert from 'node:assert/strict';
import { mkdir } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const session = process.env.BOY_SCOUT_VERIFY_SESSION;
if (!session) throw new Error('Use invoke-verify.ps1');
const args = process.argv.slice(2);
const refresh = args[0] === '--refresh';
if (refresh) args.shift();
assert.ok(args.length <= 1 && !args[0]?.startsWith('--'), 'Usage: [--refresh] [branch or unique branch fragment]');
const preferredBranch = args[0] ?? 'TRAVELLINE-35308';
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ??
  resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const project = '37db93da-0111-4b8f-ba22-db7b003d91bb'; // ServiceManagement
const base = 'http://127.0.0.1:5207';
const pluginApi = `${base}/api/plugins/gitlab-mr-search`;
const tagsUrl = `${pluginApi}/projects/${project}/tags`;
const refreshUrl = `${tagsUrl}/refresh`;
const out = resolve('artifacts/gitlab-comments', session);
await mkdir(out, { recursive: true });

const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
let releasePost;
const postGate = new Promise(resolve => { releasePost = resolve; });
let armed = false;
try {
  const page = await browser.newPage({ viewport: null });
  page.setDefaultTimeout(30_000);
  const posts = [];
  let selected;
  await page.route(`${pluginApi}/**`, async route => {
    const request = route.request();
    if (request.method() !== 'POST') return route.continue();
    const url = new URL(request.url());
    posts.push(request.url());
    // Nothing implicit, misaddressed or duplicated is allowed to reach the installed server.
    if (!armed || posts.length !== 1 || url.origin + url.pathname !== refreshUrl || url.searchParams.size !== 2 ||
        url.searchParams.get('directory') !== selected.path || url.searchParams.get('branch') !== selected.branch) return route.abort();
    await postGate;
    return route.continue();
  });

  await page.goto(`${base}/projects/${project}`, { waitUntil: 'commit' });
  const worktrees = page.locator('tg-worktree-catalog');
  const tags = worktrees.locator('article[data-tree] tg-gitlab-mr-tag');
  const readyButtons = tags.locator('button:enabled[aria-label^="Обновить MR: "]');
  await readyButtons.nth(1).waitFor({ timeout: 90_000 });
  const addresses = () => tags.evaluateAll(elements => elements.map(el => el.context?.tree)
    .filter(tree => tree?.available && !tree.missingConfirmed && tree.path && tree.branch)
    .map(({ path, branch }) => ({ path, branch })));
  const all = await addresses();
  await worktrees.getByRole('searchbox', { name: 'Поиск worktree' }).fill(preferredBranch);
  await readyButtons.first().waitFor();
  const matching = (await addresses()).filter(({ branch }) => branch.toLowerCase().includes(preferredBranch.toLowerCase()));
  const exact = matching.filter(({ branch }) => branch === preferredBranch);
  const candidates = exact.length ? exact : matching;
  assert.equal(candidates.length, 1, `Select one worktree with a unique branch; found ${candidates.length} for ${preferredBranch}`);
  [selected] = candidates;
  const neighbor = all.find(tree => tree.path !== selected.path);
  assert.ok(neighbor, 'A second worktree must be present in the real catalog');
  const row = worktrees.locator(`article[data-tree=${JSON.stringify(selected.path)}] tg-gitlab-mr-tag`);
  const button = row.getByRole('button');
  await button.waitFor();
  assert.equal(await button.getAttribute('type'), 'button');
  assert.equal(await button.getAttribute('aria-label'), `Обновить MR: ${selected.branch}, ${selected.path}`);
  assert.ok(await button.isEnabled());
  await button.focus();
  await page.keyboard.press('Tab');
  await page.keyboard.press('Shift+Tab');
  assert.ok(await button.evaluate(el => el.matches(':focus-visible')), 'The selected row button has visible keyboard focus');
  await page.screenshot({ path: resolve(out, 'ready.png') });
  assert.equal(posts.length, 0, 'Opening and filtering two catalog rows must not POST');
  if (!refresh) {
    console.log(`Captured installed UI without POST: ${out}\\ready.png (${selected.branch})`);
  } else {
    const read = await page.request.get(tagsUrl);
    assert.ok(read.ok(), `Tags GET HTTP ${read.status()}`);
    const before = await read.json();
    assert.equal(before.updating, false, 'Use an idle project for this smoke');
    assert.ok(!before.storageError, before.storageError);
    const same = (row, tree) => row.path === tree.path && row.branch === tree.branch;
    const snapshotRow = (view, tree) => view.snapshot.rows.find(row => same(row, tree));
    const otherRows = view => view.snapshot.rows.filter(row => !same(row, selected));
    const links = () => row.getByRole('link').evaluateAll(items => items.map(el => [el.href, el.textContent]));
    const oldLinks = await links();
    const post = page.waitForRequest(r => r.method() === 'POST' && r.url().startsWith(`${refreshUrl}?`));
    void post.catch(() => {});
    assert.equal(posts.length, 0, 'No refresh before Enter');
    armed = true;
    await page.keyboard.press('Enter');
    await post;
    assert.equal(posts.length, 1);
    const sent = new URL(posts[0]);
    assert.deepEqual(Object.fromEntries(sent.searchParams), { directory: selected.path, branch: selected.branch });
    await row.locator('button:disabled').waitFor();
    assert.deepEqual(await links(), oldLinks, 'Keep the previous links while admission is in flight');
    const hit = await button.boundingBox();
    assert.ok(hit);
    await page.mouse.click(hit.x + hit.width / 2, hit.y + hit.height / 2);
    await button.press('Space');
    assert.equal(posts.length, 1, 'No duplicate POST while the selected action is disabled');

    const receipt = page.waitForResponse(r => r.request().method() === 'POST' && r.url() === posts[0]);
    void receipt.catch(() => {});
    const polls = [];
    page.on('response', r => {
      if (r.url() === tagsUrl && r.request().method() === 'GET' && r.ok()) polls.push(r.json());
    });
    releasePost();
    const admitted = await receipt;
    assert.equal(admitted.status(), 202, `Addressed refresh HTTP ${admitted.status()}`);
    const ack = await admitted.json();
    assert.ok(same(ack, selected) && ['Queued', 'Running'].includes(ack.state) && ack.attemptId, JSON.stringify(ack));

    // Wait for this attempt, not for an unrelated idle response. Use real GETs made by the row widget.
    let completed;
    const deadline = Date.now() + 90_000;
    for (let index = 0; !completed && Date.now() < deadline;) {
      if (index >= polls.length) { await new Promise(resolve => setTimeout(resolve, 100)); continue; }
      const view = await polls[index++];
      assert.ok(!view.storageError, view.storageError);
      assert.deepEqual(snapshotRow(view, neighbor), snapshotRow(before, neighbor), `Neighbor was scheduled or changed: ${neighbor.branch}`);
      assert.deepEqual(otherRows(view), otherRows(before), 'Only the selected row may change');
      const current = snapshotRow(view, selected);
      if (current?.attemptId === ack.attemptId && !['Queued', 'Running'].includes(current.state)) completed = current;
    }
    assert.ok(completed, `No terminal status for ${selected.branch} (${ack.attemptId})`);
    assert.equal(completed.state, 'Ready', completed.error ?? 'Selected address lookup must succeed');
    assert.ok(Date.parse(completed.observedAt) > (Date.parse(snapshotRow(before, selected)?.observedAt) || 0));
    await row.locator('button:enabled').waitFor();
    assert.equal(posts.length, 1, 'Only the selected keyboard action may POST');
    await page.screenshot({ path: resolve(out, 'completed.png') });
    console.log(`One real POST, ${selected.branch} refreshed; ${neighbor.branch} and all other rows unchanged. PNGs: ${out}`);
  }
} finally {
  // An assertion failure before release must not send the pending request.
  try { await browser.close(); } finally { releasePost(); }
}
