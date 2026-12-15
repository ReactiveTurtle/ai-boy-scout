import assert from 'node:assert/strict';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const { build } = await import(pathToFileURL(resolve('src/TodoGraph.WebApp/node_modules/esbuild/lib/main.js')));
const bundle = await build({ entryPoints: ['src/TodoGraph.WebApp/src/app/shared/components/reply-image-attachments/reply-image-attachments.format.ts'], bundle: true, write: false, format: 'esm', platform: 'node' });
const { attachmentFileSize } = await import('data:text/javascript;base64,' + Buffer.from(bundle.outputFiles[0].text).toString('base64'));
for (const [bytes, expected] of [[0, '0 Б'], [1, '1 Б'], [1023, '1 023 Б'], [1024, '1 КиБ'], [1536, '1,5 КиБ'], [1024 * 1024, '1 МиБ'], [10 * 1024 * 1024, '10 МиБ']]) {
  assert.equal(attachmentFileSize(bytes).replaceAll('\u00a0', ' '), expected);
}
console.log('PASS attachment size: actual bytes, binary units, Russian grouping/decimal and unit boundaries; no fixed concept size.');
