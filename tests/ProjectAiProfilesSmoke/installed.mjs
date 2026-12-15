import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/project-ai-defaults/installed-' + Date.now()); await mkdir(output, { recursive: true });
async function read(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
const projects = await read('/api/projects'); assert(projects.length);
const ordered = [...projects].sort((a, b) => Number(/boy.scout/i.test(b.fullPath)) - Number(/boy.scout/i.test(a.fullPath)));
const before = await Promise.all(ordered.map(project => read(`/api/projects/${project.id}/ai/defaults`)));
const catalog = await read('/api/opencode/models');
const pluginCases = [['development-chat', 'chat'], ['git-commit', 'commit'], ['git-worktrees', 'create-worktree'], ['gitlab-comments', 'review'], ['git-changes', 'remarks']];
const reads = [];
for (const project of ordered) {
  const settings = await read(`/api/plugins/projects/${project.id}`);
  for (const [plugin, purpose] of pluginCases) {
    const state = settings.plugins.find(item => item.id === plugin); if (!state) continue;
    const path = `/api/plugins/${plugin}/projects/${project.id}/ai-profiles/${purpose}?` + new URLSearchParams({ directory: project.fullPath });
    const response = await fetch(base + path);
    if (!state.enabled) { assert.equal(response.status, 403); reads.push({ projectId: project.id, plugin, enabled: false, guarded: true }); continue; }
    assert(response.ok, `${path}: ${response.status}`); const resource = await response.json();
    assert(['project', 'case', 'worktree', 'unset'].includes(resource.source));
    assert(Number.isInteger(resource.revision)); reads.push({ projectId: project.id, plugin, path, resource });
  }
}
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const writes = [], errors = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/api/**', route => {
    if (!['GET', 'HEAD', 'OPTIONS'].includes(route.request().method())) { writes.push({ path: new URL(route.request().url()).pathname, method: route.request().method() }); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(45000); page.on('pageerror', error => errors.push(error.message));
  for (const [index, project] of ordered.entries()) {
    await page.goto(`${base}/projects/${project.id}/settings`);
    const panel = page.locator('app-project-ai-defaults');
    await panel.getByRole('combobox', { name: 'Модель проекта', exact: true }).waitFor();
    await page.waitForFunction(() => document.querySelector('app-project-ai-defaults section')?.getAttribute('aria-busy') === 'false');
    assert.equal(await panel.getByRole('combobox', { name: 'Модель проекта', exact: true }).inputValue(), before[index].profile?.model ?? '');
    assert.equal(await panel.getByRole('combobox', { name: 'Вариант размышлений проекта', exact: true }).inputValue(), before[index].profile?.variant ?? '');
    assert(await panel.getByRole('button', { name: 'Сохранить профиль', exact: true }).isDisabled());
    if (!before[index].profile) await panel.getByText('Дефолт не задан:', { exact: false }).waitFor();
    await page.evaluate(() => document.fonts.ready);
    await geometry(page, panel, `project-${index + 1}-wide`);
    await page.screenshot({ path: join(output, `settings-project-${index + 1}-wide.png`) });
    if (index === 0) {
      await bounds(page, { windowState: 'normal' }); await bounds(page, { width: 520, height: 950 }); await page.waitForFunction(() => innerWidth < 600);
      await panel.scrollIntoViewIfNeeded(); await geometry(page, panel, 'narrow'); await page.screenshot({ path: join(output, 'settings-narrow.png') });
      await page.addStyleTag({ content: 'html {font-size:125% !important}' }); await geometry(page, panel, 'narrow-large', 20); await page.screenshot({ path: join(output, 'settings-narrow-large.png') });
      await bounds(page, { windowState: 'maximized' }); await page.reload();
      await panel.getByRole('combobox', { name: 'Модель проекта', exact: true }).waitFor();
      await page.screenshot({ path: join(output, 'settings-final.png') });
    }
  }
  assert.deepEqual(await Promise.all(ordered.map(project => read(`/api/projects/${project.id}/ai/defaults`))), before, 'Read-only verification changed defaults');
  for (const item of reads.filter(item => item.path)) assert.deepEqual(await read(item.path), item.resource, 'Read-only verification changed plugin preferences');
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installedReadOnly: true, projects: ordered.map(item => item.id), modelCount: catalog.length, reads, checks, writes, errors, defaultsUnchanged: true, overridesUnchanged: true }, null, 2));
  console.log('PASS installed project AI settings: live API/catalog and real Chrome agree, wide/narrow/large text, all plugin profile endpoints, no writes. ' + output);

  async function bounds(page, bounds) { const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget'); await cdp.send('Browser.setWindowBounds', { windowId, bounds }); await cdp.detach(); }
  async function geometry(page, panel, label, expected = 16) {
    const geometry = await panel.evaluate(root => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1, sizes: [...root.querySelectorAll('select')].map(item => parseFloat(getComputedStyle(item).fontSize)), clipped: [...root.querySelectorAll('select,button')].some(item => item.getBoundingClientRect().right > innerWidth + 1) }));
    assert(!geometry.overflow && !geometry.clipped, JSON.stringify({ label, ...geometry })); assert(geometry.sizes.every(size => size === expected)); checks.push({ label, ...geometry });
  }
} catch (error) { for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {}); throw error; }
finally { await browser.close(); }
