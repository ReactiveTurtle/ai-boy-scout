import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/worktree-preferences');
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const errors = [], writes = [];
await context.route('**/api/**', route => {
  if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
  writes.push(route.request().url()); return route.abort();
});
const page = await context.newPage();
page.setDefaultTimeout(30000);
page.on('pageerror', error => errors.push(error.message));
const search = page.getByRole('searchbox', { name: 'Поиск worktree', exact: true });
const sort = page.getByRole('combobox', { name: 'Сортировка worktree' });
const panel = page.locator('#repository-worktree-filters');
const key = id => `todograph.worktree-selection.v1.${encodeURIComponent(id)}`;
async function ready() {
  await page.waitForFunction(() => document.querySelector('section[aria-labelledby="worktrees-heading"]')?.getAttribute('aria-busy') === 'false', null, { timeout: 120000 });
}
async function filters() { await page.getByRole('button', { name: /^Фильтры/ }).click(); await panel.waitFor(); }
async function selection() {
  return { search: await search.inputValue(), sort: await sort.inputValue(), chips: await page.locator('.filter-chip').allTextContents(), rows: await page.locator('.worktree-card h3').allTextContents() };
}
try {
  const response = await page.request.get(base + '/api/projects'); assert(response.ok());
  const projects = await response.json(); assert(projects.length, 'An installed project is required');
  const first = projects[0], second = projects[1] ?? { ...first, id: 'preference-isolation-fixture', name: 'Preference isolation fixture' };
  const isolationFixture = projects.length < 2;
  if (isolationFixture) {
    await context.route('**/api/projects', route => route.fulfill({ json: [...projects, second] }));
    await context.route(`**/api/projects/${second.id}/git/worktrees*`, async route => {
      const url = new URL(route.request().url()); url.pathname = url.pathname.replace(second.id, first.id);
      await route.fulfill({ response: await route.fetch({ url: url.href }) });
    });
  }
  const url = id => `${base}/projects/${id}`;
  await page.goto(url(first.id)); await ready();
  assert.equal(await sort.inputValue(), 'branch-asc');
  await search.fill('feature'); await sort.selectOption('branch-desc');
  await filters();
  await panel.getByLabel('С незакоммиченными изменениями', { exact: true }).check();
  await panel.getByLabel('Есть незапушенные коммиты', { exact: true }).check();
  await panel.getByLabel('Дополнительные worktree', { exact: true }).check();
  await page.keyboard.press('Escape');
  await page.waitForFunction(() => document.querySelectorAll('.filter-chip').length === 3);
  const chosen = await selection(); assert.equal(chosen.chips.length, 3);
  await page.reload(); await ready(); assert.deepEqual(await selection(), chosen, 'Reload retains selection and resulting rows');
  await page.goto(url(second.id)); await ready();
  assert.equal(await search.inputValue(), ''); assert.equal(await sort.inputValue(), 'branch-asc'); assert.equal(await page.locator('.filter-chip').count(), 0);
  await sort.selectOption('commit-old');
  await page.goto(url(first.id)); await ready(); assert.deepEqual(await selection(), chosen, 'Projects do not overwrite one another');
  const reopened = await context.newPage(); await reopened.goto(url(first.id));
  await reopened.getByRole('combobox', { name: 'Сортировка worktree' }).waitFor();
  assert.equal(await reopened.getByRole('searchbox').inputValue(), 'feature');
  assert.equal(await reopened.getByRole('combobox', { name: 'Сортировка worktree' }).inputValue(), 'branch-desc');
  await reopened.close();
  await page.getByRole('button', { name: 'Убрать фильтр: Есть незапушенные коммиты', exact: true }).click();
  await page.reload(); await ready(); assert.equal(await page.locator('.filter-chip').count(), 2);
  await filters(); await panel.getByRole('button', { name: 'Сбросить', exact: true }).click(); await page.keyboard.press('Escape');
  await page.reload(); await ready(); assert.equal(await search.inputValue(), 'feature'); assert.equal(await page.locator('.filter-chip').count(), 0);
  await page.getByRole('button', { name: 'Сбросить всё', exact: true }).click();
  await page.reload(); await ready(); assert.equal(await search.inputValue(), ''); assert.equal(await sort.inputValue(), 'branch-desc');
  for (const value of ['{broken', 'null', '[]', JSON.stringify({ search: 42, states: ['dirty', 'obsolete', 'dirty'], type: 'obsolete', sort: 'obsolete' })]) {
    await page.evaluate(([key, value]) => localStorage.setItem(key, value), [key(first.id), value]);
    await page.reload(); await ready();
    assert.equal(await search.inputValue(), ''); assert.equal(await sort.inputValue(), 'branch-asc');
    assert.equal(await page.locator('.filter-chip').count(), value.includes('dirty') ? 1 : 0);
  }
  await context.addInitScript(() => Object.defineProperty(window, 'localStorage', { get() { throw new DOMException('Fixture: storage disabled', 'SecurityError'); } }));
  await page.reload(); await ready(); await search.fill('still works'); await sort.selectOption('problems');
  await filters(); await panel.getByLabel('Основная копия репозитория', { exact: true }).check(); await page.keyboard.press('Escape');
  await page.waitForFunction(() => document.querySelectorAll('.filter-chip').length === 1);
  assert.equal(await sort.inputValue(), 'problems'); assert.equal(await page.locator('.filter-chip').count(), 1);
  assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await page.screenshot({ path: resolve(output, 'filters.png'), fullPage: true });
  await writeFile(resolve(output, 'filters-result.json'), JSON.stringify({ passed: true, projects: [first.id, second.id], isolationFixture, errors, writes, checks: ['reload and reopen', 'per-project isolation', 'search/state/type/sort restoration', 'chip removal and resets', 'corrupt and unknown values', 'blocked localStorage'] }, null, 2));
  console.log('PASS installed worktree selection persistence in visible Chrome. ' + output);
} finally { await browser.close(); }
