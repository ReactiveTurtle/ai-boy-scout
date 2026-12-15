import assert from 'node:assert/strict';
import { once } from 'node:events';
import { mkdir, readFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const session = process.env.BOY_SCOUT_VERIFY_SESSION;
if (!session) throw new Error('Use invoke-verify.ps1');
assert.ok(process.argv[2], 'Pass the built gitlab-mr-search/ui/main.js');
const bundle = await readFile(process.argv[2]);
const font = await readFile(new URL('../../src/TodoGraph.WebApp/public/fonts/material-symbols-rounded-10ecc147.woff2', import.meta.url));
const out = resolve('artifacts/gitlab-comments', session, 'fixture');
await mkdir(out, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ??
  resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const fixture = createServer((req, res) => {
  if (req.url === '/') res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' })
    .end(`<!doctype html><meta charset="utf-8">
      <style>@font-face{font-family:'Material Symbols Rounded';src:url('/symbols.woff2')}</style>
      <script type="module" src="/bundle.js"></script>`);
  else if (req.url === '/bundle.js') res.writeHead(200, { 'Content-Type': 'text/javascript' }).end(bundle);
  else if (req.url === '/symbols.woff2') res.writeHead(200, { 'Content-Type': 'font/woff2' }).end(font);
  else res.writeHead(404).end();
});
fixture.listen(0, '127.0.0.1');
await once(fixture, 'listening');
const base = `http://127.0.0.1:${fixture.address().port}`;
const api = '/api/plugins/gitlab-mr-search/projects/fixture-project/tags';
const trees = [
  { path: 'D:\\fixture\\selected + worktree', branch: 'feature/selected', available: true },
  { path: 'D:\\fixture\\neighbor', branch: 'feature/neighbor', available: true },
  { path: 'D:\\fixture\\no-tag', branch: 'feature/no-tag', available: true },
];
const attemptId = 'c88fd143-533b-43f5-aa57-571272ce8d35';
const oldTime = '2026-01-01T00:00:00Z';
const newTime = '2026-01-01T00:01:00Z';
const noTagTime = '2025-12-31T23:59:00Z';
const posts = [];
let state = 'Ready';
let browser;
try {
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const page = await browser.newPage({ viewport: null, reducedMotion: 'no-preference' });
  page.setDefaultTimeout(10_000);
  await page.route(`${base}/api/**`, async route => {
    const request = route.request();
    const url = new URL(request.url());
    if (request.method() === 'POST') {
      posts.push([url.pathname, [...url.searchParams]]);
      if (posts.length !== 1 || url.pathname !== `${api}/refresh`) return route.abort();
      state = 'Queued';
      return route.fulfill({ status: 202, json: { path: trees[0].path, branch: trees[0].branch, state, attemptId } });
    }
    if (request.method() !== 'GET' || url.pathname !== api) return route.abort();
    const active = ['Queued', 'Running'].includes(state);
    return route.fulfill({ json: { updating: active, snapshot: {
      rows: trees.map(({ path, branch }, index) => {
        // A separate in-flight address in the read snapshot never needs its own POST.
        if (index === 2) return { path, branch, state: active ? state : 'Ready',
          attemptId: active ? '0be0de9f-9954-4f34-bdce-278dbcdd3433' : null, observedAt: noTagTime, items: [] };
        const complete = index === 0 && state === 'Complete';
        return { path, branch, state: index === 1 || complete ? 'Ready' : state,
          attemptId: index === 0 && state !== 'Ready' ? attemptId : null,
          observedAt: complete ? newTime : oldTime, items: [{ iid: index + 1, title: branch, project: 'fixture',
            targetBranch: 'main', url: `${base}/mr/${index + 1}`, state: complete ? 'opened' : 'merged', draft: false }] };
      })
    } } });
  });
  await page.goto(base);
  await page.evaluate(async rows => {
    await customElements.whenDefined('tg-gitlab-mr-tag');
    for (const [index, tree] of rows.entries()) {
      const row = document.createElement('tg-gitlab-mr-tag');
      row.id = `row-${index}`;
      row.context = { projectId: 'fixture-project', tree };
      document.body.append(row);
    }
    document.body.insertAdjacentHTML('beforeend', '<button id="after-rows" type="button">After rows</button>');
  }, trees);
  const selected = page.locator('#row-0');
  const neighbor = page.locator('#row-1');
  const noTag = page.locator('#row-2');
  const button = selected.getByRole('button');
  const links = () => page.getByRole('link').allTextContents();
  const tooltips = () => page.getByRole('link').evaluateAll(elements => elements.map(el => el.closest('tg-tooltip').message));
  const displayTime = time => page.evaluate(value => new Date(value).toLocaleString('ru-RU'), time);
  const assertIcon = async (control, symbol, animated) => {
    const icon = control.locator('.material-symbols-rounded[aria-hidden="true"]');
    assert.deepEqual(await control.evaluate(el => [el.localName, el.type, el.offsetWidth, el.offsetHeight, el.textContent.trim()]),
      ['button', 'button', 28, 28, symbol], 'Native icon-only 28 × 28 control');
    assert.ok(await icon.isVisible(), 'A visible icon carries the visual state');
    assert.equal(await icon.evaluate(el => {
      const { animationName, animationDuration, animationPlayState } = getComputedStyle(el);
      return animationName !== 'none' && parseFloat(animationDuration) > 0 && animationPlayState === 'running' &&
        el.getAnimations().some(animation => animation.playState === 'running');
    }), animated, `Computed motion for ${symbol}`);
  };
  const assertNoStatusLine = async () => {
    // Playwright's visibility check still counts the clipped live region as visible.
    assert.deepEqual(await selected.locator('[role="status"]').evaluateAll(elements => elements.filter(el => {
      const { display, visibility, position, clip } = getComputedStyle(el);
      return el.textContent.trim() && display !== 'none' && visibility === 'visible' && el.getClientRects().length &&
        !(position === 'absolute' && clip === 'rect(0px, 0px, 0px, 0px)');
    }).map(el => el.textContent.trim())), [], 'No visible status line next to the indicator');
  };
  const assertKeyboardTooltip = async activity => {
    const name = `${activity} · ${trees[2].branch}`;
    const disabled = noTag.getByRole('button', { name, exact: true });
    await disabled.waitFor();
    assert.ok(await disabled.isDisabled());
    assert.equal(await noTag.getByRole('link').count(), 0, 'This address has no tag or tag tooltip');
    const hint = noTag.locator('tg-tooltip').filter({ has: page.getByRole('button', { name, exact: true }) });
    const trigger = hint.locator('[tabindex="0"]');
    const popover = hint.locator('[role="tooltip"]:popover-open');
    await neighbor.getByRole('button').focus();
    assert.equal(await popover.count(), 0, 'Activity tooltip is closed before Tab');
    await page.keyboard.press('Tab');
    assert.ok(await trigger.evaluate(el => el.matches(':focus-visible')), 'Tab reaches the activity tooltip');
    await popover.waitFor();
    assert.equal(await popover.textContent(), `${activity}\nПоследняя проверка: ${await displayTime(noTagTime)}`);
    await page.keyboard.press('Enter');
    await page.keyboard.press('Space');
    assert.equal(posts.length, 1, 'The tooltip Tab stop cannot send a refresh');
    await page.keyboard.press('Escape');
    await popover.waitFor({ state: 'hidden' });
    assert.ok(await trigger.evaluate(el => el.matches(':focus-visible')), 'Escape closes the tooltip without moving focus');
    await page.keyboard.press('Tab');
    assert.ok(await page.locator('#after-rows').evaluate(el => el === document.activeElement), 'Only one Tab stop in the activity row');
  };
  await selected.getByRole('link', { name: /Merged/ }).waitFor();
  await neighbor.getByRole('link', { name: /Merged/ }).waitFor();
  const before = await links();
  const beforeTooltips = await tooltips();
  const oldDisplayTime = await displayTime(oldTime);
  assert.ok(beforeTooltips.every(text => text.endsWith(` · ${oldDisplayTime}`)));
  const ready = selected.getByRole('button', { name: `Обновить MR: ${trees[0].branch}, ${trees[0].path}`, exact: true });
  await assertIcon(ready, 'refresh', false);
  assert.deepEqual(posts, [], 'Mounting cached rows only reads status');

  await ready.press('Enter');
  const queued = selected.getByRole('button', { name: `Поиск MR в очереди · ${trees[0].branch}`, exact: true });
  await queued.waitFor();
  await selected.getByRole('status').filter({ hasText: 'Поиск MR в очереди' }).waitFor({ state: 'attached' });
  assert.ok(await button.isDisabled());
  assert.equal(await button.getAttribute('aria-busy'), 'false');
  await assertIcon(queued, 'schedule', false);
  await assertNoStatusLine();
  assert.ok(await neighbor.getByRole('button').isEnabled(), 'Neighbor remains usable while selected row is queued');
  assert.deepEqual(await links(), before);
  assert.deepEqual(await tooltips(), beforeTooltips, 'Queued does not change either cached timestamp');
  await page.evaluate(async () => { await document.fonts.ready; });
  await page.screenshot({ path: resolve(out, 'queued.png') });
  await button.press('Space');
  await assertKeyboardTooltip('Поиск MR в очереди');

  state = 'Running';
  const running = selected.getByRole('button', { name: `Ищем MR · ${trees[0].branch}`, exact: true });
  await running.waitFor();
  assert.ok(await running.isDisabled());
  assert.equal(await running.getAttribute('aria-busy'), 'true');
  await assertNoStatusLine();
  for (const preference of ['no-preference', 'reduce']) {
    await page.emulateMedia({ reducedMotion: preference });
    assert.ok(await page.evaluate(value => matchMedia(`(prefers-reduced-motion: ${value})`).matches, preference));
    await assertIcon(running, 'refresh', preference === 'no-preference');
    await page.screenshot({ path: resolve(out, `running-${preference}.png`) });
  }
  assert.ok(await neighbor.getByRole('button').isEnabled());
  assert.deepEqual(await links(), before);
  assert.deepEqual(await tooltips(), beforeTooltips, 'Running does not change either cached timestamp');
  await running.press('Enter');
  await assertKeyboardTooltip('Ищем MR');

  state = 'Complete';
  await selected.getByRole('link', { name: 'MR !1 · Code Review', exact: true }).waitFor();
  assert.ok(await button.isEnabled());
  assert.equal(await neighbor.getByRole('link').textContent(), before[1]);
  const [updated, unchanged] = await tooltips();
  assert.ok(updated.endsWith(` · ${await displayTime(newTime)}`), 'Success exposes the new selected timestamp');
  assert.equal(unchanged, beforeTooltips[1], 'Success does not change the neighboring timestamp');
  assert.deepEqual(posts, [[`${api}/refresh`, [['directory', trees[0].path], ['branch', trees[0].branch]]]]);
  console.log('Fixture: one addressed POST, cached tags preserved during activity, and keyboard tooltips on the no-tag row.');
} finally {
  try { await browser?.close(); } finally { fixture.close(); }
}
