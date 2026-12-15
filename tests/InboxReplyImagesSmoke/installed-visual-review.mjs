import assert from 'node:assert/strict';
import { createRequire } from 'node:module';

const { chromium } = createRequire(import.meta.url)(process.argv[2]);
const base = 'http://127.0.0.1:5207';
const task = '/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/d32863e9-6c0b-4d0e-a73d-8240569cfdaf';
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const page = await browser.newPage({ viewport: null });
  const writes = []; const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.route('**/api/**', async route => {
    if (route.request().method() === 'GET') return route.continue();
    writes.push(route.request().method());
    return route.abort('blockedbyclient');
  });
  const read = async () => {
    const r = await page.request.get(`${base}/api${task}/process-run`);
    assert(r.ok()); return r.json();
  };
  const before = await read();
  assert.equal(before.status, 'WaitingForUser');
  assert.deepEqual(before.currentInboxForm.actions.map(a => a.id), ['review-yes', 'review-no']);
  await page.goto(`${base}/inbox`);
  const card = page.locator('app-inbox-card').filter({ hasText: /TRAVELLINE-34756/ });
  for (const target of [card, page.locator('app-stage-interaction')]) {
    if (target !== card) await page.goto(base + task);
    for (const name of ['Принять результат', 'Нужны доработки']) {
      const button = target.getByRole('button', { name, exact: true });
      await button.waitFor();
      assert(await button.isEnabled());
    }
    assert.equal(await target.getByRole('textbox', { name: 'Ваш ответ', exact: true }).count(), 0);
  }
  const after = await read();
  assert.equal(after.pendingInteractionId, before.pendingInteractionId);
  assert.equal(after.status, before.status);
  assert.deepEqual(writes, []);
  assert.deepEqual(errors, []);
  console.log('PASS installed visual review in Inbox and task page: two actions, no text field, no actual reply.');
} finally {
  await browser.close();
}
