/** Generic catalog discovery + mounting. This module knows nothing about sources. */
// Owner-rendered status UI: import todograph:ui/contribution-boundary.mjs and
// todograph:ui/contribution-slot.mjs, wrap the related slots in
// <tg-contribution-boundary .projectId=${projectId}> and use tg-contribution-slot-v2.
// The nearest boundary reports once per catalog/plugin and retries only failed
// reads/mounts, sequentially. pluginName comes from the confirmed summary.name;
// title is the contribution title, not owner identity. errorKind distinguishes
// catalog from context failures. updatedAt remains last-success, never retry time.
// Keep business mutations/intents/permissions with their owner. See docs/todograph-plugins.md.
const pluginIdPattern = /^[a-z0-9]+(?:-[a-z0-9]+)*$/;
const elementPattern = /^[a-z][a-z0-9]*(?:-[a-z0-9]+)+$/;
const reservedElements = new Set(['annotation-xml', 'color-profile', 'font-face', 'font-face-src', 'font-face-uri', 'font-face-format', 'font-face-name', 'missing-glyph']);
const bounded = (value, size) => typeof value === 'string' && value.length <= size && !/[\0-\x1f]/.test(value);
const validPluginId = value => bounded(value, 128) && pluginIdPattern.test(value);
export const optionalInformationSlot = 'repository.row-tags';
export const contributionIdentity = value => JSON.stringify([value.pluginId, value.slot, value.element]);
export const compareContributions = (left, right) => {
  const priority = left.order - right.order;
  if (priority) return priority;
  for (const field of ['pluginId', 'slot', 'element']) {
    if (left[field] !== right[field]) return left[field] < right[field] ? -1 : 1;
  }
  return 0;
};
export function contributionEntry(entry, pluginId, origin = location.origin) {
  if (!validPluginId(pluginId) || !bounded(entry, 4096) || /[\\\s]/.test(entry)) throw new Error('Invalid plugin entry');
  const url = new URL(entry, origin);
  const rawPath = entry.replace(/^https?:\/\/[^/]+/, '').split(/[?#]/)[0];
  const prefix = `/api/plugins/${pluginId}/assets/`;
  if (url.origin !== origin || url.username || url.password || url.hash || !rawPath.startsWith(prefix) || rawPath !== url.pathname) throw new Error('Plugin entry must use its own same-origin assets');
  const path = rawPath.slice(prefix.length);
  if (!/\.(?:m?js)$/.test(path) || path.split('/').some(part => !/^[a-zA-Z0-9_.-]+$/.test(part) || part === '.' || part === '..')) throw new Error('Unsafe plugin asset path');
  return url.href;
}
export function normalizeContribution(value, pluginId, slot, origin = location.origin) {
  if (!value || value.slot !== slot || !validPluginId(pluginId) || !bounded(value.element, 128) || !elementPattern.test(value.element) || reservedElements.has(value.element) ||
    !Number.isSafeInteger(value.order) || value.order < -2147483648 || value.order > 2147483647 || value.title != null && !bounded(value.title, 120)) throw new Error('Invalid UI contribution');
  if (Object.hasOwn(value, 'optionalInformation') && (slot !== optionalInformationSlot || typeof value.optionalInformation !== 'boolean'))
    throw new Error('Invalid optionalInformation UI declaration');
  const result = { pluginId, slot, element: value.element, order: value.order, title: value.title?.trim() || null,
    optionalInformation: Object.hasOwn(value, 'optionalInformation') && value.optionalInformation,
    entry: contributionEntry(value.entry, pluginId, origin) };
  return { ...result, id: contributionIdentity(result) };
}
const fileScope = value => value ? JSON.stringify([value.id, value.path, value.comparison, value.version?.id, value.version?.kind]) : null;
const sameScope = (left, right) => left?.projectId === right?.projectId && left?.directory === right?.directory && (left?.epoch ?? 0) === (right?.epoch ?? 0) && fileScope(left?.file) === fileScope(right?.file);
const object = value => !!value && typeof value === 'object' && !Array.isArray(value);
/** Detached data only. A scope, file version or a successful mount is never mutation authority. */
export function contributionContext(value) {
  if (!object(value)) throw new Error('Контекст встраивания не подтверждён. Выберите проект.');
  if (value.epoch !== undefined && (!Number.isSafeInteger(value.epoch) || value.epoch < 0)) throw new Error('Версия контекста встраивания не подтверждена.');
  let raw;
  try { raw = JSON.stringify(value); } catch { throw new Error('Контекст встраивания должен содержать только ограниченные JSON-данные.'); }
  if (typeof raw !== 'string' || raw.length > 131072) throw new Error('Контекст встраивания слишком велик или не является данными. Передавайте адрес, не содержимое файлов.');
  const context = JSON.parse(raw);
  if (!object(context) || !bounded(context.projectId, 64) || !context.projectId ||
      context.epoch !== undefined && (!Number.isSafeInteger(context.epoch) || context.epoch < 0) ||
      context.active !== undefined && typeof context.active !== 'boolean' ||
      context.directory !== undefined && (!bounded(context.directory, 32768) || !context.directory)) throw new Error('Контекст встраивания не подтверждён. Выберите проект и применимую рабочую копию.');
  if (context.file !== undefined) {
    const file = context.file;
    if (!context.directory || !object(file) || !bounded(file.id, 4096) || !file.id || !bounded(file.path, 32768) || !file.path ||
        !bounded(file.comparison, 128) || !file.comparison || !object(file.version) ||
        !bounded(file.version.id, 4096) || !file.version.id || !bounded(file.version.kind, 128) || !file.version.kind)
      throw new Error('Файл или его версия не подтверждены. Перечитайте выбранное сравнение.');
  }
  return context;
}
class ContributionScopeError extends Error { }
class ContributionAvailabilityError extends Error { }
const rejectedSummaries = new WeakSet();

// Row tags share a bounded FIFO of network bursts, never a cache of permissions.
const rowReads = new Set();
const MAX_ROW_READS = 4, MAX_ROW_QUEUE = 24;
let activeRowReads = 0, queuedRowReads = 0, rowDrainTimer;
function drainRowReads() {
  if (rowDrainTimer !== undefined || !queuedRowReads || activeRowReads >= MAX_ROW_READS) return;
  // Batch rows reaching this phase in the same turn (including import completion).
  rowDrainTimer = setTimeout(() => {
    rowDrainTimer = undefined;
    for (const job of rowReads) {
      if (activeRowReads >= MAX_ROW_READS) break;
      if (job.started) continue;
      job.started = true; activeRowReads++; queuedRowReads--;
      void job.run(job.abort.signal).then(
        value => finishRowRead(job, 'resolve', value), error => finishRowRead(job, 'reject', error));
    }
  }, 0);
}
function finishRowRead(job, method, value) {
  rowReads.delete(job); activeRowReads--;
  for (const waiter of job.waiters) waiter.finish(method, value);
  drainRowReads();
}
function sharedRowRead(fetcher, origin, project, path, phase, signal, run) {
  if (signal.aborted) return Promise.reject(signal.reason);
  // Mount guards can batch only before dispatch, never reuse a check that predates their phase.
  const mountGuard = phase === 'pre-import' || phase === 'post-import';
  let job = [...rowReads].find(item => item.fetcher === fetcher && item.origin === origin && item.project === project && item.path === path && item.phase === phase &&
    (!mountGuard || !item.started));
  if (!job) {
    if (queuedRowReads >= MAX_ROW_QUEUE) return Promise.reject(new Error('Очередь чтения UI-меток занята. Повторите подключение.'));
    job = { fetcher, origin, project, path, phase, run, abort: new AbortController(), waiters: new Set(), started: false };
    rowReads.add(job); queuedRowReads++;
    drainRowReads();
  }
  return new Promise((resolve, reject) => {
    const waiter = { finish(method, value) {
      signal.removeEventListener('abort', cancel);
      job.waiters.delete(waiter);
      (method === 'resolve' ? resolve : reject)(value);
    } };
    const cancel = () => {
      waiter.finish('reject', signal.reason);
      if (job.waiters.size) return;
      rowReads.delete(job);
      if (job.started) job.abort.abort();
      else if (!--queuedRowReads) { clearTimeout(rowDrainTimer); rowDrainTimer = undefined; }
    };
    job.waiters.add(waiter);
    signal.addEventListener('abort', cancel, { once: true });
  });
}

function optionalSlots(value) {
  if (!Object.hasOwn(value, 'optionalInformationSlots')) return [];
  const slots = value.optionalInformationSlots;
  if (!Array.isArray(slots) || slots.length > 1 || slots.some(slot => slot !== optionalInformationSlot ||
    !Array.isArray(value.contributionSlots) || !value.contributionSlots.includes(slot))) throw new Error('Несовместимый каталог optionalInformationSlots.');
  return slots;
}
const allOptional = declarations => declarations.length > 0 && declarations.every(item => item.optionalInformation);
function demandSlotContext(definition, context) {
  // Legacy string/id-only descriptors remain worktree-scoped: never invent project support.
  const scope = typeof definition === 'string' ? 'worktree' : definition.context ?? 'worktree';
  if (!['project', 'worktree'].includes(scope)) throw new ContributionScopeError('SDK не поддерживает контекст этой UI-точки. Требуется совместимая точка проекта или worktree.');
  const required = definition.requiredContextFields ?? [];
  if (!Array.isArray(required) || required.some(field => !['projectId', 'directory', 'file'].includes(field)) || new Set(required).size !== required.length)
    throw new ContributionScopeError('Требования контекста UI-точки не поддержаны. Обновите совместимый SDK.');
  if (scope === 'worktree' && !context.directory || required.some(field => !context[field]))
    throw new ContributionScopeError('Для этой UI-точки выберите рабочую копию и, если требуется, файл с подтверждённой версией.');
}
const failure = error => error instanceof Error ? error.message : 'Каталог плагинов недоступен.';
function boundedImport(operation, signal) {
  return new Promise((resolve, reject) => {
    let finished = false;
    const finish = (action, value) => { if (finished) return; finished = true; clearTimeout(timer); signal.removeEventListener('abort', cancel); action(value); };
    const cancel = () => finish(reject, new Error('Загрузка UI отменена: контекст или доступность изменились.'));
    const timer = setTimeout(() => finish(reject, new ContributionAvailabilityError('Источник не завершил загрузку UI за 15 секунд. Повторите загрузку источника.')), 15000);
    signal.addEventListener('abort', cancel, { once: true });
    if (signal.aborted) cancel();
    // A timed-out native import may still finish, but never mounts late DOM.
    Promise.resolve(operation).then(value => finish(resolve, value), error => finish(reject, error));
  });
}

/**
 * Per-plugin discovery is independently published; a slow description/import never
 * holds back neighbours. The consumer provides visible, stable mount containers.
 * Catalog reads are not permissions: HTTP host guards remain authoritative.
 */
export class ContributionSlotController {
  constructor({ slot, containerFor, onChange = () => {}, onUnmount = () => {}, fetch: fetcher = globalThis.fetch,
    importModule = entry => import(/* @vite-ignore */ entry), origin = location.origin, selection = null }) {
    if (selection && (!validPluginId(selection.pluginId) || !bounded(selection.element, 128) || !elementPattern.test(selection.element))) throw new Error('Invalid contribution selection');
    this.selection = selection ? { pluginId: selection.pluginId, element: selection.element } : null;
    this.slot = slot; this.containerFor = containerFor; this.onChange = onChange; this.onUnmount = onUnmount;
    // Native Window.fetch is receiver-sensitive. Calling an unbound saved fetch as
    // this.fetcher(...) supplies the controller as `this`, unlike a Node test double.
    this.fetcher = fetcher; this.importModule = importModule; this.origin = origin;
    this.records = new Map(); this.context = null; this.revision = 0; this.pending = null; this.disposed = false;
    this.discovery = { loaded: false, loading: false, error: null, updatedAt: null };
    this.operations = new Map();
    this.contextAccepted = false;
  }
  values() { return [...this.records.values()].sort(compareContributions); }
  emit() { if (!this.disposed) this.onChange(this.values(), { ...this.discovery }); }
  setContext(context) {
    if (this.disposed) return;
    let next;
    try { next = contributionContext(context); }
    catch (error) {
      this.clear(); this.context = null; this.discovery = { loaded: false, loading: false, error: failure(error), errorKind: 'context', updatedAt: null }; this.emit(); return;
    }
    if (sameScope(this.context, next)) {
      if (JSON.stringify(this.context) !== JSON.stringify(next)) for (const record of this.records.values()) if (record.elementNode) record.elementNode.context = contributionContext(next);
      this.context = next; return;
    }
    this.clear(); this.context = next; this.discovery = { loaded: false, loading: false, error: null, updatedAt: null };
    void this.refresh();
  }
  read(path, phase, signal, decode, project, timeout = 15000) {
    const fetcher = this.fetcher;
    const run = async ownerSignal => {
      const deadline = AbortSignal.timeout(timeout);
      try {
        const response = await fetcher.call(globalThis, path, { signal: AbortSignal.any([ownerSignal, deadline]), mode: 'same-origin', credentials: 'same-origin', cache: 'no-store', redirect: 'manual', headers: { Accept: phase === 'asset-missing' ? '*/*' : 'application/json' } });
        return await decode(response);
      } catch (error) {
        if (deadline.aborted && error === deadline.reason) throw new ContributionAvailabilityError(failure(error));
        throw error;
      }
    };
    return this.slot === optionalInformationSlot ? sharedRowRead(fetcher, this.origin, project, path, phase, signal, run) : run(signal);
  }
  json(path, phase, signal) {
    return this.read(path, phase, signal, async response => {
      const message = `Каталог плагинов не подтверждён (HTTP ${response.status}). Повторите чтение.`;
      // Redirects, permission failures and malformed responses remain diagnostic.
      if (response.status === 404 || response.status === 503) throw new ContributionAvailabilityError(message);
      if (!response.ok || !response.headers.get('Content-Type')?.includes('application/json')) throw new Error(message);
      return response.json();
    });
  }
  async describe(pluginId, context, phase, signal) {
    const value = await this.json(`/api/plugin-catalog/${encodeURIComponent(pluginId)}?${new URLSearchParams({ projectId: context.projectId })}`, phase, signal);
    if (value?.id !== pluginId || value.ownerProjectId != null && value.ownerProjectId !== context.projectId) throw new ContributionScopeError('Принадлежность плагина не подтверждена.');
    if (typeof value.available !== 'boolean') throw new Error('Доступность плагина не подтверждена.');
    if (value.reason != null && typeof value.reason !== 'string') throw new Error('Причина недоступности плагина не подтверждена.');
    return value;
  }
  declarations(description) {
    const slots = optionalSlots(description);
    if (!description.available && description.contributions === undefined) return [];
    if (!Array.isArray(description.contributions) || description.contributions.length > 256 ||
      description.contributions.some(item => !object(item) || !bounded(item.slot, 128) ||
        Object.hasOwn(item, 'optionalInformation') && (item.slot !== optionalInformationSlot || typeof item.optionalInformation !== 'boolean')))
      throw new Error('Несовместимое описание UI contributions.');
    const declarations = description.contributions.filter(item => item.slot === this.slot).map(item => normalizeContribution(item, description.id, this.slot, this.origin));
    if (new Set(declarations.map(item => item.id)).size !== declarations.length) throw new Error('Повтор UI contribution.');
    if (Object.hasOwn(description, 'optionalInformationSlots') && slots.includes(this.slot) !== allOptional(declarations))
      throw new Error('Описание UI contributions не соответствует optionalInformationSlots.');
    return declarations;
  }
  optionalWhenUnavailable(description, declarations, fallback) {
    return Object.hasOwn(description, 'optionalInformationSlots') ? optionalSlots(description).includes(this.slot) :
      description.contributions === undefined ? fallback : allOptional(declarations);
  }
  retry(pluginId) {
    const records = this.values().filter(item => item.pluginId === pluginId);
    const [record] = records;
    if (!record || this.disposed || !this.context?.projectId) return Promise.resolve();
    if (!this.contextAccepted || this.slot === optionalInformationSlot || records.some(item => rejectedSummaries.has(item))) return this.refresh();
    return this.resolve({ id: pluginId, name: record.pluginName || record.title }, this.revision, { ...this.context });
  }
  async refresh() {
    if (this.disposed || !this.context?.projectId || this.pending) return this.pending;
    const revision = this.revision, context = { ...this.context }, abort = new AbortController(); this.catalogAbort = abort;
    const current = () => !this.disposed && revision === this.revision && sameScope(context, this.context);
    this.discovery.loading = true; this.emit();
    const pending = (async () => {
      try {
        const catalog = await this.json(`/api/plugin-catalog?${new URLSearchParams({ projectId: context.projectId })}`, 'catalog', abort.signal);
        if (!current()) return;
        if (!Array.isArray(catalog?.plugins) || catalog.plugins.length > 4096 || !Array.isArray(catalog.slots)) throw new Error('Host не объявил поддержанную UI-точку. Требуется совместимое обновление host.');
        const definition = catalog.slots.find(item => (typeof item === 'string' ? item : item?.id) === this.slot);
        if (!definition) throw new ContributionScopeError('Host не объявил поддержанную UI-точку. Требуется совместимое обновление host.');
        demandSlotContext(definition, context);
        const ids = new Set(), candidates = [];
        for (const item of catalog.plugins) {
          if (!item || !validPluginId(item.id) || ids.has(item.id) || !bounded(item.name, 256) || typeof item.available !== 'boolean' || !Array.isArray(item.contributionSlots) || item.contributionSlots.some(slot => !bounded(slot, 128))) throw new Error('Несовместимый каталог UI contributions. Требуется contributionSlots в host.');
          if (item.reason != null && typeof item.reason !== 'string') throw new ContributionScopeError('Причина недоступности плагина не подтверждена.');
          ids.add(item.id);
          // A malformed/foreign declaration is never imported, even if marked available.
          if (item.ownerProjectId != null && item.ownerProjectId !== context.projectId) continue;
          if (item.contributionSlots.includes(this.slot) && (!this.selection || this.selection.pluginId === item.id)) candidates.push(item);
        }
        if (this.selection && candidates.length !== 1) throw new ContributionScopeError('Выбранная UI-возможность не объявлена для проекта. Проверьте подключение и доступность плагина.');
        const desired = new Set(candidates.map(item => item.id));
        this.contextAccepted = true;
        for (const [id, operation] of this.operations) if (!desired.has(id)) { operation.abort(); this.operations.delete(id); }
        for (const record of [...this.records.values()]) if (!desired.has(record.pluginId)) this.remove(record.id);
        for (const summary of candidates) {
          let optionalInformation;
          try { optionalInformation = optionalSlots(summary).includes(this.slot); }
          catch (error) {
            // A retry must re-read this summary rather than describe the rejected provider directly.
            const placeholder = this.placeholder(summary.id, summary.name, 'error', failure(error));
            rejectedSummaries.add(placeholder);
            this.operations.get(summary.id)?.abort(); this.operations.delete(summary.id);
            for (const record of this.records.values()) if (record.pluginId === summary.id && record !== placeholder) this.remove(record.id);
            continue;
          }
          if (!summary.available) this.unavailable(summary.id, summary.name, summary.reason || 'Плагин отключён или недоступен. Проверьте настройки плагинов проекта.', optionalInformation);
          else void this.resolve({ ...summary, optionalInformation }, revision, context);
        }
        this.discovery = { loaded: true, loading: false, error: null, updatedAt: new Date().toISOString() }; this.emit();
      } catch (error) {
        if (current()) {
          if (error instanceof ContributionScopeError) {
            this.contextAccepted = false;
            for (const operation of this.operations.values()) operation.abort(); this.operations.clear();
            for (const record of this.records.values()) { this.unmount(record); record.state = 'error'; record.error = failure(error); }
          }
          this.discovery.loading = false; this.discovery.error = failure(error);
          this.discovery.errorKind = error instanceof ContributionScopeError ? 'context' : 'catalog'; this.emit();
        }
      } finally { if (this.pending === pending) this.pending = null; }
    })();
    this.pending = pending; return pending;
  }
  placeholder(pluginId, title, state, error = null) {
    const id = JSON.stringify([pluginId, this.slot, '']);
    let record = this.records.get(id);
    if (!record) { record = { id, pluginId, pluginName: title, slot: this.slot, element: '', order: 0, title, state, error, elementNode: null }; this.records.set(id, record); }
    record.pluginName = title;
    record.state = state; record.error = error; return record;
  }
  unavailable(pluginId, title, reason, allOptional) {
    this.operations.get(pluginId)?.abort(); this.operations.delete(pluginId);
    this.pluginFailure(pluginId, title, reason, 'unavailable', allOptional);
  }
  pluginFailure(pluginId, title, reason, state, allOptional = false, contractFailure = false) {
    const prior = this.values().filter(record => record.pluginId === pluginId);
    const reported = [];
    for (const record of prior) {
      if (allOptional || !contractFailure && record.optionalInformation) this.remove(record.id);
      else reported.push(record);
    }
    if (!allOptional && !reported.length) reported.push(this.placeholder(pluginId, title, state));
    for (const record of reported) {
      record.pluginName = title;
      if (state === 'unavailable' || contractFailure && this.slot === optionalInformationSlot) this.unmount(record);
      record.error = reason;
      if (!record.elementNode) record.state = state;
    }
    this.emit();
  }
  async resolve(summary, revision, context) {
    const pluginId = summary.id;
    if (this.operations.has(pluginId)) return;
    const abort = new AbortController(); this.operations.set(pluginId, abort);
    const current = () => !this.disposed && this.contextAccepted && revision === this.revision && this.operations.get(pluginId) === abort && !abort.signal.aborted && sameScope(context, this.context);
    if (!this.values().some(record => record.pluginId === pluginId)) this.placeholder(pluginId, summary.name, 'loading');
    this.emit();
    try {
      const description = await this.describe(pluginId, context, 'resolve', abort.signal);
      if (!current()) return;
      const offered = this.declarations(description);
      if (!description.available) { this.unavailable(pluginId, summary.name, description.reason || 'Источник недоступен.', this.optionalWhenUnavailable(description, offered, summary.optionalInformation)); return; }
      if (this.slot === optionalInformationSlot && !offered.length) throw new Error('Объявление UI исчезло. Перечитайте каталог.');
      const declarations = this.selection ? offered.filter(item => item.element === this.selection.element) : offered;
      if (this.selection && declarations.length !== 1) throw new Error('Выбранное действие больше не объявлено. Перечитайте публичный UI-контракт владельца.');
      const desired = new Set(declarations.map(item => item.id));
      const previousError = this.values().find(record => record.pluginId === pluginId && record.error)?.error;
      const pluginSlotOptional = allOptional(offered);
      for (const record of this.values()) if (record.pluginId === pluginId && !desired.has(record.id)) this.remove(record.id);
      // Do not put a barrier between independent contributions of one package either.
      for (const declaration of declarations) {
        let record = this.records.get(declaration.id);
        if (record && (record.entry !== declaration.entry || record.optionalInformation !== declaration.optionalInformation)) { this.remove(record.id); record = null; }
        if (!record) { record = { ...declaration, pluginName: summary.name, title: declaration.title || summary.name, state: 'loading', error: previousError || null, elementNode: null }; this.records.set(record.id, record); }
        else { record.order = declaration.order; record.pluginName = summary.name; record.title = declaration.title || summary.name; if (record.elementNode) { record.error = null; record.updatedAt = new Date().toISOString(); } }
        this.emit();
        if (!record.elementNode) { record.state = 'loading'; void this.mount(record, revision, context, pluginSlotOptional); }
      }
      this.emit();
    } catch (error) {
      if (current()) {
        if (error instanceof ContributionScopeError) this.unavailable(pluginId, summary.name, failure(error), summary.optionalInformation);
        else this.pluginFailure(pluginId, summary.name, failure(error), 'error',
          summary.optionalInformation && error instanceof ContributionAvailabilityError, !(error instanceof ContributionAvailabilityError));
      }
    } finally { if (this.operations.get(pluginId) === abort) this.operations.delete(pluginId); this.emit(); }
  }
  async mount(record, revision, context, pluginSlotOptional) {
    if (record.mountAbort) return;
    const abort = new AbortController(); record.mountAbort = abort;
    const current = () => !this.disposed && this.contextAccepted && revision === this.revision && this.records.get(record.id) === record && record.mountAbort === abort && !abort.signal.aborted && sameScope(context, this.context);
    try {
      // Recheck immediately before import; summary discovery is not authorization.
      const confirm = async phase => {
        const description = await this.describe(record.pluginId, context, phase, abort.signal);
        if (!current()) return false;
        const declarations = this.declarations(description);
        if (!description.available) {
          this.unavailable(record.pluginId, record.pluginName || record.title, description.reason || 'Плагин отключён.', this.optionalWhenUnavailable(description, declarations, pluginSlotOptional));
          return false;
        }
        if (!declarations.some(item => item.id === record.id && item.entry === record.entry && item.optionalInformation === record.optionalInformation))
          throw new Error('Объявление UI изменилось. Перечитайте каталог.');
        return true;
      };
      if (!await confirm('pre-import') || !current()) return;
      try { await boundedImport(this.importModule(record.entry), abort.signal); }
      catch (error) {
        if (!record.optionalInformation || !(error instanceof TypeError) || !current()) throw error;
        // Native TypeError is ambiguous (policy, evaluation, missing asset, etc.).
        // Reconfirm the declaration, and only treat a positively missing entry as unavailable.
        if (!await confirm('rejected-import') || !current()) return;
        const missing = await this.read(record.entry, 'asset-missing', abort.signal, async response => {
          const missing = response.status === 404 || response.status === 410;
          await response.body?.cancel();
          return missing;
        }, context.projectId, 3000).catch(() => false);
        if (missing) throw new ContributionAvailabilityError(failure(error));
        throw error;
      }
      if (!current()) return;
      // Import cannot be cancelled. Fence its completion before creating any DOM.
      if (!await confirm('post-import') || !current()) return;
      if (!customElements.get(record.element)) throw new Error('Модуль не зарегистрировал объявленный UI element. Перечитайте каталог.');
      const container = this.containerFor(record);
      if (!(container instanceof HTMLElement) || !container.isConnected) throw new Error('Точка встраивания UI больше недоступна.');
      const node = document.createElement(record.element); node.context = contributionContext(this.context);
      record.elementNode = node; record.state = 'ready'; record.error = null; record.updatedAt = new Date().toISOString(); container.append(node); this.emit();
    } catch (error) {
      if (current()) {
        if (record.optionalInformation && error instanceof ContributionAvailabilityError) this.remove(record.id);
        else { record.state = 'error'; record.error = failure(error); }
        this.emit();
      }
    }
    finally { if (record.mountAbort === abort) record.mountAbort = null; this.emit(); }
  }
  unmount(record) {
    record.mountAbort?.abort(); record.mountAbort = null;
    if (record.elementNode) { this.onUnmount(record); record.elementNode.remove(); record.elementNode = null; }
  }
  remove(id) {
    const record = this.records.get(id); if (!record) return;
    this.unmount(record); this.records.delete(id);
  }
  clear() {
    this.revision++; this.catalogAbort?.abort(); this.pending = null; this.contextAccepted = false;
    for (const abort of this.operations.values()) abort.abort(); this.operations.clear();
    for (const id of [...this.records.keys()]) this.remove(id);
  }
  dispose() { if (this.disposed) return; this.disposed = true; this.clear(); this.context = null; }
}
