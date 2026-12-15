import { spawn } from 'node:child_process';
import { access, mkdir, readFile } from 'node:fs/promises';
import { resolve } from 'node:path';

export async function launchChrome(chromium, output) {
  if (process.env.EXTERNAL_CHAT_OWNED_CHROME_OUTPUT) {
    const owned = resolve(process.env.EXTERNAL_CHAT_OWNED_CHROME_OUTPUT);
    if (!owned.startsWith(resolve('artifacts/external-chat/installed-feed-'))) throw new Error('Reuse only the owned installed-feed diagnostic Chrome.');
    const [port, path] = (await readFile(resolve(owned, 'normal-chrome-profile/DevToolsActivePort'), 'utf8')).trim().split(/\r?\n/);
    const response = await fetch(`http://127.0.0.1:${Number(port)}/json/version`, { signal: AbortSignal.timeout(5000) });
    const version = await response.json();
    const url = new URL(version.webSocketDebuggerUrl);
    if (url.hostname !== '127.0.0.1' || Number(url.port) !== Number(port) || url.pathname !== path) throw new Error('Owned Chrome endpoint identity changed.');
    return chromium.connectOverCDP(url.href, { timeout: 15000 });
  }
  if (process.env.EXTERNAL_CHAT_CHROME_MODE !== 'normal') return chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const executable = resolve(process.env.PROGRAMFILES, 'Google/Chrome/Application/chrome.exe'); await access(executable);
  const profile = resolve(output, 'normal-chrome-profile'); await mkdir(profile, { recursive: true });
  // Ordinary visible Chrome, a dedicated owned profile, no switch to another browser or headless.
  const child = spawn(executable, ['--start-maximized', '--no-first-run', '--no-default-browser-check', '--remote-debugging-port=0', '--user-data-dir=' + profile, 'about:blank'], { stdio: 'ignore' });
  try {
    const deadline = Date.now() + 20000; let port;
    while (Date.now() < deadline) {
      try { port = Number((await readFile(resolve(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0]); if (port > 0) break; } catch { }
      // Windows Chrome may hand off to a browser child and exit its launcher with 0.
      if (child.exitCode !== null && child.exitCode !== 0) throw new Error('The owned ordinary Chrome launcher failed with exit code ' + child.exitCode);
      await new Promise(resolve => setTimeout(resolve, 100));
    }
    if (!port) throw new Error('The owned ordinary Chrome process did not expose CDP.');
    // Measured fresh Chrome/Playwright startup can exceed the old 30s default.
    // This is a bounded readiness budget, not a browser/security fallback.
    const browser = await chromium.connectOverCDP('http://127.0.0.1:' + port, { timeout: 60000 });
    const disconnect = browser.close.bind(browser);
    browser.close = async () => {
      try { const session = await browser.newBrowserCDPSession(); await session.send('Browser.close'); }
      catch { /* The owned browser may close the transport before acknowledging Browser.close. */ }
      finally { await disconnect().catch(() => {}); }
    };
    return browser;
  } catch (error) { if (child.exitCode === null) child.kill(); throw error; }
}
