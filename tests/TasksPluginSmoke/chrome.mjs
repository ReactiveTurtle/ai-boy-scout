import { join } from 'node:path';
import { launchChrome } from '../ProjectContentSmoke/chrome.mjs';

export async function launchTasksChrome(chromium, output, label) {
  const mode = process.env.TASKS_CHROME_MODE ?? 'automation';
  if (!['automation', 'normal'].includes(mode)) throw new Error('TASKS_CHROME_MODE must explicitly be automation or normal.');
  if (mode === 'normal') {
    process.env.PROJECT_CONTENT_CHROME_MODE = 'normal';
    return launchChrome(chromium, join(output, label));
  }
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  return { browser, close: () => browser.close() };
}
