import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile, lstat } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE) throw new Error('Use invoke-verify.ps1 and PLAYWRIGHT_MODULE.');
const [outputArgument, packageArgument, projectId, requestId] = process.argv.slice(2);
const apiOnly = process.argv.includes('--api-only');
assert(outputArgument && packageArgument && projectId && requestId, 'Pass a new output, checked package, projectId and existing requestId.');
const output = resolve(outputArgument), candidate = resolve(packageArgument);
await mkdir(output, { recursive: false });
const base = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207', prefix = `/api/plugins/git-worktrees/projects/${projectId}`;
const result = { projectId, requestId, writes: [], errors: [], layouts: [], liveRecoveryRechecked: false };
let owned, page;
try {
  async function get(path) { const response = await fetch(base + path, { signal: AbortSignal.timeout(15000) }); assert(response.ok, `${path}: ${response.status}`); return response.json(); }
  const manifest = JSON.parse(await readFile(join(candidate, 'plugin.json'), 'utf8'));
  const plugin = (await get('/api/plugins')).plugins.find(plugin => plugin.id === 'git-worktrees');
  assert.equal(plugin?.version, manifest.version); result.version = plugin.version;
  const project = (await get('/api/projects')).find(project => project.id === projectId); assert(project);
  const initial = (await get(prefix + '/removal-queue')).items.find(job => job.requestId === requestId);
  assert(initial?.state === 'Unknown' && initial.recovery?.state === 'AwaitingDecision', 'Inspect the existing addressed blocked recovery, never create one in live data.');
  result.directory = initial.directory;
  const digest = value => createHash('sha256').update(value).digest('hex');
  for (const file of ['GitWorktrees.Plugin.dll', 'PluginSupport.dll', 'ModuleContracts.dll']) {
    assert.equal(digest(await readFile(join('artifacts/todo-graph/plugins/git-worktrees', file))), digest(await readFile(join(candidate, file))), 'Installed checked backend dependency: ' + file);
  }
  const remote = await fetch(base + plugin.contributions.find(value => value.element === 'tg-worktree-catalog').entry, { signal: AbortSignal.timeout(15000) }); assert(remote.ok);
  assert.equal(digest(Buffer.from(await remote.arrayBuffer())), digest(await readFile(join(candidate, 'ui/main.js'))));
  const git = (...arguments_) => execFileSync('git', ['--no-optional-locks', '-C', project.fullPath, ...arguments_], { encoding: 'utf8', timeout: 15000 });
  const exists = async path => { try { const stat = await lstat(path); return { directory: stat.isDirectory(), link: stat.isSymbolicLink() }; } catch (error) { if (error.code === 'ENOENT') return null; throw error; } };
  async function snapshot() {
    const records = git('worktree', 'list', '--porcelain', '-z').split('\0\0'), path = initial.directory.replaceAll('\\', '/').toLowerCase();
    return { branchHead: git('rev-parse', '--verify', 'refs/heads/' + initial.branch).trim(),
      registration: records.find(record => record.split('\0')[0].slice(9).replaceAll('\\', '/').toLowerCase() === path),
      directory: await exists(initial.directory), gitfile: await exists(join(initial.directory, '.git')) };
  }
  const before = await snapshot(); assert(before.directory && !before.gitfile && before.registration);
  result.apiAndPackagePassed = true;
  if (!apiOnly) {
    const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
    owned = await launchChrome(chromium, output);
    const context = await owned.browser.newContext({ viewport: null });
    page = await context.newPage(); page.setDefaultTimeout(30000);
    page.on('pageerror', error => result.errors.push(error.message));
    await context.route('**/*', route => {
      const request = route.request(), url = new URL(request.url());
      if (['http:', 'https:'].includes(url.protocol) && url.origin !== new URL(base).origin) return route.abort();
      if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { result.writes.push({ path: url.pathname, method: request.method() }); return route.abort(); }
      return route.continue();
    });
    const catalog = page.locator('tg-worktree-catalog');
    const row = catalog.locator('.worktree-card').filter({ has: page.locator('tg-worktree-remove') }).filter({ hasText: initial.branch });
    const widget = row.locator('tg-worktree-remove'), modal = widget.getByRole('dialog', { name: 'Удаление worktree', exact: true });
    async function open() {
      await widget.locator('.removal-trigger').click(); await modal.waitFor();
      await modal.getByText(initial.directory, { exact: true }).waitFor();
      assert(await modal.getByRole('button', { name: 'Проверить заново', exact: true }).isEnabled());
      assert.equal(await modal.getByRole('button', { name: 'Архивировать остатки и продолжить', exact: true }).count(), 0, 'Saved assessment must not silently become new destructive authority');
    }
    async function shot(name) {
      const layout = await modal.evaluate(dialog => {
        const rect = dialog.getBoundingClientRect();
        return { width: innerWidth, height: innerHeight, rootSize: getComputedStyle(document.documentElement).fontSize,
          inside: rect.left >= 0 && rect.right <= innerWidth + 1 && rect.top >= 0 && rect.bottom <= innerHeight + 1,
          overflow: dialog.scrollWidth > dialog.clientWidth + 2 || document.documentElement.scrollWidth > innerWidth + 1,
          controls: [...dialog.querySelectorAll('button')].filter(node => node.getClientRects().length).map(node => ({ text: node.textContent.trim(), size: parseFloat(getComputedStyle(node).fontSize), clipped: node.scrollWidth > node.clientWidth + 2 })) };
      });
      assert(layout.inside && !layout.overflow && layout.controls.every(control => control.size >= 14 && !control.clipped), JSON.stringify(layout));
      result.layouts.push({ name, ...layout }); await page.screenshot({ path: join(output, name + '.png'), fullPage: true, timeout: 10000 });
    }
    await page.goto(`${base}/projects/${projectId}`); await open(); await shot('installed-path-fix-wide');
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 940 } });
    await page.waitForFunction(() => innerWidth < 650); await shot('installed-path-fix-narrow');
    await page.evaluate(() => document.documentElement.style.fontSize = '125%'); await shot('installed-path-fix-narrow-125');
    await page.evaluate(() => document.documentElement.style.fontSize = '');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    await page.waitForFunction(() => innerWidth >= 650);
    await modal.getByRole('button', { name: 'Закрыть', exact: true }).click(); await page.reload(); await open(); await shot('installed-path-fix-final');
  }
  assert.deepEqual((await get(prefix + '/removal-queue')).items.find(job => job.requestId === requestId), initial);
  assert.deepEqual(await snapshot(), before); assert.deepEqual(result.errors, []); assert.deepEqual(result.writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, ...result, browserPassed: !apiOnly, targetGitUnchanged: true, existingQuestionUnchanged: true }, null, 2));
  console.log(`PASS installed path fix read-only ${apiOnly ? 'API/package/target snapshot (browser NOT checked)' : 'UI/API'}: ` + output);
} catch (error) {
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: false, error: error.stack, ...result }, null, 2));
  throw error;
} finally { if (owned) await owned.close(); }
