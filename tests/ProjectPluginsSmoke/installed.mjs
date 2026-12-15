import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
const output = resolve('artifacts/project-plugins/installed'); await mkdir(output, { recursive: true });
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
const projects = await get('/api/projects'); assert(projects.length, 'No installed projects for operational verification');
const globalCatalog = await get('/api/plugins');
for (const plugin of globalCatalog.plugins) {
  assert(Object.hasOwn(plugin, 'ownerProjectId'), 'Installed host does not expose package ownership');
  assert(plugin.ownerProjectId === null || typeof plugin.ownerProjectId === 'string');
}
const identity = {};
for (const [name, source] of [
  ['TodoGraph.Plugins.Host.dll', 'src/Plugins/Host/bin/Release/net10.0/TodoGraph.Plugins.Host.dll'],
  ['ModuleContracts.dll', 'src/Modules/Contracts/bin/Release/net10.0/ModuleContracts.dll'],
  ['Common.Processes.dll', 'src/Common.Processes/bin/Release/net10.0/Common.Processes.dll'],
]) {
  const hash = value => createHash('sha256').update(value).digest('hex');
  const expected = hash(await readFile(resolve(source))), installed = hash(await readFile(resolve('artifacts/todo-graph', name)));
  assert.equal(installed, expected, `Installed ${name} differs from the verified/published source build`);
  identity[name] = installed;
}
const before = await Promise.all(projects.map(project => get(`/api/plugins/projects/${project.id}`)));
const launchBackendInstalled = globalCatalog.plugins.some(plugin => plugin.id === 'application-launch');
if (process.argv.includes('--expect-launch-uninstalled')) assert(!launchBackendInstalled, 'The opt-in launch backend was installed without a separate explicit action');
const applicationStatuses = [];
for (const project of projects) {
  const discovery = await get(`/api/projects/${project.id}/application`);
  for (const task of discovery.tasks) {
    const status = await get(task.statusUrl);
    assert.equal(status.projectId, project.id); assert.equal(status.taskId, task.taskId);
    applicationStatuses.push({ projectId: project.id, taskId: task.taskId, services: status.services.length, canStop: status.canStop });
  }
}
for (const [index, project] of projects.entries()) for (const plugin of globalCatalog.plugins) {
  const present = before[index].plugins.some(item => item.id === plugin.id);
  assert.equal(present, plugin.ownerProjectId === null || plugin.ownerProjectId === project.id, 'Installed project catalog violates package ownership');
}
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const writes = [], errors = [], checks = [];
try {
  const context = await browser.newContext({ viewport: null }); const page = await context.newPage(); page.setDefaultTimeout(30000);
  page.on('pageerror', error => errors.push(error.message));
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push({ method: request.method(), path: url.pathname }); return route.abort(); }
    return route.continue();
  });
  for (const [index, project] of projects.entries()) {
    const expected = before[index];
    await page.goto(`${base}/projects/${project.id}/settings`);
    const panel = page.locator('app-project-plugins');
    await panel.getByRole('heading', { name: 'Плагины проекта', exact: true }).waitFor();
    await page.waitForFunction(() => document.querySelector('app-project-plugins section')?.getAttribute('aria-busy') === 'false');
    assert.equal(await panel.getByRole('alert').count(), 0);
    assert.equal(await panel.locator('.plugin-row').count(), expected.plugins.length);
    for (const plugin of expected.plugins) {
      const row = panel.locator('.plugin-row').filter({ has: page.getByText(plugin.id, { exact: true }) });
      assert.equal(await row.getByRole('switch').getAttribute('aria-checked'), String(plugin.configuredEnabled && plugin.available));
      assert.equal(await row.getByRole('switch').isDisabled(), !plugin.available);
      await row.getByText(plugin.enabled ? 'Включён для проекта' : plugin.reason, { exact: true }).waitFor();
    }
    await panel.scrollIntoViewIfNeeded();
    const geometry = await panel.evaluate(root => ({
      overflow: document.documentElement.scrollWidth > innerWidth + 1,
      titles: [...root.querySelectorAll('h3')].map(node => getComputedStyle(node).fontSize),
      states: [...root.querySelectorAll('.plugin-state')].map(node => getComputedStyle(node).fontSize),
      overlaps: [...root.querySelectorAll('.plugin-row')].some(row => row.querySelector('.plugin-description').getBoundingClientRect().right > row.querySelector('button').getBoundingClientRect().left),
    }));
    assert.equal(geometry.overflow, false); assert.equal(geometry.overlaps, false);
    assert(geometry.titles.every(size => size === '18px')); assert(geometry.states.every(size => size === '16px'));
    checks.push({ projectId: project.id, plugins: expected.plugins.length, ...geometry });
    await page.screenshot({ path: join(output, `project-${index + 1}.png`), fullPage: true });
  }
  const after = await Promise.all(projects.map(project => get(`/api/plugins/projects/${project.id}`)));
  assert.deepEqual(after, before, 'Installed preferences changed during read-only verification');
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, url: base, writes, errors, checks, identity, applicationStatuses,
    optInLaunchBackendNotInstalled: !launchBackendInstalled, ownershipProjection: true, readOnly: true, settingsUnchanged: true }, null, 2));
  console.log('PASS installed project plugin settings: real API/UI agree for every project, switches/status/typography, no API writes, preferences unchanged. ' + output);
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png'), fullPage: true }).catch(() => {});
  throw error;
} finally { await browser.close(); }
