import { remarkSourceChanged } from './remark-source.interface';
import type { RemarkCardPanelKind, RemarkPanelKind, RemarkScope, RemarkSourceElement, RemarkSourceSnapshot } from './remark-source.interface';
import { remarkSourceProjection, sameRemarkScope } from './remark-source-projection';

export interface RemarkSourceRead { snapshot: RemarkSourceSnapshot | null; error: string | null; }

/** One connection per host-authorized contribution and scope. No provider registry. */
export class RemarkSourceConnection {
  private disposed = false;
  private connected = false;
  private refreshing = false;
  private snapshot: RemarkSourceSnapshot | null = null;
  private readonly panels = new Set<HTMLElement>();
  private readonly changed = (event: Event): void => { if (event.target === this.element) this.read(); };
  readonly sourceId: string;
  readonly scope: RemarkScope;
  readonly splitPresentation: boolean;
  private readonly element: RemarkSourceElement;
  private readonly update: (read: RemarkSourceRead) => void;

  constructor(sourceId: string, scope: RemarkScope, element: RemarkSourceElement, update: (read: RemarkSourceRead) => void) {
    this.sourceId = sourceId; this.scope = { ...scope }; this.element = element; this.update = update;
    this.splitPresentation = typeof element.createRemarkCardPanel === 'function';
  }
  connect(): void {
    if (this.disposed || this.connected) return;
    this.connected = true;
    this.element.addEventListener(remarkSourceChanged, this.changed);
    this.read();
  }
  private current(): boolean {
    const context = this.element.context;
    return !this.disposed && this.connected && this.element.isConnected && !!context && sameRemarkScope({
      projectId: context.projectId, directory: context.directory, epoch: context.epoch ?? 0 }, this.scope);
  }
  private failure(): void { if (this.current()) this.update({ snapshot: this.snapshot, error: 'Источник замечаний не передал совместимое состояние. Перечитайте источник; прежние данные сохранены.' }); }
  private read(): void {
    if (!this.current()) return;
    try {
      if (typeof this.element.readRemarks !== 'function' || typeof this.element.refreshRemarks !== 'function' || typeof this.element.createRemarkPanel !== 'function') throw new Error('Unsupported remarks source');
      const snapshot = remarkSourceProjection(this.element.readRemarks(), this.scope);
      if (!snapshot || !this.current()) return;
      this.snapshot = snapshot; this.update({ snapshot, error: null });
    } catch { this.failure(); }
  }
  async refresh(more = false): Promise<void> {
    if (!this.current() || this.refreshing) return;
    const action = more ? this.element.loadMoreRemarks : this.element.refreshRemarks;
    if (typeof action !== 'function' || more && !this.snapshot?.hasMore) return;
    this.refreshing = true;
    try { await action.call(this.element); if (this.current()) this.read(); }
    catch { this.failure(); }
    finally { this.refreshing = false; }
  }
  createPanel(key: string, kind: RemarkPanelKind | RemarkCardPanelKind): HTMLElement | null {
    if (!this.current() || !this.snapshot?.items.some(item => item.key === key)) return null;
    try {
      if ((kind === 'answer' || kind === 'actions') && !this.splitPresentation) return null;
      const panel = kind === 'answer' || kind === 'actions' ? this.element.createRemarkCardPanel!(key, kind) : this.element.createRemarkPanel(key, kind);
      if (!(panel instanceof HTMLElement) || panel === this.element || panel.contains(this.element) || panel.isConnected || this.panels.has(panel) ||
        [...this.panels].some(existing => panel.contains(existing) || existing.contains(panel))) throw new Error('Invalid remarks panel');
      if (!this.current()) { panel.remove(); return null; }
      this.panels.add(panel); return panel;
    } catch { this.failure(); return null; }
  }
  releasePanel(panel: HTMLElement): void {
    if (!this.panels.delete(panel)) return;
    panel.remove();
  }
  dispose(): void {
    if (this.disposed) return;
    this.disposed = true;
    this.element.removeEventListener(remarkSourceChanged, this.changed);
    for (const panel of this.panels) panel.remove();
    this.panels.clear(); this.snapshot = null;
  }
}
