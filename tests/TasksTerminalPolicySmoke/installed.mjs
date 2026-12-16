import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION || !process.env.PLAYWRIGHT_MODULE || !process.argv[2]) throw new Error('Use invoke-verify + PLAYWRIGHT_MODULE + NEW output.');
const output = resolve(process.argv[2]); await mkdir(output, { recursive: false });
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const base = 'http://127.0.0.1:5207', errors = [], writes = [], checks = []; let page;
try {
  const context = await browser.newContext({ viewport: null, reducedMotion: 'reduce' });
  await context.route('**/*', route => { const request = route.request(), url = new URL(request.url()); if (url.origin !== base) return route.abort(); if (request.method() !== 'GET') { writes.push(url.pathname); return route.abort(); } return route.continue(); });
  page = await context.newPage(); page.setDefaultTimeout(45000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/tasks', { waitUntil: 'domcontentloaded' });
  const main = page.locator('tg-tasks'), monitor = page.locator('tg-jira-monitor'), editor = page.locator('tg-jira-status-settings');
  await monitor.waitFor(); await page.waitForFunction(node => node.snapshot && !node.reading, await monitor.elementHandle());
  const before = await page.evaluate(async () => { const read = async path => { const response = await fetch(path); if (!response.ok) throw new Error('Read failed: ' + path); return response.json(); }; return { plugin: await read('/api/plugin-catalog/tasks'), settings: await read('/api/plugins/tasks/board/jira/statuses'), monitor: await read('/api/plugins/tasks/board/jira/monitor') }; });
  assert.equal(before.plugin.version, '0.1.29'); assert(before.settings.items.length > 0);
  const linked = before.monitor.monitor.items.find(row => row.issue.id === '1206367');
  assert(linked?.worktree, 'Supplied task link must remain intact');
  await main.getByRole('button', { name: 'Настройки', exact: true }).click();
  await main.getByRole('button', { name: 'Статусы и цвета', exact: true }).click();
  await editor.getByRole('checkbox').first().waitFor();
  assert.equal(await editor.getByRole('checkbox').count(), before.settings.items.length);
  for (const row of before.settings.items) assert.equal(await editor.locator(`[data-status-id="${row.id}"] input[type=checkbox]`).isChecked(), !!row.terminal);
  assert.equal(await editor.getByRole('button', { name: 'Сохранить настройки статусов', exact: true }).isDisabled(), true);
  checks.push('Installed0.1.29 exposes terminal checkboxes matching saved policy; no selection inferred or saved');
  await editor.getByText('Отметьте завершающие статусы:', { exact: false }).waitFor();
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  assert.equal((await cdp.send('Browser.getWindowBounds', { windowId })).bounds.windowState, 'maximized');
  await editor.getByRole('heading', { name: 'Порядок и цвета статусов', exact: false }).scrollIntoViewIfNeeded();
  const png = await cdp.send('Page.captureScreenshot', { format: 'png', fromSurface: true, captureBeyondViewport: false }); await writeFile(join(output, 'installed-terminal-policy.png'), Buffer.from(png.data, 'base64'));
  const geometry = await editor.evaluate(node => ({ overflow: document.documentElement.scrollWidth > innerWidth + 1,
    labels: [...node.shadowRoot.querySelectorAll('.status-terminal-choice')].map(item => ({ size: getComputedStyle(item).fontSize, fits: item.getBoundingClientRect().right <= innerWidth })) }));
  assert.equal(geometry.overflow, false); assert(geometry.labels.every(row => parseFloat(row.size) >= 14 && row.fits));
  await page.reload({ waitUntil: 'domcontentloaded' }); await main.getByRole('button', { name: 'Настройки', exact: true }).click(); await main.getByRole('button', { name: 'Статусы и цвета', exact: true }).click();
  await editor.getByRole('checkbox').first().waitFor();
  const after = await page.evaluate(async () => ({ settings: await (await fetch('/api/plugins/tasks/board/jira/statuses')).json(), monitor: await (await fetch('/api/plugins/tasks/board/jira/monitor')).json() }));
  assert.deepEqual(after.settings, before.settings); assert.deepEqual(after.monitor.monitor.items.find(row => row.issue.id === '1206367').worktree, linked.worktree);
  checks.push('Reload retains settings; supplied Jira task/worktree link unchanged; no POST'); assert.deepEqual(errors, []); assert.deepEqual(writes, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, installed: true, version: before.plugin.version, readOnly: true, checks, geometry, terminalSelected: before.settings.items.filter(row => row.terminal).length, totalStored: after.monitor.monitor.items.length, suppliedLinkUnchanged: true, errors, writes }, null, 2));
  console.log('PASS installed terminal settings read-only maximized Chrome.');
} catch (error) { await writeFile(join(output, 'failure.json'), JSON.stringify({ error: error.message, errors, writes }, null, 2)); if (page) await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {}); throw error; }
finally { await browser.close(); }
