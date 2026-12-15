import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { createRequire } from 'node:module';
import { mkdir } from 'node:fs/promises';
import { resolve } from 'node:path';

// Run through scripts/invoke-verify.ps1; owns only this fixture/browser, never the installed application.
const { chromium } = createRequire(import.meta.url)(process.argv[2]);
const fixture = spawn('dotnet', ['run', '--project', 'tests/TaskImageArtifactsSmoke', '--', '--serve'], { stdio: ['pipe', 'pipe', 'pipe'] });
let browser;
let output = '';
fixture.stderr.on('data', data => process.stderr.write(data));
const evidence = resolve('artifacts/task-image-artifacts/browser');
await mkdir(evidence, { recursive: true });
try {
  const base = await new Promise((ready, reject) => {
    const timeout = setTimeout(() => reject(new Error('Fixture startup timeout: ' + output)), 90000);
    fixture.on('exit', code => { clearTimeout(timeout); reject(new Error(`Fixture exited ${code}: ${output}`)); });
    fixture.stdout.on('data', data => {
      output += data;
      const match = output.match(/FIXTURE (http:\/\/127\.0\.0\.1:\d+)/);
      if (match) { clearTimeout(timeout); ready(match[1]); }
    });
  });
  const meta = await (await fetch(base + '/fixture')).json();
  browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  const page = await browser.newPage({ viewport: null });
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  let popups = 0;
  page.on('popup', () => popups++);
  // Only unrelated integrations are stubbed. Task, run, chronology and all image requests hit real HTTP/SQLite.
  await page.route('**/api/**', async route => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/processes' || path === '/api/inbox') return route.fulfill({ json: [] });
    if (path === '/api/inbox/status') return route.fulfill({ json: { connected: true } });
    if (path.endsWith('/application')) return route.fulfill({ status: 204 });
    return route.continue();
  });
  await page.goto(`${base}/projects/${meta.projectId}/tasks/${meta.taskId}`);
  await page.getByRole('tab', { name: 'Артефакты', exact: true }).click();
  const panel = page.locator('#task-artifacts-panel');
  await panel.locator('.image-entry img').last().waitFor();
  assert.equal(await panel.locator('.image-entry img').count(), 2, 'Attachments and agent images must both appear');
  assert.equal(await panel.getByRole('heading', { name: 'Артефакты пока не опубликованы' }).count(), 0);
  await page.waitForFunction(() => [...document.querySelectorAll('#task-artifacts-panel .image-entry img')].every(img => img.complete && img.naturalWidth > 0));
  assert.equal(await panel.getByRole('heading', { name: 'Эталон', exact: true }).count(), 1);
  assert.equal(await panel.getByRole('heading', { name: 'Результат', exact: true }).count(), 1);
  const roles = panel.locator('.image-preview select');
  assert.equal(await panel.locator('app-artifact-review app-artifact-role select').inputValue(), 'Material');
  const chooseImage = async index => {
    const entry = panel.locator('.image-entry').nth(index);
    if (!await entry.isVisible()) await panel.getByRole('button', { name: 'К списку артефактов', exact: true }).click();
    await entry.click();
    await page.waitForFunction(el => el.getAttribute('aria-current') === 'true', await entry.elementHandle());
    await panel.locator('.image-preview').waitFor();
  };
  const chooseDocument = async () => {
    const entry = panel.locator('.artifact-entry:not(.image-entry)').first();
    if (!await entry.isVisible()) await panel.getByRole('button', { name: 'К списку артефактов', exact: true }).click();
    await entry.click();
    await panel.locator('app-artifact-review').waitFor();
  };
  await chooseImage(0); assert.equal(await roles.inputValue(), 'Reference');
  await chooseImage(1); assert.equal(await roles.inputValue(), 'Result');
  const dialog = page.getByRole('dialog', { name: 'Просмотр изображений', exact: true });
  const openImage = async (button, keyboard = false) => {
    // Workspace list entries select an image; the large preview opens its original.
    const entryIndex = await button.evaluate(el => [...el.parentElement.querySelectorAll('.image-entry')].indexOf(el));
    if (entryIndex >= 0) {
      const imageId = await button.locator('img').getAttribute('src');
      const entries = panel.locator('.image-entry');
      let index = -1;
      for (let i = 0; i < await entries.count(); i++) if (await entries.nth(i).locator('img').getAttribute('src') === imageId) index = i;
      await chooseImage(index);
      button = panel.locator('.image-preview .image-open');
    }
    const original = new URL(await button.locator('img').getAttribute('src'), base).href;
    const url = page.url();
    if (keyboard) { await button.focus(); await page.keyboard.press('Enter'); }
    else await button.click();
    await dialog.waitFor();
    await page.waitForFunction(() => {
      const img = document.querySelector('dialog[open] .image-stage img');
      return img?.complete && img.naturalWidth > 0;
    });
    assert.equal(await dialog.locator('.image-stage img').evaluate(img => img.src), original);
    assert.equal(await dialog.locator('.image-stage img').evaluate(img => img.naturalWidth), 320);
    assert.equal(page.url(), url, 'Image opening navigated away from the app');
  };
  const closeImage = async (mode = 'button') => {
    if (mode === 'escape') await page.keyboard.press('Escape');
    else if (mode === 'backdrop') await page.mouse.click(1, 1);
    else await dialog.getByRole('button', { name: 'Закрыть', exact: true }).click();
    await dialog.waitFor({ state: 'detached' });
  };
  const buttons = panel.locator('.image-entry');
  assert.match(await buttons.nth(0).innerText(), /^Вложение/);
  assert.match(await buttons.nth(1).innerText(), /^Скриншот/);
  await openImage(buttons.nth(0));
  assert.equal(await dialog.getByRole('status').innerText(), '1 из 2');
  assert(await dialog.getByRole('button', { name: 'Предыдущее', exact: true }).isDisabled());
  await page.keyboard.press('Shift+Tab');
  assert(await page.evaluate(() => !!document.activeElement?.closest('dialog[open]')), 'Focus escaped the modal');
  await page.locator('#task-progress-tab').evaluate(el => el.focus());
  assert(await page.evaluate(() => !!document.activeElement?.closest('dialog[open]')), 'Background is not inert');
  await dialog.getByRole('button', { name: 'Следующее', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('dialog[open] .position')?.textContent.trim() === '2 из 2');
  assert(await dialog.getByRole('button', { name: 'Следующее', exact: true }).isDisabled());
  await page.keyboard.press('ArrowLeft');
  await page.waitForFunction(() => document.querySelector('dialog[open] .position')?.textContent.trim() === '1 из 2');
  await page.keyboard.press('ArrowLeft');
  assert.equal(await dialog.getByRole('status').innerText(), '1 из 2', 'Previous crossed the first-image boundary');
  await page.keyboard.press('ArrowRight');
  await page.waitForFunction(() => document.querySelector('dialog[open] .position')?.textContent.trim() === '2 из 2');
  await page.keyboard.press('ArrowRight');
  assert.equal(await dialog.getByRole('status').innerText(), '2 из 2', 'Next crossed the last-image boundary');
  await dialog.screenshot({ path: resolve(evidence, 'viewer-wide.png') });
  await closeImage('escape');
  assert(await panel.locator('.image-preview .image-open').evaluate(el => el === document.activeElement), 'Closing did not restore opener focus');
  await openImage(buttons.nth(1), true);
  assert.equal(await dialog.getByRole('status').innerText(), '2 из 2', 'Opening the second image reset selection');
  await closeImage();
  await openImage(buttons.nth(0));
  await closeImage('backdrop');
  assert.equal(await buttons.first().evaluate(el => getComputedStyle(el).fontSize), '14px');
  await page.screenshot({ path: resolve(evidence, 'wide.png'), fullPage: true });
  // Explicit responsive scenario only; the normal launch above has no artificial viewport.
  await page.setViewportSize({ width: 390, height: 844 });
  assert.equal(await panel.evaluate(el => el.scrollWidth <= el.clientWidth), true, 'Gallery overflows on narrow screen');
  assert.equal(await panel.locator('.image-preview h2').evaluate(el => el.scrollWidth <= el.clientWidth), true, 'Long Russian caption overflows');
  assert.equal(await roles.first().evaluate(el => getComputedStyle(el).fontSize), '16px');
  assert.equal(await panel.locator('app-artifact-role small').first().evaluate(el => getComputedStyle(el).fontSize), '14px');
  assert.equal(await panel.locator('app-artifact-role').evaluateAll(items => items.every(el => el.scrollWidth <= el.clientWidth)), true, 'Role control or explanation overflows');
  await page.screenshot({ path: resolve(evidence, 'narrow.png'), fullPage: true });
  await openImage(buttons.nth(0));
  assert.equal(await dialog.evaluate(el => el.scrollWidth <= el.clientWidth && el.getBoundingClientRect().height <= window.innerHeight), true, 'Viewer overflows the narrow screen');
  assert.equal(await dialog.locator('h2').evaluate(el => getComputedStyle(el).fontSize), '18px');
  assert.equal(await dialog.getByRole('button', { name: 'Закрыть', exact: true }).evaluate(el => getComputedStyle(el).fontSize), '14px');
  await dialog.screenshot({ path: resolve(evidence, 'viewer-narrow.png') });
  await closeImage();
  const unavailable = route => route.fulfill({ status: 404 });
  await page.route('**/image', unavailable);
  await chooseImage(1);
  await panel.locator('.image-preview .image-open').click();
  await dialog.getByRole('alert').waitFor();
  await dialog.getByRole('button', { name: 'Предыдущее', exact: true }).click();
  await page.waitForFunction(() => document.querySelector('dialog[open] .image-stage img')?.naturalWidth === 320);
  await closeImage();
  await page.unroute('**/image', unavailable);
  const saveRole = page.waitForResponse(response => response.request().method() === 'PUT' && response.url().endsWith('/role'));
  await chooseImage(1);
  await roles.selectOption('Material');
  assert.equal((await saveRole).status(), 200);
  await panel.getByRole('button', { name: 'К списку артефактов', exact: true }).click();
  await panel.getByRole('heading', { name: 'Материалы', exact: true }).waitFor();
  await page.reload();
  await page.getByRole('tab', { name: 'Артефакты', exact: true }).click();
  await panel.getByRole('heading', { name: 'Материалы', exact: true }).waitFor();
  await chooseImage(1);
  assert.equal(await roles.inputValue(), 'Material', 'Role was not retained after reload');
  await chooseDocument();
  const saveDocumentRole = page.waitForResponse(response => response.request().method() === 'PUT' && response.url().endsWith('/role'));
  await panel.locator('app-artifact-review app-artifact-role select').selectOption('Reference');
  assert.equal((await saveDocumentRole).status(), 200);
  await page.reload();
  await page.getByRole('tab', { name: 'Артефакты', exact: true }).click();
  await chooseDocument();
  await page.waitForFunction(() => document.querySelector('#task-artifacts-panel app-artifact-review app-artifact-role select')?.value === 'Reference');
  await panel.locator('app-artifact-review app-artifact-role').scrollIntoViewIfNeeded();
  await page.screenshot({ path: resolve(evidence, 'roles-document-narrow.png') });
  await chooseImage(0);
  await roles.scrollIntoViewIfNeeded();
  await page.screenshot({ path: resolve(evidence, 'roles-saved-narrow.png') });
  await page.getByRole('tab', { name: 'История', exact: true }).click();
  const history = page.locator('#task-timeline-panel');
  await history.locator('details.artifact').first().waitFor();
  const imageHistory = history.locator('details.artifact').filter({ hasText: 'Скриншот.png' });
  assert.equal(await imageHistory.count(), 2, 'Current and historical image entries missing');
  for (const item of await imageHistory.all()) {
    await item.locator('summary').click();
    await openImage(item.locator('app-task-image-list .image-open'));
    await closeImage();
    assert.equal(await item.locator('pre').count(), 0, 'Image displayed as base64 text');
  }
  await page.goto(`${base}/projects/${meta.projectId}/tasks/${meta.unstartedId}`);
  await page.getByRole('tab', { name: 'Артефакты', exact: true }).click();
  await panel.locator('.image-entry img').waitFor();
  assert.equal(await panel.locator('.image-entry img').count(), 1, 'Unstarted task attachments missing');
  assert.equal(await panel.getByRole('heading', { name: 'Назначение не указано', exact: true }).count(), 1, 'Legacy upload was treated as a reference');
  await openImage(panel.locator('.image-entry'));
  assert(await dialog.getByRole('button', { name: 'Предыдущее', exact: true }).isDisabled());
  assert(await dialog.getByRole('button', { name: 'Следующее', exact: true }).isDisabled());
  await closeImage();
  const saveInputRole = page.waitForResponse(response => response.request().method() === 'PUT' && response.url().endsWith('/role'));
  await roles.selectOption('Material');
  assert.equal((await saveInputRole).status(), 200);
  await panel.getByRole('button', { name: 'К списку артефактов', exact: true }).click();
  await panel.getByRole('heading', { name: 'Материалы', exact: true }).waitFor();
  assert.equal(popups, 0, 'Image viewer opened a new browser tab');
  assert.deepEqual(errors, []);
  console.log('PASS visible Chrome: explicit role groups, image and unstarted-input role edits through real HTTP/SQLite retained after reload, Markdown role, unknown legacy input, wide/narrow typography, image viewer and history. Evidence: ' + evidence);
} finally {
  await browser?.close();
  fixture.kill();
  if (fixture.exitCode === null) await once(fixture, 'exit');
}
