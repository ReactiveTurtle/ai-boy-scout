import assert from 'node:assert/strict';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1. This check creates one empty user session.');
const base = process.argv[2] ?? 'http://127.0.0.1:5207';
const output = resolve(process.argv[3] ?? 'artifacts/user-session-create-installed'); await mkdir(output, { recursive: true });
const captureOnly = process.argv[4] === '--capture';
const expectedVersion = process.argv.find(argument => argument.startsWith('--version='))?.slice(10) ?? '0.2.1';
const receiptPath = process.argv.find(argument => argument.startsWith('--receipt='))?.slice(10) ?? join(output, 'result.json');
const checkTitleLayout = process.argv.includes('--title-layout');
const prior = captureOnly ? JSON.parse(await readFile(receiptPath, 'utf8')) : null;
const root = resolve('.'), same = (a, b) => a.replaceAll('\\', '/').replace(/\/+$/, '').toLowerCase() === b.replaceAll('\\', '/').replace(/\/+$/, '').toLowerCase();
async function get(path) { const response = await fetch(base + path); assert(response.ok, `${path}: HTTP ${response.status}`); return response.json(); }
const catalog = await get('/api/plugins');
assert(catalog.plugins.some(item => item.id === 'session-manager' && item.version === expectedVersion && !item.ownerProjectId), `Installed common ${expectedVersion} not confirmed`);
const projects = await get('/api/plugins/session-manager/creation-projects');
let chosen;
for (const project of projects.filter(item => item.available)) {
  const directories = await get(`/api/plugins/session-manager/projects/${project.id}/creation-directories`);
  const directory = directories.find(item => same(item.directory, root));
  if (directory) { chosen = { project, directory }; break; }
}
assert(chosen, 'Current repository is not available through registered host admission; no arbitrary project fallback');
const modelList = await get(`/api/plugins/session-manager/projects/${chosen.project.id}/creation-models?directory=${encodeURIComponent(chosen.directory.directory)}`);
const model = modelList.find(item => item.id === 'openai/gpt-6.1-sol') ?? modelList.find(item => item.id.startsWith('openai/')) ?? modelList[0];
assert(model, 'No available chat model; no create submitted');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ?? resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const writes = [], errors = []; let receipt;
try {
  const context = await browser.newContext({ viewport: null });
  if (captureOnly) {
    assert(prior?.passed && prior.receipt?.state === 'Completed', 'Confirmed prior creation required for read-only capture');
    await context.addInitScript(creation => {
      const draft = { title: creation.title, projectId: creation.projectId, directory: creation.directory, model: creation.model, variant: creation.variant ?? '' };
      const intent = { requestId: creation.requestId, projectId: creation.projectId, title: creation.title, directory: creation.directory, model: creation.model, variant: creation.variant };
      localStorage.setItem('todograph:user-session-create:v1', JSON.stringify({ draft, intent }));
    }, prior.receipt);
  }
  const creationPath = `/api/plugins/session-manager/projects/${chosen.project.id}/creations`;
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (!['GET', 'HEAD', 'OPTIONS'].includes(request.method())) {
      if (captureOnly) return route.abort();
      if (url.pathname !== creationPath || request.method() !== 'POST') return route.abort();
      writes.push({ path: url.pathname, body: request.postDataJSON() });
    }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(60000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/extensions/session-manager');
  const panel = page.locator('tg-session-manager'); await panel.getByRole('button', { name: 'Новая сессия', exact: true }).click();
  const form = panel.locator('tg-user-session-create');
  if (!captureOnly) {
    const title = 'Проверка создания пользовательской сессии · ' + new Date().toLocaleString('ru-RU');
    await form.getByRole('textbox', { name: 'Название сессии', exact: true }).fill(title);
    await form.getByRole('combobox', { name: 'Проект', exact: true }).selectOption(chosen.project.id);
    await form.getByRole('combobox', { name: 'Рабочая копия', exact: true }).selectOption(chosen.directory.directory);
    await form.getByRole('combobox', { name: 'Модель', exact: true }).selectOption(model.id);
    await form.getByRole('combobox', { name: 'Режим модели', exact: true }).selectOption('');
    await page.screenshot({ path: join(output, 'installed-form-wide.png') });
    await form.getByRole('button', { name: 'Создать пустую сессию', exact: true }).click();
    await panel.getByText('Сообщений пока нет', { exact: true }).waitFor();
    await page.screenshot({ path: join(output, 'installed-created-wide.png') });
    await panel.getByRole('button', { name: 'Новая сессия', exact: true }).click();
  }
  await form.getByText('Сессия создана. Модель не запускалась.', { exact: true }).waitFor();
  receipt = await form.evaluate(node => node.creation);
  assert.equal(receipt.chat.chatId, captureOnly ? prior.receipt.chat.chatId : await panel.evaluate(node => node.selected.chatId)); assert.equal(receipt.model, model.id); assert(same(receipt.directory, root));
  const chatId = receipt.chat.chatId;
  const history = await get(`/api/plugins/session-manager/chats/${chatId}/messages?limit=10`); assert.equal(history.messages.length, 0);
  await page.reload(); await panel.getByRole('button', { name: 'Новая сессия', exact: true }).click();
  await form.getByText('Сессия создана. Модель не запускалась.', { exact: true }).waitFor();
  assert.equal(await form.evaluate(node => node.creation.chat.chatId), chatId, 'Reload changed creation identity');
  await page.waitForFunction(() => {
    const form = document.querySelector('tg-session-manager')?.shadowRoot.querySelector('tg-user-session-create');
    return form?.projects && form.directories && form.models && !form.projectLoading && !form.directoryLoading && !form.modelLoading;
  });
  assert.equal(await form.evaluate(node => node.directoryError || node.modelError || node.projectError), '');
  if (checkTitleLayout) await titleGeometry();
  const cdp = await context.newCDPSession(page); const { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } }); await page.waitForFunction(() => innerWidth < 600);
  await form.locator('.receipt').scrollIntoViewIfNeeded();
  assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
  assert(await form.evaluate(node => [...node.shadowRoot.querySelectorAll('input,select')].every(field => parseFloat(getComputedStyle(field).fontSize) === 16)));
  if (checkTitleLayout) { await titleGeometry(); await form.getByRole('textbox', { name: 'Название сессии', exact: true }).scrollIntoViewIfNeeded(); await page.screenshot({ path: join(output, 'installed-form-narrow.png') }); await form.locator('.receipt').scrollIntoViewIfNeeded(); }
  await page.screenshot({ path: join(output, 'installed-success-narrow.png') });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } }); await cdp.detach(); await page.waitForFunction(() => innerWidth > 900);
  if (checkTitleLayout) await titleGeometry();
  await form.scrollIntoViewIfNeeded(); await page.screenshot({ path: join(output, 'installed-final.png') });
  assert.equal(writes.length, captureOnly ? 0 : 1, 'Unexpected repeated create or other native action'); assert.deepEqual(errors, []);
  await writeFile(join(output, captureOnly ? 'capture-result.json' : 'result.json'), JSON.stringify({ passed: true, receipt, model: model.id, writes, errors, prompts: 0, wideNarrow: true, emptyChatRetained: true }, null, 2));
  console.log(`PASS installed ${expectedVersion} actual host/native creation, empty transcript, durable reload, visible Chrome wide/narrow. One empty user session retained: ` + chatId + '. ' + output);
  async function titleGeometry() {
    const data = await form.evaluate(node => {
      const fields = node.shadowRoot.querySelector('.fields'), title = fields.querySelector('input'), project = fields.querySelector('select');
      return { fullTitleRow: title.getBoundingClientRect().width >= fields.getBoundingClientRect().width - 1,
        parametersBelow: title.getBoundingClientRect().bottom < project.getBoundingClientRect().top,
        titleFits: innerWidth <= 1100 || title.scrollWidth <= title.clientWidth + 1 };
    });
    assert(data.fullTitleRow && data.parametersBelow && data.titleFits, JSON.stringify(data));
  }
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'installed-failure.png') }).catch(() => {});
  await writeFile(join(output, 'failure.json'), JSON.stringify({ error: error.message, receipt, writes, errors }, null, 2));
  throw error;
} finally { await browser.close(); }
