import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve, dirname } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. Read-only UI.');
const output = resolve(process.argv[2]), before = process.argv.includes('--before');
await mkdir(dirname(output), { recursive: true }); await mkdir(output);
const result = { passed: false, before, errors: [], blockedWrites: [], screenshots: [] };
let browser, page;
try {
  const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized', '--disable-gpu'] });
  const context = await browser.newContext({ viewport: null });
  await context.route('**/api/**', route => {
    if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
    result.blockedWrites.push(route.request().url()); return route.abort();
  });
  page = await context.newPage(); page.setDefaultTimeout(20000);
  page.on('pageerror', error => result.errors.push(error.message));
  const shot = async name => { const path = join(output, name + '.png'); await page.screenshot({ path }); result.screenshots.push(path); };
  await page.goto('http://127.0.0.1:5207/plugins', { waitUntil: 'domcontentloaded', timeout: 60000 });
  await page.getByRole('heading', { name: 'Плагины TodoGraph', exact: true }).waitFor();
  await page.getByRole('searchbox', { name: 'Поиск плагинов' }).fill('git-worktrees');
  await page.locator('.plugin-card').first().waitFor();
  await shot(before ? 'plugins-before-live' : 'plugins-release-date-live');
  if (!before) {
    const api = await (await fetch('http://127.0.0.1:5207/api/plugins')).json();
    const plugin = api.plugins.find(plugin => plugin.id === 'git-worktrees');
    assert(plugin.releasedAt); result.plugin = { id: plugin.id, version: plugin.version, releasedAt: plugin.releasedAt };
    await page.locator('.plugin-card time').waitFor();
    assert.equal(await page.locator('.plugin-card time').getAttribute('datetime'), plugin.releasedAt);
    await page.locator('.plugin-information time').waitFor();
    await page.locator('.plugin-information time').scrollIntoViewIfNeeded(); await shot('release-date-detail-live');
    const unknown = api.plugins.find(item => !item.releasedAt);
    if (unknown) {
      await page.getByRole('searchbox', { name: 'Поиск плагинов' }).fill(unknown.id);
      await page.locator('.plugin-card .card-release').getByText('Дата выпуска не указана', { exact: true }).waitFor();
      assert.equal(await page.locator('.plugin-card time').count(), 0);
      await page.locator('.plugin-card').scrollIntoViewIfNeeded(); await shot('legacy-unknown-release-live'); result.legacyUnknown = true;
    }
    const project = '37db93da-0111-4b8f-ba22-db7b003d91bb';
    await page.goto(`http://127.0.0.1:5207/projects/${project}/settings#plugins`, { waitUntil: 'domcontentloaded', timeout: 60000 });
    const projectSearch = page.getByRole('searchbox', { name: 'Поиск плагинов по названию, ID или версии' });
    await projectSearch.fill('git-worktrees');
    const projectDate = page.locator('.plugin-row').filter({ hasText: 'git-worktrees' }).locator('time');
    await projectDate.waitFor(); assert.equal(await projectDate.getAttribute('datetime'), plugin.releasedAt);
    await projectDate.scrollIntoViewIfNeeded(); await shot('project-version-release-live'); result.projectCatalog = true;
    await page.goto('http://127.0.0.1:5207/plugins', { waitUntil: 'domcontentloaded', timeout: 60000 });
    await page.getByRole('searchbox', { name: 'Поиск плагинов' }).fill('git-worktrees');
    await page.locator('.plugin-card time').waitFor(); await shot('final-release-date-live');
  }
  assert.deepEqual(result.errors, []); assert.deepEqual(result.blockedWrites, []); result.passed = true;
  console.log(`PASS ${before ? 'before capture' : 'installed per-version release dates'}: ${output}`);
} catch (error) { result.error = error.message; if (page) { try { await page.screenshot({ path: join(output, 'failure-actual.png'), timeout: 5000 }); } catch {} } throw error; }
finally { await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2)); await browser?.close(); }
