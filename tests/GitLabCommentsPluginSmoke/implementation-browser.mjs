import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [base, projectId, folder] = process.argv.slice(2), output = resolve(folder);
assert(output.includes(join('artifacts', 'gitlab-comments')), 'Mutations are isolated-fixture only');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null }), page = await context.newPage(); page.setDefaultTimeout(30000);
const errors = [], requests = []; page.on('pageerror', error => errors.push(error.message));
page.on('request', request => { if (request.method() === 'POST' && request.url().includes('/api/')) requests.push({ path: new URL(request.url()).pathname, body: request.postDataJSON() }); });
await context.route('**/*', route => new URL(route.request().url()).origin === new URL(base).origin ? route.continue() : route.abort());
const widget = page.locator('tg-gitlab-comments');
const area = widget.getByRole('article', { name: 'Обсуждение d-5', exact: true });
const settled = () => page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.subscriptions && !node.loading && !node.refreshing && !node.connectionLoading && !node.analysis.loading && !node.analysis.submitting && !node.reviewRequests.inFlight.size && !node.reviewSubmitting && !node.busy && !node.modelLoading; });
async function open() { await widget.evaluate(node => node.context = { ...node.context, active: true }); await settled(); }
async function refresh() { await widget.evaluate(node => node.load()); await settled(); }
async function geometry(name) {
  const result = await area.evaluate(node => {
    const nodes = [...node.querySelectorAll('*')].filter(node => node.getClientRects().length);
    return { overflow: document.documentElement.scrollWidth > innerWidth + 1,
      inputs: nodes.filter(node => node.matches('textarea,input,select')).map(node => getComputedStyle(node).fontSize),
      buttons: nodes.filter(node => node.matches('button')).map(node => getComputedStyle(node).fontSize),
      clipped: nodes.filter(node => node.matches('button,label,select') && node.scrollWidth > node.clientWidth + 3).map(node => node.getAttribute('aria-label') ?? node.textContent.trim()) };
  });
  assert.equal(result.overflow, false, name); assert(result.inputs.every(size => parseFloat(size) >= 16), name);
  assert(result.buttons.every(size => parseFloat(size) >= 14), name); assert.deepEqual(result.clipped, [], name);
  await area.screenshot({ path: join(output, name + '.png') }); return { name, ...result };
}
try {
  await page.goto(base); await open();
  await area.getByRole('button', { name: 'Разобрать с ИИ', exact: true }).click();
  const model = area.getByRole('combobox', { name: 'Модель разбора', exact: true });
  await model.waitFor({ state: 'visible' });
  await model.selectOption('fixture/reviewer'); await area.getByRole('combobox', { name: 'Режим разбора', exact: true }).selectOption('exact');
  await area.getByRole('button', { name: 'Сохранить для сценария', exact: true }).click();
  await page.waitForFunction(() => { const node = document.querySelector('tg-gitlab-comments'); return node?.model === 'fixture/reviewer' && node.variant === 'exact' && !node.modelLoading; });
  let releaseAdmission, admissionArrived;
  const heldAdmission = new Promise(resolve => releaseAdmission = resolve), arrivedAdmission = new Promise(resolve => admissionArrived = resolve);
  await context.route('**/subscriptions/*/reviews', async route => { const response = await route.fetch(); admissionArrived(); await heldAdmission; await route.fulfill({ response }); }, { times: 1 });
  await area.getByRole('button', { name: 'Разобрать с ИИ', exact: true }).click();
  await arrivedAdmission;
  await area.getByRole('status', { name: 'Сохранение запроса разбора', exact: true }).waitFor();
  assert(await area.getByRole('button', { name: 'Разобрать с ИИ', exact: true }).isDisabled());
  const unrelated = widget.getByRole('article', { name: 'Обсуждение d-7', exact: true });
  assert(await unrelated.getByRole('button', { name: 'Ответить', exact: true }).isEnabled(), 'Readonly review admission must not freeze unrelated thread');
  await unrelated.getByRole('button', { name: 'Ответить', exact: true }).click();
  assert.equal(await widget.evaluate(host => host.busy), false);
  await unrelated.getByRole('button', { name: 'Ответить', exact: true }).screenshot({ path: join(output, 'review-admission-neighbor-available.png') });
  releaseAdmission();
  await settled();
  // Exercise the normal background projection update. Do not disable its timer
  // or issue overlapping host.load() calls from an async browser predicate.
  await area.getByRole('button', { name: 'Ответить ИИ', exact: true }).waitFor({ timeout: 60000 }); await settled();
  let release, entered;
  const hold = new Promise(resolve => release = resolve), started = new Promise(resolve => entered = resolve);
  const slow = async route => { entered(); await hold; await route.continue(); };
  await context.route('**/implementations?*', slow);
  const loading = widget.evaluate(node => node.load()); await started;
  assert(await widget.evaluate(host => host.analysis.loading), 'Implementation state is loading independently');
   assert(await area.getByRole('button', { name: 'Исправить с ИИ', exact: true }).isDisabled(), 'Dependent acceptance waits for confirmed state');
  release(); await loading; await context.unroute('**/implementations?*', slow); await settled();
  const initial = await area.locator('.analysis-turn').last().getAttribute('data-review-id');
  await area.getByRole('button', { name: 'Ответить ИИ', exact: true }).click();
  const draft = 'Уточнение человека: **проверить null**, не менять протокол.\n\n- Сохранить соседние изменения\n- Объяснить проверку\n\n```cs\nvar value = input ?? fallback;\n```\n\n' + 'ДлинноеРусскоеИмяПараметра'.repeat(12);
  const field = area.getByRole('textbox', { name: 'Уточнение анализа d-5', exact: true }); await field.fill(draft);
  await page.reload(); await open(); assert.equal(await field.inputValue(), draft, 'Reload preserves exact draft');
  let lostReply = false;
  await context.route('**/subscriptions/*/reviews', async route => {
    if (route.request().method() === 'POST' && route.request().postDataJSON().parentReviewId && !lostReply) { lostReply = true; await route.fetch(); return route.abort('failed'); }
    return route.continue();
  });
  await area.getByRole('button', { name: 'Отправить уточнение ИИ', exact: true }).click(); await settled();
  await page.waitForFunction(() => {
    const job = document.querySelector('tg-gitlab-comments')?.subscriptions?.[0]?.reviews?.filter(job => job.discussionId === 'd-5').at(-1);
    return job?.parentReviewId && job.status === 'Answered';
  });
  await refresh();
  const follow = requests.find(request => request.body.parentReviewId === initial);
  assert(follow && follow.body.text === draft, 'Follow-up carries exact parent and human text');
  assert.equal(requests.filter(request => request.path.endsWith('/implementations')).length, 0, 'Reply does not accept implementation');
  await area.locator('.analysis-human').last().waitFor(); const checks = [await geometry('dialogue-wide')];
  // Confirm cancellation must not create a host action.
  page.once('dialog', dialog => dialog.dismiss()); await area.getByRole('button', { name: 'Исправить с ИИ', exact: true }).click();
  assert.equal(requests.filter(request => request.path.endsWith('/implementations')).length, 0);
  let lostFix = false;
  await context.route('**/subscriptions/*/implementations', async route => {
    if (route.request().method() === 'POST' && !lostFix) { lostFix = true; await route.fetch(); return route.abort('failed'); }
    return route.continue();
  });
  page.once('dialog', dialog => dialog.accept()); await area.getByRole('button', { name: 'Исправить с ИИ', exact: true }).click(); await settled();
  await area.getByText('Поручение в очереди', { exact: true }).waitFor();
  await page.reload(); await open(); await area.getByText('Поручение в очереди', { exact: true }).waitFor();
  const fixed = requests.filter(request => request.path.endsWith('/implementations')); assert.equal(fixed.length, 1, 'Lost acceptance reply/reload creates one intent');
  assert.notEqual(fixed[0].body.requestId, follow.body.requestId); assert.notEqual(fixed[0].body.reviewId, initial);
  await page.request.post(base + '/fixture/run'); await refresh();
  await area.getByText('Исполнитель вернул результат', { exact: true }).waitFor();
  await area.getByText('Проверки и ограничения', { exact: true }).click();
  await area.getByText('controlled fixture; real bounded fixture edit; unrelated human-note.txt preserved; no native provider-generated code', { exact: true }).waitFor();
  const evidence = await (await page.request.get(base + '/fixture/fix-evidence')).json();
  assert.equal(evidence.code, 'public object Read(object input) => input?.ToString();\n');
  assert.equal(evidence.human, 'unrelated human work\n');
  checks.push(await geometry('implementation-result-wide'));
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 920 } });
  await page.waitForFunction(() => innerWidth < 650); checks.push(await geometry('implementation-result-narrow'));
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  assert(!requests.some(request => /\/(replies|deletions|mark)(\/|$)/.test(request.path)), 'Dialogue does not post GitLab reply or change local marks');
  assert.deepEqual(errors, []);
  await writeFile(join(output, 'implementation-browser-result.json'), JSON.stringify({ passed: true, checks, requests, lostReply, lostFix, scopedReviewAdmission: true, errors }, null, 2));
  console.log('PASS visible Chrome: exact dialogue, draft/reload, lost replies, explicit acceptance/cancel, execution result, wide/narrow. ' + output);
} catch (error) {
  await writeFile(join(output, 'implementation-browser-failure.json'), JSON.stringify({ error: error.message, errors, requests, state: await widget.evaluate(node => ({ error: node.error, analysisError: node.analysis?.error, pending: node.analysis?.pending,
    currentReview: node.subscriptions?.[0]?.reviews?.filter(job => job.discussionId === 'd-5'), analysisLoading: node.analysis?.loading, analysisAvailable: node.analysis?.available,
    reviewIntents: node.reviewRequests?.pending, reviewInFlight: [...(node.reviewRequests?.inFlight ?? [])],
    controls: [...(node.shadowRoot.querySelector('[aria-label="Обсуждение d-5"]')?.querySelectorAll('button') ?? [])].map(button => ({ text: button.textContent.trim(), label: button.getAttribute('aria-label'), disabled: button.disabled })) })).catch(() => null) }, null, 2));
  await page.screenshot({ path: join(output, 'implementation-browser-failure.png') }); throw error;
} finally { await browser.close(); }
