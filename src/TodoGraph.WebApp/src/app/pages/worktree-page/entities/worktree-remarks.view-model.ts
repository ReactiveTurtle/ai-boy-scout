import { computed, signal } from '@angular/core';
import type { PluginContext, PluginTabStatus } from '../../../shared/plugins/plugin.service.interface';
import { RemarkSourceConnection } from '../../../shared/plugins/remarks/remark-source-connection';
import type { RemarkSourceRead } from '../../../shared/plugins/remarks/remark-source-connection';
import type { RemarkSourceMount, SourceRemark } from '../../../shared/plugins/remarks/remark-source.interface';
import type { WorktreeReviewViewModel } from './worktree-review.view-model';
import type { RemarkCardViewModel } from './remark-card.view-model';
import { ReviewCodeViewModel } from './review-code.view-model';

type LocalRemark = ReturnType<WorktreeReviewViewModel['allItems']>[number];
interface SourceState extends RemarkSourceRead { id: string; label: string; connection: RemarkSourceConnection; }
export interface WorktreeRemarkRow {
  key: string; createdAt: string; closedLocally: boolean; card: RemarkCardViewModel;
  local: LocalRemark | null;
  plugin: { connection: RemarkSourceConnection; key: string; split: boolean } | null;
}
const sourceKey = (source: string, key: string) => JSON.stringify([source, key]);

/** Page composition only. Source controllers still own all actions and histories. */
export class WorktreeRemarksViewModel {
  readonly showLocal = signal(true);
  private readonly sourceStates = signal<ReadonlyMap<string, SourceState>>(new Map());
  private readonly activity = signal<ReadonlyMap<string, PluginTabStatus>>(new Map());
  private readonly discovery = signal<{ ready: boolean; error: string | null }>({ ready: false, error: null });
  private readonly mounts = new Map<string, RemarkSourceMount>();
  private readonly codes = new Map<string, ReviewCodeViewModel>();
  private scope = '';
  private disposed = false;
  readonly sources = computed(() => [...this.sourceStates().values()].map(source => ({ ...source,
    error: source.error ?? source.snapshot?.error ?? null,
    updatedLabel: source.snapshot?.updatedAt ? new Date(source.snapshot.updatedAt).toLocaleTimeString('ru-RU') : null })));
  readonly localRows = computed<WorktreeRemarkRow[]>(() => this.local.allItems().map(item => ({
    key: sourceKey('local', item.id), createdAt: item.createdAt, closedLocally: item.resolved, local: item, plugin: null,
    card: { id: item.id, sourceId: 'local', sourceLabel: 'Локальное', sourceIcon: 'sticky_note_2', sourceTone: 'local', ordinal: item.ordinal, createdAt: item.createdAt, dateLabel: item.date, text: item.text, format: 'plain', author: null,
      path: item.path, fileName: item.fileName, lineLabel: item.lineLabel, lineCode: item.lineCode, statusText: item.statusText,
      statusTone: item.statusTone as RemarkCardViewModel['statusTone'], statusIcon: item.statusIcon, externalStatus: null,
      closedLocally: item.resolved, localStatusLabel: item.resolved ? 'У нас: закрыто' : 'У нас: открыто', code: item.code, codeMessage: null, codeLoading: false }
  })));
  private readonly localIndex = computed(() => new Map(this.localRows().map(row => [row.card.id, row])));
  private readonly pluginRows = computed<WorktreeRemarkRow[]>(() => this.sources().flatMap(source => (source.snapshot?.items ?? []).map(item => {
    const key = sourceKey(source.id, item.key);
    return { key, createdAt: item.createdAt, closedLocally: item.closedLocally, local: null, plugin: { connection: source.connection, key: item.key, split: source.connection.splitPresentation },
      card: { id: item.key, sourceId: source.id, sourceLabel: source.label, sourceIcon: 'merge_type', sourceTone: 'external', ordinal: 0, createdAt: item.createdAt, dateLabel: new Date(item.createdAt).toLocaleString('ru-RU'), text: item.text, format: item.format, author: item.author,
        path: item.path, fileName: item.path?.split('/').at(-1) ?? 'Обсуждение', lineLabel: item.lineLabel ?? 'Весь файл', lineCode: item.lineLabel ?? '',
        statusText: item.status.label, statusTone: item.status.tone, statusIcon: ({ neutral: 'chat_bubble_outline', pending: 'schedule', success: 'task_alt', error: 'error' })[item.status.tone],
        externalStatus: item.externalStatus, closedLocally: item.closedLocally, localStatusLabel: item.closedLocally ? 'У нас: закрыто' : 'У нас: открыто',
        code: this.codes.get(key) ?? null, codeMessage: item.code && item.code.state !== 'ready' ? item.code.message : null, codeLoading: item.code?.state === 'loading' }
    };
  })));
  readonly rows = computed(() => [...(this.showLocal() ? this.localRows() : []), ...this.pluginRows()]
    .filter(row => this.local.filter() === 'all' || row.closedLocally === (this.local.filter() === 'resolved'))
    .sort((left, right) => Date.parse(right.createdAt) - Date.parse(left.createdAt) || left.key.localeCompare(right.key))
    .map((row, index) => ({ ...row, card: { ...row.card, ordinal: index + 1 } })));
  readonly loaded = computed(() => this.showLocal() && this.local.loaded() || this.sources().some(source => source.snapshot?.loaded));
  readonly countsKnown = computed(() => this.discovery().ready && (!this.showLocal() || this.local.loaded()) && this.sources().every(source => source.snapshot?.loaded && !source.snapshot.hasMore));
  readonly totalCount = computed(() => (this.showLocal() ? this.local.totalCount() : 0) + this.sources().reduce((count, source) => count + (source.snapshot?.items.length ?? 0), 0));
  readonly openCount = computed(() => (this.showLocal() ? this.local.openCount() : 0) + this.sources().reduce((count, source) => count + (source.snapshot?.items.filter(item => !item.closedLocally).length ?? 0), 0));
  readonly needsAttention = computed(() => this.local.needsAttention() || !!this.discovery().error || this.sources().some(source => !!source.error) || [...this.activity().values()].some(status => status.attention));
  readonly busy = computed(() => this.local.busy() || !!this.local.job()?.active || [...this.activity().values()].some(status => status.busy));
  constructor(readonly local: WorktreeReviewViewModel) { }
  forLocal(id: string): WorktreeRemarkRow | undefined { return this.localIndex().get(id); }
  setSources(mounts: RemarkSourceMount[], context: PluginContext): void {
    if (this.disposed) return;
    const scope = { projectId: context.projectId, directory: context.directory ?? '', epoch: context.epoch ?? 0 }, address = JSON.stringify(scope);
    if (address !== this.scope) { this.resetSources(); this.scope = address; }
    const desired = new Set(mounts.map(mount => mount.id));
    for (const [id, mount] of this.mounts) if (!desired.has(id) || mounts.find(item => item.id === id)?.element !== mount.element) this.removeSource(id);
    for (const mount of mounts) {
      if (this.mounts.has(mount.id)) continue;
      const connection = new RemarkSourceConnection(mount.id, scope, mount.element, read => {
        if (this.disposed || this.sourceStates().get(mount.id)?.connection !== connection) return;
        this.prepareCodes(mount.id, read.snapshot?.items ?? []);
        this.sourceStates.update(states => new Map(states).set(mount.id, { ...read, id: mount.id, label: mount.label, connection }));
      });
      this.mounts.set(mount.id, mount);
      this.sourceStates.update(states => new Map(states).set(mount.id, { id: mount.id, label: mount.label, connection, snapshot: null, error: null }));
      connection.connect();
    }
  }
  private prepareCodes(id: string, items: readonly SourceRemark[]): void {
    const keep = new Set<string>();
    for (const item of items) {
      const key = sourceKey(id, item.key), code = item.code;
      if (code?.state !== 'ready') continue;
      keep.add(key); const prior = this.codes.get(key);
      if (prior?.text === code.text && prior.path === code.path && prior.firstLine === code.firstLine) continue;
      prior?.dispose(); const model = new ReviewCodeViewModel(code.path, code.text, code.firstLine); this.codes.set(key, model); void model.prepare();
    }
    for (const [key, code] of this.codes) if (JSON.parse(key)[0] === id && !keep.has(key)) { code.dispose(); this.codes.delete(key); }
  }
  private removeSource(id: string): void {
    this.sourceStates().get(id)?.connection.dispose(); this.mounts.delete(id); this.prepareCodes(id, []);
    this.sourceStates.update(states => { const next = new Map(states); next.delete(id); return next; });
    this.activity.update(states => { const next = new Map(states); next.delete(id); return next; });
  }
  setActivity(id: string, status: PluginTabStatus): void { if (this.mounts.has(id)) this.activity.update(states => new Map(states).set(id, status)); }
  setDiscovery(state: { ready: boolean; error: string | null }): void { if (!this.disposed) this.discovery.set(state); }
  resetSources(): void {
    for (const id of [...this.mounts.keys()]) this.removeSource(id);
    this.discovery.set({ ready: false, error: null });
  }
  dispose(): void { this.disposed = true; this.resetSources(); }
}
