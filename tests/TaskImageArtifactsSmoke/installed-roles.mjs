import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdir } from 'node:fs/promises';
import { resolve } from 'node:path';

// Read-only verification of the installed UI. No role assignment or task action is permitted by this script.
const { chromium } = createRequire(import.meta.url)(process.argv[2]);
const base = 'http://127.0.0.1:5207';
const task = '/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/d32863e9-6c0b-4d0e-a73d-8240569cfdaf';
const evidence = resolve('artifacts/task-image-artifacts');
await mkdir(evidence, { recursive: true });
const before = await (await fetch(base + '/api' + task + '/process-run')).json();
assert(before.artifacts.length > 0 && before.artifacts.every(item => Object.hasOwn(item, 'role')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const page = await browser.newPage({ viewport: null });
  const writes = [];
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.route('**/api/**', route => {
    if (route.request().method() === 'GET') return route.continue();
    writes.push(route.request().method());
    return route.abort('blockedbyclient');
  });
  await page.goto(base + task);
  await page.getByRole('tab', { name: 'Артефакты', exact: true }).click();
  const panel = page.locator('#task-artifacts-panel');
  await panel.locator('.artifact-entry:not(.image-entry)').first().click();
  await panel.locator('app-artifact-role select').first().waitFor();
  const selects = panel.locator('app-artifact-role select');
  assert(await selects.count() > 0);
  assert.deepEqual(await selects.first().locator('option').evaluateAll(items => items.map(item => item.value)), ['Reference', 'Result', 'Material', '']);
  assert.equal(await selects.first().evaluate(el => getComputedStyle(el).fontSize), '16px');
  assert.equal(await panel.locator('app-artifact-role small').first().evaluate(el => getComputedStyle(el).fontSize), '14px');
  await selects.first().scrollIntoViewIfNeeded();
  await page.screenshot({ path: resolve(evidence, 'installed-roles-wide.png') });
  // Additional explicit responsive case; normal browser launch is maximized with viewport:null.
  await page.setViewportSize({ width: 390, height: 844 });
  assert(await panel.locator('app-artifact-role').evaluateAll(items => items.every(el => el.scrollWidth <= el.clientWidth)));
  await selects.first().scrollIntoViewIfNeeded();
  await page.screenshot({ path: resolve(evidence, 'installed-roles-narrow.png') });
  assert.deepEqual(writes, []);
  assert.deepEqual(errors, []);
  console.log('PASS: installed API exposes roles; visible Chrome shows the role controls and explanations at wide/narrow sizes, with no task writes. Evidence: ' + evidence);
} finally { await browser.close(); }
