import assert from 'node:assert/strict';
import { createRequire } from 'node:module';

const { chromium } = createRequire(import.meta.url)(process.argv[2]);
const base = 'http://127.0.0.1:5207';
const task = '/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/d32863e9-6c0b-4d0e-a73d-8240569cfdaf';
const runUrl = `${base}/api${task}/process-run`;
async function read() {
  const result = await fetch(runUrl);
  assert(result.ok, 'Cannot read installed task');
  return result.json();
}
const before = await read();
assert.equal(before.status, 'WaitingForFeedback', 'The installed task is no longer in technical wait; the fixture can still verify the button');
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
try {
  const page = await browser.newPage({ viewport: null });
  const writes = [];
  await page.route('**/api/**', route => {
    if (route.request().method() === 'GET') return route.continue();
    writes.push(route.request().method());
    return route.abort('blockedbyclient');
  });
  await page.goto(base + task);
  const button = page.getByLabel('Ожидание внутреннего ремонта').getByRole('button', { name: 'Продолжить этап', exact: true });
  await button.waitFor();
  assert(await button.isEnabled());
  const after = await read();
  assert.equal(after.id, before.id);
  assert.equal(after.currentStageExecutionId, before.currentStageExecutionId);
  assert.equal(after.pendingInteractionId, before.pendingInteractionId);
  assert.equal(after.status, before.status);
  assert.deepEqual(writes, []);
  console.log('PASS: the installed task shows an enabled continuation button; real run and interaction unchanged, no click.');
} finally { await browser.close(); }
