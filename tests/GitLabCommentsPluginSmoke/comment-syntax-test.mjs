import assert from 'node:assert/strict';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const modules = resolve('src/TodoGraph.WebApp/node_modules');
const { build } = await import(pathToFileURL(resolve(modules, 'esbuild/lib/main.js')));
const { outputFiles } = await build({ entryPoints: ['src/Plugins/GitLabComments/Web/comment-syntax.mjs'], bundle: true, platform: 'node', format: 'esm', write: false, nodePaths: [modules] });
const { commentSyntax } = await import('data:text/javascript;base64,' + Buffer.from(outputFiles[0].text).toString('base64'));
for (const [path, lines] of [
  ['code.ts', ['const label: string = "<img src=x onerror=alert(1)>";', 'return value;']],
  ['code.cs', ['public string Read() {', '  return "ok";', '}']],
  ['code.html', ['<script>alert("data only")</script>', '<img src=x onerror="bad()">']],
  ['code.sql', ['SELECT id FROM records WHERE id = 12;']],
  ['code.ts', ['/* multi', 'line comment */', 'const ok = true;', '']],
]) {
  const tokens = commentSyntax(path, lines);
  assert.deepEqual(tokens.map(line => line.map(token => token.text).join('')), lines, path + ': exact source');
  assert(tokens.flat().some(token => token.classes.includes('hljs-')), path + ': expected syntax tokens');
  assert(tokens.flat().every(token => token.classes.split(' ').filter(Boolean).every(name => /^[a-zA-Z][\w-]*$/.test(name))));
}
const multiline = commentSyntax('code.ts', ['/* multi', 'line comment */', 'const ok = true;']);
assert(multiline[1].some(token => token.classes.includes('hljs-comment')));
for (const [path, lines] of [['unknown.data', ['const raw = "unchanged";']], ['code.ts', ['x'.repeat(8001)]], ['code.ts', Array(12).fill('a'.repeat(3000))]]) {
  const result = commentSyntax(path, lines);
  assert.deepEqual(result.map(tokens => tokens.map(token => token.text).join('')), lines);
  assert(result.flat().every(token => token.classes === ''), 'Unknown/over-budget must stay plain');
}
const lines = ['const cache = 1;'];
assert.strictEqual(commentSyntax('cache.ts', lines), commentSyntax('cache.ts', lines));
for (let i = 0; i < 70; i++) commentSyntax('cache.ts', [`const cache${i} = ${i};`]);
assert.deepEqual(commentSyntax('cache.ts', lines).map(tokens => tokens.map(token => token.text).join('')), lines);
console.log('PASS comment syntax: exact source, TS/C#/HTML/SQL, multiline state, safe token classes, unknown/size fallback and bounded cache.');
