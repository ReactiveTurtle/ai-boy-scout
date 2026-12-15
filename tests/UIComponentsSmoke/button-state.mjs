import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
if (!process.env.BOY_SCOUT_VERIFY_SESSION) throw new Error('Use invoke-verify.ps1.');
const require = createRequire(import.meta.url), { build } = require('../../src/TodoGraph.WebApp/node_modules/esbuild');
const built = await build({ entryPoints: ['src/Plugins/UI/button.mjs'], bundle: true, write: false, format: 'cjs', platform: 'node', plugins: [{ name: 'button-template', setup(builder) {
  builder.onResolve({ filter: /^lit$/ }, () => ({ path: 'lit', namespace: 'template' }));
  builder.onLoad({ filter: /.*/, namespace: 'template' }, () => ({ contents: 'export const nothing=Symbol("nothing"); export const html=(strings,...values)=>({strings,values});' }));
} }] });
const module = { exports: {} }; new Function('module', 'exports', built.outputFiles[0].text)(module, module.exports);
const { uiButton, buttonVariants, buttonColors } = module.exports;
const after = (template, suffix) => template.values[template.strings.findIndex(text => text.endsWith(suffix))];
let clicks = 0;
for (const variant of buttonVariants) for (const color of buttonColors) {
  const normal = uiButton({ label: 'Архивировать', variant, color, onClick: () => clicks++ });
  assert.equal(after(normal, 'data-variant='), variant); assert.equal(after(normal, 'data-color='), color);
  assert.equal(after(normal, '?disabled='), false); assert.equal(after(normal, 'aria-busy='), false);
  after(normal, '@click=')({});
  const busy = uiButton({ label: 'Архивировать', busyLabel: 'Архивируем…', variant, color, busy: true, onClick: () => clicks++ });
  assert.equal(after(busy, 'aria-label='), 'Архивируем…', 'Busy must have an explicit accessible name independent of nested role=status');
  assert.equal(after(busy, '?disabled='), true); after(busy, '@click=')({});
  const read = uiButton({ label: 'Открыть ход операции', busyLabel: 'Проверяем…', busy: true, allowWhileBusy: true, variant, color, onClick: () => clicks++ });
  assert.equal(after(read, 'aria-label='), 'Проверяем…'); assert.equal(after(read, '?disabled='), false); after(read, '@click=')({});
  const disabled = uiButton({ label: 'Недоступно', disabled: true, onClick: () => clicks++ }); after(disabled, '@click=')({});
}
assert.equal(clicks, 36);
const plain = uiButton({ label: 'Открыть' });
assert.equal(typeof after(plain, 'aria-pressed='), 'symbol', 'Ordinary command acquired toggle semantics');
assert.equal(typeof after(plain, 'aria-label='), 'symbol', 'Ordinary command lost its visible accessible name');
for (const pressed of [false, true]) {
  const toggle = uiButton({ label: pressed ? 'Открепить' : 'Закрепить', pressed, ariaLabel: (pressed ? 'Открепить' : 'Закрепить') + ' worktree alpha' });
  assert.equal(after(toggle, 'aria-pressed='), pressed);
  assert.equal(after(toggle, 'aria-label='), (pressed ? 'Открепить' : 'Закрепить') + ' worktree alpha');
}
assert.equal(after(uiButton({ label: 'Закрепить', ariaLabel: 'Закрепить worktree alpha', busy: true, busyLabel: 'Сохраняем закрепление' }), 'aria-label='), 'Сохраняем закрепление');
assert.throws(() => uiButton({ label: 'Закрепить', pressed: 'false' }), TypeError);
assert.throws(() => uiButton({ label: 'Закрепить', ariaLabel: ' ' }), TypeError);
console.log('PASS actual UI-003 template: 18 variants, toggle true/false/omitted, target accessible name/busy precedence, invalid inputs, disabled/busy duplicate guards and independent read action. Browser accessibility check still required.');
