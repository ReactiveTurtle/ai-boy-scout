/** Personal browser presentation only; never a Git lock, deletion guard or permission. */
export interface PinSnapshot {
  pinned: ReadonlySet<string>;
  loaded: boolean;
  error: string | null;
}
export interface PinEnvironment {
  storage(): Pick<Storage, 'getItem' | 'setItem' | 'removeItem'>;
  subscribe(changed: (key: string | null) => void): () => void;
  notify(key: string): void;
}

const changeEvent = 'todograph:pin-preference-changed';
function browserEnvironment(): PinEnvironment {
  return {
    storage: () => window.localStorage,
    subscribe(changed) {
      const storage = (event: StorageEvent) => { if (!event.storageArea || event.storageArea === window.localStorage) changed(event.key); };
      const local = (event: Event) => changed((event as CustomEvent<string>).detail);
      window.addEventListener('storage', storage); window.addEventListener(changeEvent, local);
      return () => { window.removeEventListener('storage', storage); window.removeEventListener(changeEvent, local); };
    },
    notify: key => window.dispatchEvent(new CustomEvent(changeEvent, { detail: key })),
  };
}

export class PinnedItems {
  snapshot: PinSnapshot = { pinned: new Set(), loaded: false, error: null };
  private readonly prefix: string;
  private readonly changed: () => void;
  private readonly environment: PinEnvironment;
  private items = new Set<string>();
  private unsubscribe?: () => void;

  constructor(scope: string, changed: () => void, environment: PinEnvironment = browserEnvironment()) {
    this.prefix = `todograph.pins.v1.${encodeURIComponent(scope)}.`;
    this.changed = changed; this.environment = environment;
  }
  connect(): void {
    this.unsubscribe ??= this.environment.subscribe(key => {
      if (key === null || typeof key === 'string' && key.startsWith(this.prefix)) this.refresh();
    });
  }
  dispose(): void { this.unsubscribe?.(); this.unsubscribe = undefined; }
  watch(items: readonly string[]): void {
    if (items.length > 4096 || items.some(item => !item || item.length > 8192)) {
      this.fail('Список слишком велик для локальных закреплений. Остальные действия доступны.'); return;
    }
    const next = new Set(items);
    if (this.snapshot.loaded && next.size === this.items.size && [...next].every(item => this.items.has(item))) return;
    this.items = next; this.refresh();
  }
  refresh(): void {
    try {
      const storage = this.environment.storage(), pinned = new Set<string>();
      for (const item of this.items) if (this.read(storage, item)) pinned.add(item);
      this.snapshot = { pinned, loaded: true, error: null }; this.changed();
    } catch { this.fail('Не удалось прочитать закрепления этого браузера. Прежний порядок сохранён; разрешите локальное хранилище и повторите чтение.'); }
  }
  set(item: string, pinned: boolean): boolean {
    if (!this.items.has(item) || !this.snapshot.loaded) return false;
    try {
      const storage = this.environment.storage(), key = this.key(item);
      // One independent storage key per item: another tab changing a different
      // item cannot overwrite its preference via a stale whole-list snapshot.
      this.read(storage, item); // Never silently overwrite a malformed preference.
      if (pinned) storage.setItem(key, '1'); else storage.removeItem(key);
      if (this.read(storage, item) !== pinned) throw new Error('Unconfirmed storage write.');
      const next = new Set(this.snapshot.pinned); if (pinned) next.add(item); else next.delete(item);
      this.snapshot = { pinned: next, loaded: true, error: null }; this.changed(); this.environment.notify(key); return true;
    } catch { this.fail('Закрепление не подтверждено. Прежний порядок сохранён; проверьте доступ и свободное место в хранилище браузера, затем перечитайте закрепления.'); return false; }
  }
  private key(item: string): string { return this.prefix + encodeURIComponent(item); }
  private read(storage: ReturnType<PinEnvironment['storage']>, item: string): boolean {
    const value = storage.getItem(this.key(item));
    if (value !== null && value !== '1') throw new Error('Invalid pin preference.');
    return value === '1';
  }
  private fail(error: string): void { this.snapshot = { ...this.snapshot, loaded: false, error }; this.changed(); }
}
