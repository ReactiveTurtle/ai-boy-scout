import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const root = fileURLToPath(new URL('../../', import.meta.url));
const fontPath = 'fonts/material-symbols-rounded-10ecc147.woff2';
const sha256 = '3a0c75876e6e161f9afc145472130c25f5490c9434c0d5217d8745d155aa6183';

export async function checkLocalFontFiles() {
  const font = await readFile(resolve(root, 'src/TodoGraph.WebApp/public', fontPath));
  assert.equal(font.subarray(0, 4).toString('ascii'), 'wOF2');
  assert.equal(font.length, 5402952);
  assert.equal(createHash('sha256').update(font).digest('hex'), sha256);
  assert.equal(createHash('sha1').update(Buffer.from(`blob ${font.length}\0`)).update(font).digest('hex'), '1a587488d5acd834f15d637591bcc5cffd8bd73b');
  const license = await readFile(resolve(root, 'src/TodoGraph.WebApp/public/fonts/LICENSE-material-symbols.txt'), 'utf8');
  assert.match(license, /Apache License[\s\S]*Version 2\.0/);
  const index = await readFile(resolve(root, 'src/TodoGraph.WebApp/src/index.html'), 'utf8');
  const styles = await readFile(resolve(root, 'src/TodoGraph.WebApp/src/styles.scss'), 'utf8');
  assert(!/fonts\.(googleapis|gstatic)\.com/.test(index + styles), 'No external Google font stylesheet/preconnect');
  assert(styles.includes(`url('/${fontPath}')`));
  const built = await readFile(resolve(root, 'src/TodoGraph.Api/wwwroot', fontPath));
  assert.equal(createHash('sha256').update(built).digest('hex'), sha256, 'Production asset must match the vendored file');
  const builtIndex = await readFile(resolve(root, 'src/TodoGraph.Api/wwwroot/index.html'), 'utf8');
  assert(!/fonts\.(googleapis|gstatic)\.com/.test(builtIndex));
}

export async function checkLocalFontBrowser(page) {
  const fontUrl = new URL('/' + fontPath, page.url());
  const response = await page.request.get(fontUrl.href);
  assert(response.ok(), 'Local font is served');
  assert.match(response.headers()['content-type'], /font\/woff2|application\/(font-woff2|octet-stream)/);
  assert.equal(createHash('sha256').update(await response.body()).digest('hex'), sha256, 'Served font bytes');
  const license = await page.request.get(new URL('/fonts/LICENSE-material-symbols.txt', page.url()).href);
  assert(license.ok()); assert.match(await license.text(), /Apache License/);
  const loaded = await page.evaluate(async () => {
    const faces = await document.fonts.load('400 24px "Material Symbols Rounded"', 'arrow_back');
    await document.fonts.ready;
    return faces.map(face => ({ family: face.family, status: face.status }));
  });
  assert(loaded.some(face => face.family.replaceAll('"', '') === 'Material Symbols Rounded' && face.status === 'loaded'));
  const session = await page.context().newCDPSession(page);
  try {
    await session.send('DOM.enable'); await session.send('CSS.enable');
    const { root: document } = await session.send('DOM.getDocument');
    const { nodeId } = await session.send('DOM.querySelector', { nodeId: document.nodeId, selector: 'app-icon .material-symbols-rounded' });
    assert(nodeId, 'An actual app-icon is rendered');
    const { fonts } = await session.send('CSS.getPlatformFontsForNode', { nodeId });
    assert(fonts.some(font => font.isCustomFont && /Material Symbols Rounded/.test(font.familyName) && font.glyphCount === 1), JSON.stringify(fonts));
    return { fontUrl: fontUrl.href, loaded, platformFonts: fonts };
  } finally { await session.detach(); }
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use scripts/invoke-verify.ps1.');
  await checkLocalFontFiles();
  console.log('PASS local Material Symbols: source/production hashes, upstream blob, WOFF2 signature, license, no Google font URLs.');
}
