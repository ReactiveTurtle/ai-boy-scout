import assert from 'node:assert/strict';
import { saveAiProfile } from '../Fixtures/ai-profile-browser.mjs';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/worktree-preferences'); await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], writes = [];
page.on('pageerror', error => errors.push(error.message));
await context.route('**/api/**', route => {
  if (['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) return route.continue();
  writes.push(route.request().url()); return route.abort();
});
const commit = page.locator('tg-git-commit');
const commitModel = commit.getByRole('combobox', { name: 'Модель сообщения коммита', exact: true });
const commitVariant = commit.getByRole('combobox', { name: 'Режим модели сообщения', exact: true });
const reviewModel = page.getByRole('combobox', { name: 'Модель ревью', exact: true });
const reviewVariant = page.getByRole('combobox', { name: 'Режим модели ревью', exact: true });
async function openControls() {
  await commit.locator('summary').first().click(); await commitModel.waitFor();
  await page.getByRole('button', { name: /^Замечания/, exact: false }).first().click(); await reviewModel.waitFor();
  await page.waitForFunction(() => {
    const commit = document.querySelector('tg-git-commit')?.shadowRoot?.querySelector('tg-ai-profile')?.shadowRoot;
    const model = commit?.querySelector('select[aria-label="Модель сообщения коммита"]');
    const review = document.querySelector('select[aria-label="Модель ревью"]');
    return model?.options.length > 1 && review?.options.length > 1 && !review.disabled;
  });
}
try {
  const projects = await (await page.request.get(base + '/api/projects')).json(); assert(projects.length);
  const project = projects[0];
  const inventory = await (await page.request.get(`${base}/api/projects/${project.id}/git/worktrees?details=true`, { timeout: 120000 })).json();
  const trees = inventory.worktrees.filter(tree => tree.exists && !tree.prunable && tree.summary?.state === 'Ready'); assert(trees.length >= 2, 'Two readable worktrees required');
  const catalog = await (await page.request.get(base + '/api/opencode/models', { timeout: 120000 })).json();
  const first = catalog.find(model => model.variants?.length), second = catalog.find(model => model.id !== first?.id && model.variants?.length);
  assert(first && second, 'Two real models with variants required');
  // Explicit display/persistence fixture: never write the installed user's settings.
  const profiles = new Map(), fixtureWrites = [];
  const baseline = { model: first.id, variant: first.variants[0] };
  await context.route('**/ai-profiles/**', async route => {
    const request = route.request(), url = new URL(request.url()), key = url.pathname + url.search;
    let row = profiles.get(key) ?? { profile: baseline, source: 'project', hasOverride: false, revision: 0 };
    if (request.method() === 'PUT') {
      const body = request.postDataJSON(); fixtureWrites.push({ path: key, body });
      assert.equal(body.expectedRevision, row.revision);
      row = { profile: body.profile ?? baseline, source: body.profile ? 'worktree' : 'project', hasOverride: !!body.profile, revision: row.revision + 1 };
      profiles.set(key, row);
    }
    await route.fulfill({ json: row });
  });
  const url = tree => `${base}/projects/${project.id}/worktree?directory=${encodeURIComponent(tree.path)}`;
  await page.goto(url(trees[0])); await openControls();
  await commitModel.selectOption(first.id); await commitVariant.selectOption(first.variants[0]);
  await saveAiProfile(commit);
  await reviewModel.selectOption(second.id); await reviewVariant.selectOption(second.variants.at(-1));
  await saveAiProfile(page.locator('app-ai-profile'));
  await page.reload(); await openControls();
  assert.equal(await commitModel.inputValue(), first.id); assert.equal(await commitVariant.inputValue(), first.variants[0]);
  assert.equal(await reviewModel.inputValue(), second.id); assert.equal(await reviewVariant.inputValue(), second.variants.at(-1));
  await page.goto(url(trees[1])); await openControls();
  assert.equal(await commitModel.inputValue(), first.id, 'New worktree inherits the common project model');
  assert.equal(await reviewModel.inputValue(), first.id, 'A worktree override must not change another worktree or the common default');
  await commitModel.selectOption(second.id); await commitVariant.selectOption(second.variants[0]);
  await saveAiProfile(commit);
  await reviewModel.selectOption(first.id); await reviewVariant.selectOption(first.variants[0]);
  await saveAiProfile(page.locator('app-ai-profile'));
  await page.goto(url(trees[0])); await openControls();
  assert.equal(await commitModel.inputValue(), first.id, 'Specific commit choice retained');
  assert.equal(await reviewModel.inputValue(), second.id, 'Specific remarks choice retained');
  // Same-component address changes exercise lifecycle restoration, not only page reload.
  await page.evaluate(path => { history.pushState({}, '', path); dispatchEvent(new PopStateEvent('popstate')); }, url(trees[1]));
  await page.waitForFunction(([commitId, reviewId]) => document.querySelector('tg-git-commit')?.shadowRoot?.querySelector('tg-ai-profile')?.shadowRoot?.querySelector('select[aria-label="Модель сообщения коммита"]')?.value === commitId && document.querySelector('select[aria-label="Модель ревью"]')?.value === reviewId, [second.id, first.id]);
  await page.screenshot({ path: resolve(output, 'ai-models.png'), fullPage: true });
  // A temporary catalog loss must not silently substitute another model or erase the stored preference.
  await context.route('**/api/opencode/models', route => route.fulfill({ json: catalog.filter(model => ![first.id, second.id].includes(model.id)) }));
  await page.reload();
  await commit.locator('summary').first().click(); await page.getByRole('button', { name: /^Замечания/ }).first().click();
  await page.waitForFunction(() => !document.querySelector('select[aria-label="Модель ревью"]')?.disabled);
  assert.equal(await commitModel.inputValue(), second.id); assert.equal(await reviewModel.inputValue(), first.id);
  assert.equal(await page.getByRole('button', { name: 'Обработать все открытые замечания', exact: true }).isDisabled(), true);
  await context.unroute('**/api/opencode/models'); await page.reload(); await openControls();
  assert.equal(await commitModel.inputValue(), second.id); assert.equal(await reviewModel.inputValue(), first.id);
  assert.deepEqual(errors, []); assert.deepEqual(writes, [], 'Restoring preferences must never launch AI or mutate Git');
  await writeFile(resolve(output, 'ai-result.json'), JSON.stringify({ passed: true, projectId: project.id, worktrees: trees.slice(0, 2).map(tree => tree.path), modelIds: [first.id, second.id], errors, writes, fixtureWrites, preferenceStorageFixture: true, unavailableCatalogFixture: true }, null, 2));
  console.log('PASS installed commit and remarks model/variant persistence in visible Chrome. ' + output);
} finally { await browser.close(); }
