import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { resolve, join, sep } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const [playwright, base = 'http://127.0.0.1:5207'] = process.argv.slice(2).filter(value => value !== '--candidate-ui');
const candidate = process.argv.includes('--candidate-ui');
const output = resolve('artifacts/plugin-workshop/image-restore-' + Date.now()); await mkdir(output, { recursive: true });
const response = await fetch(base + '/api/workshop/chats', { signal: AbortSignal.timeout(15000) }); assert(response.ok);
const catalog = await response.json();
const chat = catalog.items.find(item => !['Queued', 'CreatingChat', 'Running', 'Uncertain', 'Unconfirmed'].includes(item.status));
assert(chat, 'Requires an existing inactive chat; never creates one.');
const { chromium } = await import(pathToFileURL(playwright));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const writes = [], errors = [];
try {
  const context = await browser.newContext({ viewport: null });
  await context.route('**/*', route => {
    const request = route.request(), url = new URL(request.url());
    if (url.origin !== base) return route.abort();
    if (url.pathname.startsWith('/api/') && !['GET', 'HEAD', 'OPTIONS'].includes(request.method())) { writes.push(url.pathname); return route.abort(); }
    if (url.pathname === '/__owned-image-restore') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><title>Owned image restore fixture</title>' });
    if (candidate && url.pathname === '/workshop') return route.fulfill({ path: resolve('src/TodoGraph.Api/wwwroot/index.html'), contentType: 'text/html' });
    if (candidate && /\.(js|css)$/.test(url.pathname)) {
      const root = resolve('src/TodoGraph.Api/wwwroot'), file = resolve(root, '.' + url.pathname);
      assert(file.startsWith(root + sep));
      return route.fulfill({ path: file, contentType: url.pathname.endsWith('.js') ? 'text/javascript' : 'text/css' });
    }
    return route.continue();
  });
  const page = await context.newPage(); page.setDefaultTimeout(20000); page.on('pageerror', error => errors.push(error.message));
  await page.goto(base + '/__owned-image-restore');
  const key = `todograph:plugin-workshop:v1:${chat.projectId}:images:restore-owned-tab:${chat.id}`;
  await page.evaluate(async ({ chat, key }) => {
    sessionStorage.setItem('todograph:workshop:owner', chat.projectId);
    sessionStorage.setItem(`todograph:plugin-workshop:v1:${chat.projectId}:selected`, chat.id);
    sessionStorage.setItem('todograph:workshop:image-tab', 'restore-owned-tab');
    sessionStorage.setItem(`todograph:plugin-workshop:v1:${chat.projectId}:draft:${chat.id}`, 'Текст сохранён при ошибке восстановления');
    await new Promise((resolve, reject) => {
      const request = indexedDB.open('todograph-workshop-images', 1);
      request.onupgradeneeded = () => request.result.createObjectStore('files');
      request.onerror = () => reject(request.error);
      request.onsuccess = () => {
        const db = request.result, transaction = db.transaction('files', 'readwrite');
        transaction.objectStore('files').put([new File(['owned-original-bytes'], 'restore-original.png', { type: 'image/png' })], key);
        transaction.oncomplete = () => { db.close(); resolve(); };
        transaction.onabort = () => { db.close(); reject(transaction.error); };
      };
    });
  }, { chat, key });
  // An actual native DataError from an invalid read key in our isolated browser only.
  // No fake [] return, database deletion, downgrade, or production API writes.
  await context.addInitScript(() => {
    const original = IDBObjectStore.prototype.get;
    let injected = false;
    IDBObjectStore.prototype.get = function (...args) {
      if (!injected && this.name === 'files' && this.transaction.db.name === 'todograph-workshop-images') {
        injected = true;
        return original.call(this, NaN);
      }
      return original.apply(this, args);
    };
  });
  await page.goto(base + '/workshop');
  const widget = page.locator('app-workshop-page'), text = widget.getByRole('textbox', { name: 'Сообщение мастерской', exact: true });
  await text.waitFor();
  await page.waitForFunction(() => document.querySelector('.composer [role="alert"]')?.textContent.includes('DataError:'));
  const reason = await widget.locator('.composer [role=alert]').textContent();
  assert(reason.includes('Локальные данные не очищались.')); assert(!reason.includes('Не удалось получить ответ сервера.'));
  assert.equal(await text.inputValue(), 'Текст сохранён при ошибке восстановления');
  assert(await widget.getByRole('button', { name: 'Отправить', exact: true }).isDisabled());
  await page.screenshot({ path: join(output, 'restore-error-wide.png') });
  const cdp = await context.newCDPSession(page), { windowId } = await cdp.send('Browser.getWindowForTarget');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 560, height: 950 } });
  await page.waitForFunction(() => innerWidth < 650);
  await widget.getByRole('button', { name: 'Повторить загрузку вложений', exact: true }).scrollIntoViewIfNeeded();
  assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
  await page.screenshot({ path: join(output, 'restore-error-narrow.png') });
  await widget.getByRole('button', { name: 'Повторить загрузку вложений', exact: true }).click();
  const restored = widget.getByRole('button', { name: 'Удалить изображение restore-original.png', exact: true }); await restored.waitFor();
  assert.equal(await widget.locator('.composer [role=alert]').count(), 0);
  assert.equal(await text.inputValue(), 'Текст сохранён при ошибке восстановления');
  const restoredBytes = await page.evaluate(key => new Promise((resolve, reject) => {
    const request = indexedDB.open('todograph-workshop-images', 1);
    request.onerror = () => reject(request.error);
    request.onsuccess = () => {
      const db = request.result, transaction = db.transaction('files', 'readonly'), read = transaction.objectStore('files').get(key);
      transaction.oncomplete = async () => { db.close(); resolve(await read.result[0].text()); };
      transaction.onabort = () => { db.close(); reject(transaction.error); };
    };
  }), key);
  assert.equal(restoredBytes, 'owned-original-bytes');
  await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'maximized' } });
  await page.screenshot({ path: join(output, 'restore-recovered-wide.png') });
  assert.deepEqual(writes, []); assert.deepEqual(errors, []);
  await writeFile(join(output, 'result.json'), JSON.stringify({ passed: true, target: candidate ? 'candidate' : 'installed', nativeFailure: 'native get(NaN) DataError (owned fixture only)', reason, restoredBytes, writes, errors }, null, 2));
  console.log('PASS image restore native DataError/name/message, visible recovery, original bytes/text preserved, no production writes. ' + output);
} catch (error) {
  for (const page of browser.contexts().flatMap(context => context.pages())) await page.screenshot({ path: join(output, 'failure.png') }).catch(() => {});
  throw error;
} finally { await browser.close(); }
