const assert = require('node:assert/strict');
const path = require('node:path');
const { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
(async () => {
  const root = path.resolve('src/TodoGraph.WebApp');
  const result = await build({ absWorkingDir: root, bundle: true, write: false, platform: 'node', format: 'cjs',
    stdin: { resolveDir: root, contents: `export { taskDiffSyntax } from './src/app/pages/task-progress-page/entities/task-diff-syntax';` } });
  const module = { exports: {} }; new Function('module', 'exports', result.outputFiles[0].text)(module, module.exports);
  const highlight = module.exports.taskDiffSyntax;
  const row = (text, kind = 'added', id = 0) => ({ text, kind, id, oldLine: kind === 'added' ? null : id + 1, newLine: kind === 'deleted' ? null : id + 1, marker: kind === 'added' ? '+' : '-' });
  const cases = { 'sample.ts': ['export const value: string = "<img src=x onerror=alert(1)>";'], 'sample.cs': ['public class Example { public int Value => 42; }'],
    'sample.xml': ['<script onload="evil()">&amp;</script>'], 'sample.json': ['{"name": "<script>evil()</script>", "value": 12}'],
    'sample.scss': ['$color: #fff;', '.title { color: $color; }'], 'sample.ps1': ['$value = "original"', 'Write-Output $value'] };
  for (const [file, lines] of Object.entries(cases)) {
    const rows = lines.map((text, index) => row(text, 'added', index));
    const result = highlight({ path: file, oldPath: null }, rows);
    assert(result.language); assert.equal(result.note, null);
    result.rows.forEach((item, index) => { assert.equal(item.tokens.map(part => part.text).join(''), lines[index]); assert.equal(item.newLine, rows[index].newLine); });
    assert(result.rows.some(item => item.tokens.some(part => part.classes.includes('hljs-'))), file);
  }
  const mixed = [row('@@', 'hunk'), row('/* old-only comment', 'deleted', 1), row('export const current = 42;', 'context', 2), row('"original"', 'added', 3)];
  const separate = highlight({ path: 'sample.ts', oldPath: null }, mixed);
  assert(separate.rows[1].tokens.some(item => item.classes.includes('hljs-comment')));
  assert(separate.rows[2].tokens.some(item => item.classes.includes('hljs-keyword')), 'Removed old comment must not contaminate current context');
  const multiline = highlight({ path: 'sample.ts', oldPath: null }, [row('/* multiline'), row('inside', 'added', 1), row('*/ const end = 1;', 'added', 2)]);
  assert(multiline.rows[1].tokens.some(item => item.classes.includes('hljs-comment')));
  const hunks = highlight({ path: 'sample.ts', oldPath: null }, [row('/* unclosed'), row('@@', 'hunk', 1), row('export const next = 1;', 'added', 2)]);
  assert(hunks.rows[2].tokens.some(item => item.classes.includes('hljs-keyword')), 'Omitted hunk context is not reconstructed');
  const plain = [row('\tunknown <script> & symbols  '), row('\\ No newline at end of file', 'note', 1)];
  assert.deepEqual(highlight({ path: 'unknown.xyz', oldPath: null }, plain).rows, plain);
  const tooLong = [row('x'.repeat(8001))]; const limited = highlight({ path: 'sample.ts', oldPath: null }, tooLong);
  assert.equal(limited.rows[0].text, tooLong[0].text); assert.equal(limited.rows[0].tokens, undefined); assert.match(limited.note, /ограничена/);
  const renamed = highlight({ path: 'new.ts', oldPath: 'old.cs' }, [row('public class Old {}', 'deleted'), row('export const current = 1;', 'added', 1)]);
  assert(renamed.rows.every(item => item.tokens.some(token => token.classes.includes('hljs-keyword'))));
  console.log('PASS syntax tokens: exact text/line IDs, six real grammars, old/new isolation, multiline/hunk boundaries, escaped markup as text, unknown and over-budget plain fallback.');
})().catch(error => { console.error(error); process.exitCode = 1; });
