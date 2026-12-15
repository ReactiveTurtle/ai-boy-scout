import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve(process.env.COMPACT_OUTPUT ?? `artifacts/worktree-compact/frame-probe-${Date.now()}`);
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
const results = [];
// Explicit comparison, not an automatic fallback. Both modes use visible Google
// Chrome, fresh owned profiles, maximized real windows and viewport:null.
for (const mode of ['playwright', 'normal']) {
  process.env.PROJECT_CONTENT_CHROME_MODE = mode === 'normal' ? 'normal' : '';
  const folder = join(output, mode); await mkdir(folder, { recursive: true });
  const result = { mode }; results.push(result);
  let owned;
  try {
    owned = await launchChrome(chromium, folder);
    const context = await owned.browser.newContext({ viewport: null });
    const page = await context.newPage();
    await page.setContent('<!doctype html><html lang="ru"><title>Проверка кадров Chrome</title><body><h1>Проверка кадров Chrome — без TodoGraph</h1><button onclick="this.textContent=\'Готово\'">Проверить</button></body></html>');
    const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
    result.window = await cdp.send('Browser.getWindowBounds', { windowId });
    result.frames = await page.evaluate(async () => {
      const samples = []; let active = true;
      const frames = new Promise(done => { const tick = time => { if (!active) return; samples.push(time); if (samples.length === 5) done('five frames'); else requestAnimationFrame(tick); }; requestAnimationFrame(tick); });
      const outcome = await Promise.race([frames, new Promise(done => setTimeout(() => done('no five frames within 2s'), 2000))]); active = false;
      return { samples, outcome, visible: document.visibilityState, focused: document.hasFocus(), width: innerWidth, height: innerHeight, userAgent: navigator.userAgent };
    });
    try { await page.getByRole('button', { name: 'Проверить', exact: true }).click({ timeout: 5000 }); result.click = await page.getByRole('button').innerText(); }
    catch (error) { result.clickError = error.message; }
    try { await page.screenshot({ path: join(folder, 'blank.png'), timeout: 5000 }); result.screenshot = true; }
    catch (error) { result.screenshotError = error.message; }
  } catch (error) { result.failure = error.stack; }
  finally { await owned?.close().catch(error => result.closeError = error.message); }
}
await writeFile(join(output, 'result.json'), JSON.stringify(results, null, 2));
console.log(JSON.stringify({ output, results }, null, 2));
