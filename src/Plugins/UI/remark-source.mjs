/** Public read-only remarks UI protocol. No source workflows or storage live here. */
export const remarkSourceSlot = 'worktree.remarks';
export const remarkSourceChanged = 'pluginremarkschange';
export const remarkProjectionBudget = 64 * 1024 * 1024;
const object = value => {
  if (!value || typeof value !== 'object' || Array.isArray(value)) throw new Error('Invalid remarks object');
  return value;
};
const text = (value, maximum) => {
  if (typeof value !== 'string' || value.length > maximum || value.includes('\0')) throw new Error('Invalid remarks text');
  return value;
};
const nullableText = (value, maximum) => value === null ? null : text(value, maximum);
const flag = value => { if (typeof value !== 'boolean') throw new Error('Invalid remarks flag'); return value; };
const timestamp = value => {
  const result = text(value, 64);
  if (!/^\d{4}-\d{2}-\d{2}T/.test(result) || !Number.isFinite(Date.parse(result))) throw new Error('Invalid remarks timestamp');
  return result;
};
export function sameRemarkScope(left, right) {
  return !!left && typeof left === 'object' && left.projectId === right.projectId && left.directory === right.directory && left.epoch === right.epoch;
}
function presentation(value) {
  if (value === undefined) return undefined;
  const input = object(value), result = {};
  if (!['local', 'external', 'other'].includes(input.kind)) throw new Error('Invalid remarks source kind');
  result.kind = input.kind;
  if (input.label !== undefined) result.label = text(input.label, 120);
  if (input.icon !== undefined) {
    result.icon = text(input.icon, 64);
    if (!/^[a-z][a-z0-9_]*$/.test(result.icon)) throw new Error('Invalid remarks icon');
  }
  if (input.tone !== undefined) {
    if (!['blue', 'orange', 'green', 'purple', 'neutral'].includes(input.tone)) throw new Error('Invalid remarks source tone');
    result.tone = input.tone;
  }
  return result;
}
/** Copy known UI fields only. Reject a whole invalid update; never truncate text. */
export function remarkSourceProjection(value, expected) {
  const input = object(value);
  if (!sameRemarkScope(input.scope, expected)) return null;
  if (!Array.isArray(input.items) || input.items.length > 100_000) throw new Error('Invalid remarks list');
  const keys = new Set(); let characters = 0;
  const items = input.items.map(raw => {
    const row = object(raw), key = text(row.key, 512);
    if (!key || keys.has(key)) throw new Error('Duplicate remarks key');
    keys.add(key);
    const body = text(row.text, remarkProjectionBudget), status = object(row.status), { format } = row, { tone } = status;
    if (!['plain', 'markdown'].includes(format) || !['neutral', 'pending', 'success', 'error'].includes(tone)) throw new Error('Invalid remarks presentation');
    let code = null;
    if (row.code !== null) {
      const source = object(row.code);
      if (source.state === 'ready') {
        if (!Number.isSafeInteger(source.firstLine) || source.firstLine < 1) throw new Error('Invalid remarks line');
        code = { state: 'ready', path: text(source.path, 4096), text: text(source.text, 256 * 1024), firstLine: source.firstLine };
        if (!Number.isSafeInteger(code.firstLine + code.text.split('\n').length - 1)) throw new Error('Invalid remarks range');
      } else if (['loading', 'unavailable'].includes(source.state)) code = { state: source.state, message: text(source.message, 8000) };
      else throw new Error('Invalid remarks code state');
    }
    const item = { key, createdAt: timestamp(row.createdAt), text: body, format, author: nullableText(row.author, 512),
      path: nullableText(row.path, 4096), lineLabel: nullableText(row.lineLabel, 512), closedLocally: flag(row.closedLocally),
      status: { label: text(status.label, 512), tone }, externalStatus: nullableText(row.externalStatus, 512), hasAnalysis: flag(row.hasAnalysis), code };
    characters += [key, item.createdAt, body, item.author, item.path, item.lineLabel, item.status.label, item.externalStatus,
      code?.state === 'ready' ? code.path + code.text : code?.message].reduce((count, entry) => count + (entry?.length ?? 0), 0);
    if (characters > remarkProjectionBudget) throw new Error('Remarks projection exceeds budget');
    return item;
  });
  const loaded = flag(input.loaded), loading = flag(input.loading), hasMore = flag(input.hasMore);
  const updatedAt = input.updatedAt === null ? null : timestamp(input.updatedAt);
  if (!loaded && (updatedAt !== null || items.length || hasMore) || loaded && updatedAt === null) throw new Error('Unconfirmed remarks state');
  const result = { scope: { projectId: expected.projectId, directory: expected.directory, epoch: expected.epoch }, loaded, loading,
    error: nullableText(input.error, 8000), updatedAt, items, hasMore };
  const sourcePresentation = presentation(input.presentation);
  if (sourcePresentation) result.presentation = sourcePresentation;
  return result;
}

// Ownership is shared across connections, not just across panels of one source.
const panelOwners = new WeakMap();
export class RemarkSourceConnection {
  constructor(sourceId, scope, element, update) {
    this.sourceId = sourceId; this.scope = { ...scope }; this.element = element; this.update = update;
    this.disposed = false; this.connected = false; this.refreshing = false; this.snapshot = null; this.panels = new Set();
    this.splitPresentation = typeof element.createRemarkCardPanel === 'function';
    this.changed = event => { if (event.target === this.element) this.read(); };
  }
  connect() {
    if (this.disposed || this.connected) return;
    this.connected = true; this.element.addEventListener(remarkSourceChanged, this.changed); this.read();
  }
  current() {
    const context = this.element.context;
    return !this.disposed && this.connected && this.element.isConnected && !!context && sameRemarkScope({
      projectId: context.projectId, directory: context.directory, epoch: context.epoch ?? 0 }, this.scope);
  }
  failure(message = 'Источник замечаний не передал совместимое состояние. Перечитайте источник; прежние данные сохранены.') {
    if (this.current()) {
      if (this.snapshot) this.snapshot = { ...this.snapshot, loading: false };
      this.update({ snapshot: this.snapshot, error: message });
    }
  }
  read() {
    if (!this.current()) return;
    try {
      if (typeof this.element.readRemarks !== 'function' || typeof this.element.refreshRemarks !== 'function' || typeof this.element.createRemarkPanel !== 'function') throw new Error('Unsupported remarks source');
      let snapshot = remarkSourceProjection(this.element.readRemarks(), this.scope);
      if (!snapshot || !this.current()) return;
      // A failed/unconfirmed refresh cannot erase the last successful UI projection.
      if (this.snapshot?.loaded && (!snapshot.loaded || snapshot.error)) snapshot = { ...this.snapshot, loading: snapshot.loading,
        error: snapshot.error ?? 'Новое состояние источника не подтверждено. Показаны последние прочитанные данные.' };
      this.snapshot = snapshot; this.update({ snapshot, error: null });
    } catch { this.failure(); }
  }
  async refresh(more = false) {
    if (!this.current() || this.refreshing) return;
    const action = more ? this.element.loadMoreRemarks : this.element.refreshRemarks;
    if (typeof action !== 'function' || more && !this.snapshot?.hasMore) return;
    this.refreshing = true;
    try { await action.call(this.element); if (this.current()) this.read(); }
    catch { this.failure('Не удалось перечитать источник. Последние данные и время сохранены; повторите чтение.'); }
    finally { this.refreshing = false; }
  }
  createPanel(key, kind) {
    if (!this.current() || !this.snapshot?.items.some(item => item.key === key) || !['discussion', 'context', 'answer', 'actions'].includes(kind)) return null;
    try {
      if (['answer', 'actions'].includes(kind) && !this.splitPresentation) return null;
      const panel = ['answer', 'actions'].includes(kind) ? this.element.createRemarkCardPanel(key, kind) : this.element.createRemarkPanel(key, kind);
      if (!(panel instanceof HTMLElement) || panel === this.element || panel.contains(this.element) || panel.parentNode || panel.isConnected || panelOwners.has(panel) ||
        [...(panel.querySelectorAll?.('*') ?? [])].some(child => panelOwners.has(child)) ||
        [...this.panels].some(existing => panel.contains(existing) || existing.contains(panel))) throw new Error('Invalid remarks panel');
      if (!this.current()) { panel.remove(); return null; }
      panelOwners.set(panel, this); this.panels.add(panel); return panel;
    } catch { this.failure('Панель источника недоступна или нарушает контракт владения. Перечитайте источник; другие карточки доступны.'); return null; }
  }
  releasePanel(panel) {
    if (!this.panels.delete(panel)) return;
    // A released element must never be reused by a factory (it can hold old scope).
    panel.remove();
  }
  dispose() {
    if (this.disposed) return;
    this.disposed = true; this.element.removeEventListener(remarkSourceChanged, this.changed);
    for (const panel of this.panels) panel.remove();
    this.panels.clear(); this.snapshot = null; this.update = () => {};
  }
}
