import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';

if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
const output = resolve('artifacts/wish10/discovery');
await mkdir(output, { recursive: true });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const context = await browser.newContext({ viewport: null });
  const page = await context.newPage();
  await page.goto('http://127.0.0.1:5207');
  await page.waitForLoadState('networkidle');
  const projectLink = page.getByRole('button', { name: 'Открыть проект TodoGraph', exact: true });
  console.log('Project links', await projectLink.count());
  if (await projectLink.count() === 1) {
    await projectLink.click();
    await page.waitForLoadState('networkidle');
    await page.locator('tg-contribution-slot,tg-contribution-slot-v2').first().waitFor({ state: 'attached', timeout: 30000 });
    await page.waitForFunction(() => [...document.querySelectorAll('*')].some(element => element.shadowRoot?.querySelector('tg-worktree-catalog')) || document.querySelector('tg-worktree-catalog'), { timeout: 30000 }).catch(() => {});
  }
  await page.screenshot({ path: join(output, 'live.png'), fullPage: true });
  await writeFile(join(output, 'screen.txt'), await page.locator('body').innerText());
  console.log((await page.locator('body').innerText()).slice(-18000));
  await page.route('**/api/plugin-catalog?*', route => route.abort('failed'));
  const result = await page.evaluate(async () => {
    const slots = [];
    const scan = root => {
      for (const element of root.querySelectorAll('*')) {
        if (['tg-contribution-slot', 'tg-contribution-slot-v2'].includes(element.localName)) slots.push(element);
        if (element.shadowRoot) scan(element.shadowRoot);
      }
    };
    scan(document);
    for (const slot of slots) { await slot.controller?.refresh(); await slot.updateComplete; }
    return { slots: slots.length, errors: slots.filter(slot => slot.discovery.error).length,
      messages: slots.filter(slot => slot.discovery.error).map(slot => slot.discovery.error) };
  });
  await writeFile(join(output, 'controlled-failure.json'), JSON.stringify(result, null, 2));
  await page.screenshot({ path: join(output, 'controlled-catalog-failure.png'), fullPage: true });
  console.log(JSON.stringify(result, null, 2));
} finally { await browser.close(); }
