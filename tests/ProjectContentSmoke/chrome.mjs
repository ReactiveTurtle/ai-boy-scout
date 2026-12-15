import { spawn } from 'node:child_process';
import { access, mkdir, readFile } from 'node:fs/promises';
import { resolve } from 'node:path';

/** Explicit ordinary-Chrome diagnostic, never an automatic browser/headless fallback. */
export async function launchChrome(chromium, output, { startupTimeout = 20000, disableGpu = false } = {}) {
  if (!Number.isSafeInteger(startupTimeout) || startupTimeout < 1000 || startupTimeout > 60000) throw new Error('Chrome startup timeout must be between 1000 and 60000ms.');
  if (typeof disableGpu !== 'boolean') throw new Error('disableGpu must be an explicit boolean for the owned diagnostic process.');
  const graphicsArgs = disableGpu ? ['--disable-gpu'] : [];
  if (process.env.PROJECT_CONTENT_CHROME_MODE !== 'normal') {
    const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized', ...graphicsArgs] });
    return { browser, close: () => browser.close() };
  }
  const executable = resolve(process.env.PROGRAMFILES, 'Google/Chrome/Application/chrome.exe'); await access(executable);
  const profile = resolve(output, 'normal-chrome-profile'); await mkdir(profile, { recursive: true });
  const child = spawn(executable, ['--start-maximized', '--no-first-run', '--no-default-browser-check',
    '--remote-debugging-address=127.0.0.1', '--remote-debugging-port=0', '--user-data-dir=' + profile, ...graphicsArgs, 'about:blank'], { stdio: 'ignore' });
  try {
    const deadline = Date.now() + startupTimeout; let port;
    while (Date.now() < deadline) {
      try { port = Number((await readFile(resolve(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0]); if (port > 0) break; } catch { }
      // Ordinary Chrome can hand off to a re-executed process (observed with
      // --do-not-de-elevate). A zero launcher exit is not failed readiness.
      if (child.exitCode !== null && child.exitCode !== 0) throw new Error('Owned ordinary Chrome exited before CDP was ready: ' + child.exitCode);
      await new Promise(resolve => setTimeout(resolve, 100));
    }
    if (!port) throw new Error('Owned ordinary Chrome did not expose CDP; inspect this exact profile before retry: ' + profile);
    const browser = await chromium.connectOverCDP('http://127.0.0.1:' + port, { timeout: Math.max(30000, startupTimeout) });
    return { browser, close: async () => {
      try {
        // Closing a CDP client alone need not close a re-executed ordinary browser.
        // This endpoint comes only from the newly owned profile, never a user browser.
        const control = await browser.newBrowserCDPSession(); await control.send('Browser.close');
      } finally { await browser.close(); if (child.exitCode === null) child.kill(); }
    } };
  } catch (error) { if (child.exitCode === null) child.kill(); throw error; }
}
