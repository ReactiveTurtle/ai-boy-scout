import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { catalogErrorReason } from '../../src/Plugins/GitWorktrees/Web/catalog-error.mjs';

const timeout = 'Фоновое чтение не завершилось вовремя. Повторите обновление.';
const source = readFileSync(new URL('../../src/Plugins/GitWorktrees/Web/catalog.mjs', import.meta.url), 'utf8');
// Exercise the actual owner load/render methods without a browser or a substitute view.
const html = (parts, ...values) => parts.reduce((text, part, index) => text + part + (values[index] ?? ''), '');
const Catalog = new Function('PluginWidget', 'html', 'nothing', 'css', 'unsafeCSS', 'styles', 'selection',
  'registerTooltip', 'customElements', 'withArchives', 'rows', 'catalogErrorReason', 'icon', 'sortChoices', 'repeat',
  source.replace(/^import .*;\r?\n/gm, '') + '\nreturn WorktreeCatalog;')(
  class { static properties = {}; requestUpdate() {} }, html, '', html, value => value, '', () => ({}),
  () => {}, { define() {} }, value => value, () => [], catalogErrorReason, () => '', [], () => '');

function catalog() {
  const view = new Catalog();
  Object.assign(view, { projectId: 'fixture', context: {}, isConnected: true, selected: { search: '', states: [], type: 'all' },
    inventory: { worktrees: [{ path: 'fixture' }] }, observedAt: '2026-12-15T10:00:00Z', loaded: true });
  return view;
}

test('only the known technical timeout gets owner-specific wording', () => {
  assert.equal(catalogErrorReason(timeout), 'Обновление заняло слишком много времени.');
  for (const error of ['Нет доступа к D:/repo.', 'Достигнут лимит 64.', 'Не удалось сохранить снимок.', timeout + ' Details'])
    assert.equal(catalogErrorReason(error), error);
});

test('failed refresh retains the list/time and renders a retry path plus original diagnostics', async () => {
  const view = catalog(), inventory = view.inventory, observedAt = view.observedAt;
  view.loadSizes = async () => {};
  view.request = async () => { throw new Error(timeout); };
  await view.load(true);
  assert.equal(view.inventory, inventory);
  assert.equal(view.observedAt, observedAt);
  assert.equal(view.refreshPending, false);
  const rendered = view.render();
  assert(rendered.includes('Не удалось обновить список worktree.'));
  assert(rendered.includes('Показаны данные на <time datetime=' + observedAt));
  assert(rendered.includes('Нажмите «Обновить», чтобы попробовать ещё раз.'));
  assert(rendered.includes('title=' + timeout));
  assert(rendered.includes('Обновление заняло слишком много времени.'));
  assert(rendered.includes('?disabled=false'));
  assert(rendered.includes('worktree-list'));
});

test('server timeout preserves last-good state; successful retry clears the error', async () => {
  const view = catalog(), snapshot = view.inventory, observedAt = view.observedAt;
  view.watchPins = () => {};
  view.request = async () => ({ loaded: true, snapshot, observedAt, error: timeout });
  await view.load();
  assert.equal(view.readError, timeout);
  assert.equal(view.inventory, snapshot);
  assert.equal(view.observedAt, observedAt);
  view.request = async () => ({ loaded: true, snapshot, observedAt: '2026-12-15T11:00:00Z' });
  await view.load();
  assert.equal(view.readError, '');
  assert.equal(view.observedAt, '2026-12-15T11:00:00Z');
  assert(!view.render().includes('catalog-read-error'));
});

test('first-load failure does not claim saved data, and meaningful errors stay visible', () => {
  const view = catalog();
  Object.assign(view, { loaded: false, inventory: null, observedAt: null, readError: 'Нет доступа к D:/repo.' });
  const rendered = view.render();
  assert(rendered.includes('Не удалось обновить список worktree.'));
  assert(rendered.includes('Нет доступа к D:/repo.'));
  assert(!rendered.includes('Показаны данные на'));
  assert(!rendered.includes('Показан последний сохранённый список.'));
  assert(!rendered.includes('Зарегистрированных worktree и сохранённых архивов нет.'));
});
