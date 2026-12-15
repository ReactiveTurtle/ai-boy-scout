const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const { chromium } = require(process.env.PLAYWRIGHT_MODULE || path.join(require('node:os').homedir(), '.config/opencode/node_modules/playwright'));
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');

(async () => {
  const base = process.argv[2] || 'http://127.0.0.1:5207';
  const output = path.resolve('artifacts/rule-review-flow/installed-' + Date.now()); fs.mkdirSync(output, { recursive: true });
  const get = async route => { const response = await fetch(base + route); assert.equal(response.status, 200); return response.json(); };
  const projects = await get('/api/projects'); assert.ok(projects.length);
  const policies = await Promise.all(projects.map(async project => ({ project, review: await get(`/api/projects/${project.id}/rule-review`) })));
  const selected = policies.find(item => item.review.policy) || policies[0];
  const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
  try {
    const context = await browser.newContext({ viewport: null }), page = await context.newPage();
    const writes = [], errors = [];
    await page.route('**/api/**', async route => {
      if (!['GET', 'HEAD'].includes(route.request().method())) { writes.push(route.request().url()); await route.abort(); }
      else await route.continue();
    });
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(`${base}/projects/${selected.project.id}/rules`);
    const boundary = page.getByRole('group', { name: 'Граница обязательного ревью', exact: true });
    await boundary.waitFor();
    const mode = boundary.getByRole('checkbox', { name: 'Защищённые этапы выбираются явно, независимо от типа связи', exact: true });
    assert.equal(await mode.isChecked(), selected.review.policy?.explicitBoundary ?? true);
    if (selected.review.policy) {
      assert.ok(Array.isArray(selected.review.policy.protectedStageIds));
      assert.equal(await mode.isDisabled(), selected.review.policy.explicitBoundary);
    }
    await boundary.scrollIntoViewIfNeeded(); await page.screenshot({ path: path.join(output, 'installed-boundary.png') });
    assert.deepEqual(await get(`/api/projects/${selected.project.id}/rule-review`), selected.review);
    assert.deepEqual(writes, []); assert.deepEqual(errors, []);
    fs.writeFileSync(path.join(output, 'result.json'), JSON.stringify({ projectId: selected.project.id, policyPresent: !!selected.review.policy, explicitBoundary: selected.review.policy?.explicitBoundary ?? null, writes, errors }, null, 2));
    console.log(`PASS installed boundary: live API mode/IDs agree with visible Chrome UI; no writes, policy unchanged. Evidence: ${output}`);
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
