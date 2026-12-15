import { spawn } from 'node:child_process';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

// Diagnostic use of ordinary visible Chrome, not a headless/other-browser fallback.
// Own fresh profile and spawned PID only; never attaches to or stops the user's Chrome.
export async function normalChrome(chromium, output) {
  const profile = join(output, 'normal-chrome-profile'); await mkdir(profile, { recursive: false });
  const child = spawn(join(process.env.PROGRAMFILES, 'Google/Chrome/Application/chrome.exe'), [
    '--start-maximized', '--no-first-run', '--no-default-browser-check', '--remote-debugging-port=0', '--user-data-dir=' + profile, 'about:blank',
  ], { stdio: 'ignore' });
  let endpoint, browser;
  try {
    const deadline = Date.now() + 20000;
    while (Date.now() < deadline) {
      try { const port = Number((await readFile(join(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0]); if (port > 0) { endpoint = 'http://127.0.0.1:' + port; break; } } catch { /* bounded startup readiness */ }
      await new Promise(resolve => setTimeout(resolve, 100));
    }
    if (!endpoint) throw new Error('Normal Chrome did not expose its owned debug endpoint.');
    browser = await chromium.connectOverCDP(endpoint, { timeout: 15000 });
    const context = browser.contexts()[0]; const page = context.pages()[0] ?? await context.newPage();
    // Prove ordinary renderer/navigation BEFORE involving TodoGraph or route delays.
    await page.goto('data:text/html,<title>Boy Scout owned Chrome probe</title><h1>Проверка Chrome</h1>', { waitUntil: 'domcontentloaded', timeout: 15000 });
    if (await page.title() !== 'Boy Scout owned Chrome probe') throw new Error('Normal Chrome renderer did not navigate.');
    await page.screenshot({ path: join(output, 'normal-chrome-probe.png'), timeout: 5000 });
    await writeFile(join(output, 'normal-chrome.json'), JSON.stringify({ passed: true, pid: child.pid, endpoint, ordinaryChrome: true, viewport: null }));
    return { browser, context, page };
  } catch (error) {
    await writeFile(join(output, 'normal-chrome.json'), JSON.stringify({ passed: false, pid: child.pid, endpoint, error: error.message }));
    await browser?.close().catch(() => {}); if (!child.killed) child.kill(); throw error;
  }
}
