import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { randomUUID } from 'node:crypto';
import { launchChrome } from './chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
assert(process.env.PLAYWRIGHT_MODULE, 'Set PLAYWRIGHT_MODULE to an existing local installation.');
const [projectId] = process.argv.slice(2); assert(/^[0-9a-f-]{36}$/i.test(projectId ?? ''), 'Pass the explicitly selected registered project ID.');
const origin = new URL(process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207');
assert(origin.protocol === 'http:' && ['localhost', '127.0.0.1', '[::1]'].includes(origin.hostname) && origin.pathname === '/' && !origin.username && !origin.password);
const base = origin.origin, output = resolve(`artifacts/project-content/installed-${randomUUID()}`); await mkdir(output, { recursive: true });
async function get(path) {
  const response = await fetch(base + path, { signal: AbortSignal.timeout(20000), redirect: 'error', cache: 'no-store' });
  assert(response.ok && response.headers.get('content-type')?.includes('application/json'), `${path}: HTTP ${response.status}, expected JSON`);
  return response.json();
}
const projects = await get('/api/projects'); assert(projects.some(project => project.id === projectId));
const discovery = await get('/api/plugin-catalog?' + new URLSearchParams({ projectId }));
assert(discovery.slots.some(slot => slot.id === 'project.content' && slot.context === 'project'), 'The installed host does not expose project.content; do not deploy UI alone or install a package as a workaround.');
assert(!discovery.plugins.some(plugin => plugin.available && plugin.contributionSlots.includes('project.content')),
  'A real project-screen owner is already present; this missing-owner-only check must not replace its separate scenario.');
const preferences = value => value.plugins.map(plugin => ({ id: plugin.id, configuredEnabled: plugin.configuredEnabled })).sort((left, right) => left.id.localeCompare(right.id));
const before = preferences(await get('/api/plugins/projects/' + projectId));
const { chromium } = await import(pathToFileURL(resolve(process.env.PLAYWRIGHT_MODULE)));
const chrome = await launchChrome(chromium, output), browser = chrome.browser;
const writes = [], errors = [], captures = [];
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => {
    const request = route.request(); if (new URL(request.url()).origin !== base) return route.abort();
    if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(request.method() + ' ' + request.url()); return route.abort(); }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(15000); page.on('pageerror', error => errors.push(error.message));
  await page.bringToFront();
  await bounds({ windowState: 'maximized' });
  await page.goto(`${base}/projects/${projectId}/content`, { waitUntil: 'commit' });
  const content = page.locator('app-project-content-page'); await content.waitFor();
  const missing = content.getByRole('status', { name: 'Представление проекта недоступно', exact: true }); await missing.waitFor();
  assert.equal(await page.locator('app-repository-page, app-project-navigation').count(), 0);
  assert.equal(await missing.getByRole('link', { name: 'Плагины проекта', exact: true }).getAttribute('href'), `/projects/${projectId}/settings#plugins`);
  await geometry(); await capture('installed-missing-owner-wide.png');
  await bounds({ windowState: 'normal' }); await bounds({ width: 520, height: 900 }); await page.waitForFunction(() => innerWidth < 600);
  await geometry(); await capture('installed-missing-owner-narrow.png');
  await bounds({ windowState: 'maximized' });
  await missing.getByRole('link', { name: 'Общий каталог плагинов', exact: true }).click();
  await page.waitForURL(base + '/plugins', { waitUntil: 'commit' }); await content.waitFor({ state: 'detached' });
  assert.deepEqual(preferences(await get('/api/plugins/projects/' + projectId)), before, 'Read-only navigation changed project settings.');

  async function bounds(bounds) {
    const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds }); await cdp.detach();
  }
  async function geometry() {
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth + 1), false);
    const sizes = await missing.evaluate(node => ({ body: getComputedStyle(node.querySelector('p')).fontSize, title: getComputedStyle(node.querySelector('h1')).fontSize }));
    assert.deepEqual(sizes, { body: '16px', title: '24px' });
  }
  async function capture(name) {
    const cdp = await context.newCDPSession(page); let timer, stage = 'bring-to-front';
    try {
      const picture = await Promise.race([
        (async () => {
          await page.bringToFront(); stage = 'fonts-ready';
          await page.evaluate(() => document.fonts.ready.then(() => null)); stage = 'capture-visible-view';
          return cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: false, captureBeyondViewport: false });
        })(),
        new Promise((_, reject) => { timer = setTimeout(() => reject(new Error('Visible Chrome view capture did not complete within 15000ms.')), 15000); }),
      ]);
      await writeFile(join(output, name), Buffer.from(picture.data, 'base64'));
      captures.push({ name, passed: true });
    } catch (error) {
      // Capture failure must remain a failed check, but must not prevent the
      // independent navigation/settings assertions from producing evidence.
      captures.push({ name, passed: false, stage, error: String(error) });
    } finally { clearTimeout(timer); await cdp.detach(); }
  }
} catch (error) {
  await writeFile(join(output, 'installed-failure.json'), JSON.stringify({ error: String(error), writes, errors, captures }, null, 2));
  throw error;
} finally {
  try { for (const context of browser.contexts()) await context.unrouteAll({ behavior: 'wait' }); }
  finally { await chrome.close(); }
}
assert.deepEqual(writes, []); assert.deepEqual(errors, []);
const capturePassed = captures.length === 2 && captures.every(capture => capture.passed);
await writeFile(join(output, 'installed-result.json'), JSON.stringify({ passed: capturePassed, runtimePassed: true, capturePassed, captures, installedReadOnly: true, projectId, writes, errors,
  actualSlotCatalog: true, actualRoute: true, missingOwnerOnly: true, captureMode: 'cdp-visible-view', defaultProjectRouteNotSwitchedByThisTask: true, realPluginNotInstalledByThisTest: true }, null, 2));
console.log('PASS installed read-only project.content entry/catalog/missing owner/recovery navigation/wide/narrow geometry/unchanged settings. No Start/Stop/installation/settings writes. ' + output);
assert(capturePassed, 'Installed visible screenshot checks remain failed; see captures in ' + join(output, 'installed-result.json'));
