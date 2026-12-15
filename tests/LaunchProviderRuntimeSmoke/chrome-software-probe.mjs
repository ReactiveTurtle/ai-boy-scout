import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const output = resolve('artifacts/worktree-launch-status', 'chrome-software-' + randomUUID());
await mkdir(output);
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs')));
process.env.PROJECT_CONTENT_CHROME_MODE = 'normal';
const result = { passed: false, mode: 'ordinary-visible-Chrome-CDP', disableGpu: true, output };
console.log('Software-rendering diagnostic: ' + output);
let owned;
try {
  owned = await launchChrome(chromium, output, { disableGpu: true });
  const context = await owned.browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  const page = await context.newPage(); page.setDefaultTimeout(10000); page.setDefaultNavigationTimeout(10000);
  await page.setContent('<!doctype html><html lang="ru"><title>Chrome software-rendering diagnostic</title><body><h1>Проверка видимого Chrome без GPU</h1><button onclick="this.textContent=\'Готово\'">Проверить</button></body></html>');
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  result.window = await cdp.send('Browser.getWindowBounds', { windowId });
  result.version = await cdp.send('Browser.getVersion');
  const browserCdp = await owned.browser.newBrowserCDPSession();
  const info = await browserCdp.send('SystemInfo.getInfo'); result.gpu = info.gpu;
  result.frames = await page.evaluate(async () => {
    const samples = []; let active = true;
    const frames = new Promise(done => { const tick = time => { if (!active) return; samples.push(time); if (samples.length === 5) done(true); else requestAnimationFrame(tick); }; requestAnimationFrame(tick); });
    let timer; const completed = await Promise.race([frames, new Promise(done => { timer = setTimeout(() => done(false), 2000); })]);
    clearTimeout(timer); active = false;
    return { completed, samples, visibility: document.visibilityState, focused: document.hasFocus(), width: innerWidth, height: innerHeight };
  });
  console.log(JSON.stringify({ window: result.window, frames: result.frames }));
  assert(result.frames.completed, 'Five animation frames did not arrive within the existing 2s probe budget.');
  await page.getByRole('button', { name: 'Проверить', exact: true }).click();
  assert.equal(await page.getByRole('button').innerText(), 'Готово'); result.trustedClick = true;
  for (const fullPage of [false, true]) {
    await page.screenshot({ path: join(output, fullPage ? 'full-page.png' : 'visible-window.png'), fullPage, timeout: 10000 });
    result[fullPage ? 'fullPageCapture' : 'viewportCapture'] = true;
  }
  result.passed = true;
} catch (error) { result.failure = error.stack; process.exitCode = 1; }
finally {
  await owned?.close().catch(error => { result.closeError = error.message; process.exitCode = 1; });
  await writeFile(join(output, 'result.json'), JSON.stringify(result, null, 2));
  console.log(JSON.stringify(result, null, 2));
}
