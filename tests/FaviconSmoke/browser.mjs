import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

assert.ok(process.env.BOY_SCOUT_VERIFY_SESSION, 'Run through scripts/invoke-verify.ps1.');
const { chromium } = await import(pathToFileURL(process.env.PLAYWRIGHT_MODULE ??
  resolve(process.env.LOCALAPPDATA, 'Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs')));
const browser = await chromium.launch({ channel: 'chrome', headless: false, args: ['--start-maximized'] });
const context = await browser.newContext({ viewport: null });
const page = await context.newPage();
const source = resolve('src/TodoGraph.WebApp/public');
const output = resolve('artifacts/favicon');
mkdirSync(output, { recursive: true });
try {
  if (process.argv.includes('--write-ico')) {
    // ICO supports PNG frames: use Chrome's SVG rasterizer, without adding dependencies.
    await page.setContent(`<img width="32" height="32" src="data:image/svg+xml;base64,${readFileSync(resolve(source, 'favicon.svg')).toString('base64')}">`);
    const image = page.locator('img');
    await image.evaluate(image => image.decode());
    const png = await image.screenshot({ omitBackground: true });
    const header = Buffer.alloc(22);
    header.writeUInt16LE(1, 2);
    header.writeUInt16LE(1, 4);
    header[6] = header[7] = 32;
    header.writeUInt16LE(1, 10);
    header.writeUInt16LE(32, 12);
    header.writeUInt32LE(png.length, 14);
    header.writeUInt32LE(22, 18);
    writeFileSync(resolve(source, 'favicon.ico'), Buffer.concat([header, png]));
    console.log('Generated matching 32px ICO fallback.');
  } else {
    const origin = process.env.TODOGRAPH_URL ?? 'http://127.0.0.1:5207';
    await page.goto(origin, { waitUntil: 'networkidle' });
    assert.equal(await page.title(), 'TodoGraph');
    for (const [type, filename] of [['image/svg+xml', 'favicon.svg'], ['image/x-icon', 'favicon.ico']]) {
      const link = page.locator(`link[rel="icon"][type="${type}"]`);
      const href = await link.getAttribute('href');
      assert.equal(href, `${filename}?v=4`);
      const response = await context.request.get(new URL(href, page.url()).href);
      assert.equal(response.status(), 200);
      assert.match(response.headers()['content-type'], /image\//);
      assert.deepEqual(await response.body(), readFileSync(resolve(source, filename)));
    }
    await page.screenshot({ path: resolve(output, 'app.png'), fullPage: true });
    // Capture browser chrome as well: the favicon lives in the tab, outside the page.
    const desktop = resolve(output, 'chrome-tab.png').replaceAll("'", "''");
    execFileSync('powershell.exe', ['-NoProfile', '-Command', `
      Add-Type -AssemblyName System.Windows.Forms
      Add-Type -AssemblyName System.Drawing
      $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
      $bitmap = New-Object System.Drawing.Bitmap $bounds.Width,$bounds.Height
      $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
      $graphics.CopyFromScreen($bounds.Location,[System.Drawing.Point]::Empty,$bounds.Size)
      $bitmap.Save('${desktop}',[System.Drawing.Imaging.ImageFormat]::Png)
      $graphics.Dispose()
      $bitmap.Dispose()
    `]);
    const cdp = await context.newCDPSession(page);
    const { windowId } = await cdp.send('Browser.getWindowForTarget');
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { windowState: 'normal' } });
    await cdp.send('Browser.setWindowBounds', { windowId, bounds: { width: 520, height: 900 } });
    await page.screenshot({ path: resolve(output, 'app-narrow.png'), fullPage: true });
    const preview = await context.newPage();
    await preview.goto(origin, { waitUntil: 'domcontentloaded' });
    await preview.setContent(`<body style="background:#eee;display:flex;gap:32px;padding:32px">
      ${['svg', 'ico'].map(extension => `<div style="display:flex;gap:32px">
        ${[16, 32, 64].map(size => `<img width="${size}" height="${size}" src="${origin}/favicon.${extension}?v=4">`).join('')}
      </div>`).join('')}
    </body>`);
    await preview.locator('img').evaluateAll(images => Promise.all(images.map(image => image.decode())));
    await preview.screenshot({ path: resolve(output, 'icon-sizes.png') });
    console.log('PASS: installed SVG and ICO match source; both decode at 16/32/64px; visible Chrome screenshots: ' + output);
  }
} finally {
  await browser.close();
}
