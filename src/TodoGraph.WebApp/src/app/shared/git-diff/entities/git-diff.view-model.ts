import { computed, signal } from '@angular/core';
import type { parsePatch } from 'diff';
import { TaskDiffModel, TaskDiffSnapshotModel } from './task-diff.model';
import { apiErrorMessage } from '../../utils/api-error-message';
import { taskDiffFileViewModel, TaskDiffFileViewModel } from './task-diff-file.view-model';
import { taskDiffDocument, TaskDiffDocumentViewModel } from './task-diff-document.view-model';
import { taskDiffTree, TaskDiffTreeNode } from './task-diff-tree.view-model';
import { TaskDiffLayoutViewModel } from './task-diff-layout.view-model';
import type { DiffSyntaxViewModel } from './task-diff-syntax';

export class GitDiffViewModel {
  readonly layout = new TaskDiffLayoutViewModel();
  readonly fileView = signal<'tree' | 'list'>('tree');
  private readonly model = signal<TaskDiffModel>({ snapshot: null, selectedId: null, busy: false, fetching: false, stale: false, error: null, feedStart: 0, feedCount: 5 });
  protected readonly snapshot = computed(() => this.model().snapshot);
  private readonly rowLimits = signal<Record<string, number>>({});
  private readonly collapsedFiles = signal<ReadonlySet<string>>(new Set());
  private readonly closedFolders = signal<ReadonlySet<string>>(new Set());
  private readonly documents = new Map<string, { patch: string | null; document: TaskDiffDocumentViewModel }>();
  private parse: typeof parsePatch | null = null;
  private syntax: typeof import('./task-diff-syntax').taskDiffSyntax | null = null;
  private syntaxLoadingStarted = false;
  private readonly syntaxReady = signal(false);
  private readonly syntaxCache = new Map<string, { patch: string | null; limit: number; value: DiffSyntaxViewModel }>();
  readonly syntaxUnavailable = signal(false);
  private context: string | null = null;
  private active = false;
  private disposed = false;
  private revision = 0;
  private pending = false;
  private navigationSequence = 0;
  readonly navigationRequest = signal<{ id: string; sequence: number } | null>(null);
  readonly filter = signal('');
  readonly filesOpen = signal(window.matchMedia('(min-width: 1100px)').matches);
  readonly busy = computed(() => this.model().busy);
  readonly fetching = computed(() => this.model().fetching);
  readonly error = computed(() => this.model().error);
  readonly stale = computed(() => this.model().stale);
  readonly loaded = computed(() => this.snapshot() !== null);
  readonly localChanges = computed(() => this.comparisonKind() !== 'Base' || this.snapshot()?.comparison === 'Staged' || this.snapshot()?.comparison === 'Unstaged');
  readonly emptyLabel = computed(() => this.snapshot()?.comparison === 'Staged' ? 'В индексе нет изменений.' : this.snapshot()?.comparison === 'Unstaged' ? 'В рабочем дереве нет изменений.' : 'Изменений относительно origin базы нет.');
  readonly warning = computed(() => this.snapshot()?.warning ?? null);
  readonly files = computed(() => [...(this.snapshot()?.files ?? [])].sort((a, b) => a.path.localeCompare(b.path, 'ru', { numeric: true }))
    .map(taskDiffFileViewModel));
  readonly filteredFiles = computed(() => {
    const query = this.filter().trim().toLocaleLowerCase('ru');
    return query ? this.files().filter(file => file.path.toLocaleLowerCase('ru').includes(query)) : this.files();
  });
  readonly tree = computed(() => taskDiffTree(this.filteredFiles()));
  readonly fileNodes = computed<TaskDiffTreeNode[]>(() => this.fileView() === 'tree' ? this.tree()
    : this.filteredFiles().map(file => ({ key: file.id, path: file.path, label: file.path, count: 1, children: [], file })));
  readonly fileStats = computed(() => new Map(this.files().map(file => {
    const document = taskDiffDocument(file, this.parse);
    return [file.id, { added: document.added, deleted: document.deleted, limited: file.kind === 'Unavailable' || !!document.error }] as const;
  })));
  readonly totals = computed(() => [...this.fileStats().values()].reduce((sum, file) => ({
    added: sum.added + file.added, deleted: sum.deleted + file.deleted, limited: sum.limited || file.limited,
  }), { added: 0, deleted: 0, limited: false }));
  readonly selected = computed(() => this.files().find(file => file.id === this.model().selectedId) ?? null);
  readonly base = computed(() => {
    const snapshot = this.snapshot();
    return snapshot?.baseRef ? { reference: snapshot.baseRef, commit: snapshot.baseCommit,
      capturedAt: new Date(snapshot.capturedAt).toLocaleString('ru-RU') } : null;
  });
  readonly freshness = computed(() => this.snapshot()?.originFetchedAt
    ? `Получено из origin: ${new Date(this.snapshot()!.originFetchedAt!).toLocaleString('ru-RU')}`
    : 'Локальная копия origin · актуальность не проверена. Обновите Diff из origin.');
  readonly freshnessBrief = computed(() => this.snapshot()?.originFetchedAt
    ? `База от ${new Date(this.snapshot()!.originFetchedAt!).toLocaleString('ru-RU', { dateStyle: 'short', timeStyle: 'short' })}` : 'База не проверена');
  readonly originVerified = computed(() => !!this.snapshot()?.originFetchedAt);
  readonly limitedCount = computed(() => this.files().filter(file => file.kind === 'Unavailable').length);
  readonly feedRange = computed(() => ({ start: this.filteredFiles().length ? this.model().feedStart + 1 : 0,
    end: Math.min(this.model().feedStart + this.model().feedCount, this.filteredFiles().length), total: this.filteredFiles().length }));
  readonly hasEarlierFiles = computed(() => this.model().feedStart > 0);
  readonly hasLaterFiles = computed(() => this.feedRange().end < this.feedRange().total);
  readonly cards = computed(() => {
    this.syntaxReady();
    const list = this.filteredFiles().slice(this.model().feedStart, this.model().feedStart + this.model().feedCount);
    return list.map((file, index) => {
      const document = this.documentFor(file);
      const visible = this.rowLimits()[file.id] ?? 80;
      const collapsed = this.collapsedFiles().has(file.id);
      const syntax = this.syntaxFor(file, document, visible, collapsed);
      return { file, document, rows: syntax.rows, syntaxLanguage: syntax.language, syntaxNote: syntax.note, hasMoreRows: visible < document.rows.length,
        collapsed, directoryHeading: index === 0 || file.directory !== list[index - 1].directory ? file.directory : null };
    });
  });

  constructor(private readonly readSnapshot: (fetchOrigin: boolean) => Promise<TaskDiffSnapshotModel>, private readonly originUpdated: () => void = () => {}, private readonly comparisonKind: () => string = () => 'Base') {}
  protected invalidate(): void { this.model.update(model => ({ ...model, stale: model.snapshot !== null })); }

  private documentFor(file: TaskDiffFileViewModel): TaskDiffDocumentViewModel {
    const cached = this.documents.get(file.id);
    if (cached?.patch === file.patch) return cached.document;
    const document = taskDiffDocument(file, this.parse);
    if (this.documents.size >= 32) this.documents.delete(this.documents.keys().next().value!);
    this.documents.set(file.id, { patch: file.patch, document });
    return document;
  }
  private syntaxFor(file: TaskDiffFileViewModel, document: TaskDiffDocumentViewModel, limit: number, collapsed: boolean): DiffSyntaxViewModel {
    if (collapsed || !this.syntax) return { rows: collapsed ? [] : document.rows.slice(0, limit), language: null, note: null };
    const cached = this.syntaxCache.get(file.id);
    if (cached?.patch === file.patch && cached.limit === limit) return cached.value;
    const value = this.syntax(file, document.rows.slice(0, limit));
    if (this.syntaxCache.size >= 32) this.syntaxCache.delete(this.syntaxCache.keys().next().value!);
    this.syntaxCache.set(file.id, { patch: file.patch, limit, value }); return value;
  }
  private loadSyntax(): void {
    if (this.syntaxLoadingStarted) return;
    this.syntaxLoadingStarted = true;
    void import('./task-diff-syntax').then(library => {
      if (this.disposed) return;
      this.syntax = library.taskDiffSyntax; this.syntaxCache.clear(); this.syntaxUnavailable.set(false); this.syntaxReady.set(true);
    }).catch(() => { if (!this.disposed) { this.syntaxLoadingStarted = false; this.syntaxUnavailable.set(true); } });
  }
  setContext(directory: string | null, parentBranch: string | null): void {
    const context = JSON.stringify([directory, parentBranch]);
    if (this.disposed || context === this.context) return;
    this.context = context; this.revision++; this.documents.clear(); this.syntaxCache.clear();
    this.rowLimits.set({}); this.collapsedFiles.set(new Set()); this.filter.set('');
    this.model.update(model => ({ ...model, snapshot: null, selectedId: null, error: null, stale: false, feedStart: 0, feedCount: 5 }));
    if (this.active) void this.refresh();
  }
  setActive(active: boolean): void {
    this.active = active;
    if (active && (!this.loaded() || this.stale())) void this.refresh();
  }
  originChanged(): void { this.revision++; this.model.update(model => ({ ...model, stale: true })); if (this.active) void this.refresh(); }
  setFilter(value: string): void {
    this.filter.set(value); this.closedFolders.set(new Set());
    this.model.update(model => ({ ...model, selectedId: this.filteredFiles()[0]?.id ?? null, feedStart: 0, feedCount: 5 }));
  }
  isFolderOpen(path: string): boolean { return !this.closedFolders().has(path); }
  setFolderOpen(path: string, open: boolean): void {
    if (this.isFolderOpen(path) === open) return;
    this.closedFolders.update(current => { const next = new Set(current); if (open) next.delete(path); else next.add(path); return next; });
  }
  select(id: string): void {
    const index = this.filteredFiles().findIndex(file => file.id === id);
    if (index < 0) return;
    this.model.update(model => ({ ...model, selectedId: id, feedStart: index, feedCount: 5 }));
    this.collapsedFiles.update(current => { const next = new Set(current); next.delete(id); return next; });
    if (window.matchMedia('(max-width: 1100px)').matches) this.filesOpen.set(false);
    this.navigationRequest.set({ id, sequence: ++this.navigationSequence });
  }
  toggleFile(id: string): void {
    this.model.update(model => ({ ...model, selectedId: id }));
    this.collapsedFiles.update(current => { const next = new Set(current); if (next.has(id)) next.delete(id); else next.add(id); return next; });
  }
  showMoreRows(id: string): void { this.rowLimits.update(limits => ({ ...limits, [id]: (limits[id] ?? 80) + 400 })); }
  showLaterFiles(): void { this.model.update(model => ({ ...model, feedCount: model.feedCount + 5 })); }
  showEarlierFiles(): void {
    this.model.update(model => { const start = Math.max(0, model.feedStart - 5); return { ...model, feedStart: start, feedCount: model.feedCount + model.feedStart - start }; });
  }
  async refresh(fetchOrigin = false): Promise<void> {
    if (this.disposed || this.context === null) return;
    if (this.busy()) { this.pending = true; return; }
    const revision = this.revision; this.pending = false;
    this.loadSyntax();
    this.model.update(model => ({ ...model, busy: true, fetching: fetchOrigin, error: null }));
    try {
      const [snapshot, library] = await Promise.all([
        this.readSnapshot(fetchOrigin), import('diff'),
      ]);
      if (this.disposed || revision !== this.revision) return;
      this.parse = library.parsePatch;
      if (snapshot.state !== 'Ready') this.model.update(model => ({ ...model, stale: model.snapshot !== null, error: snapshot.message ?? 'Diff недоступен.' }));
      else {
        this.documents.clear(); this.syntaxCache.clear();
        const matching = [...snapshot.files].sort((a, b) => a.path.localeCompare(b.path, 'ru', { numeric: true }))
          .filter(file => file.path.toLocaleLowerCase('ru').includes(this.filter().trim().toLocaleLowerCase('ru')));
        this.model.update(model => {
          const selectedId = matching.some(file => file.id === model.selectedId) ? model.selectedId : matching[0]?.id ?? null;
          const index = matching.findIndex(file => file.id === selectedId);
          const start = index >= model.feedStart && index < model.feedStart + model.feedCount ? model.feedStart : Math.max(0, index);
          return { ...model, snapshot, stale: false, selectedId, feedStart: start };
        });
        if (fetchOrigin) this.originUpdated();
      }
    } catch (error) {
      if (!this.disposed && revision === this.revision) this.model.update(model => ({ ...model, stale: model.snapshot !== null,
        error: apiErrorMessage(error, 'Не удалось обновить Diff. Если есть предыдущий снимок, он сохранён и не считается актуальным.') }));
    } finally {
      this.model.update(model => ({ ...model, busy: false, fetching: false }));
      if (!this.disposed && this.active && (this.pending || revision !== this.revision)) void this.refresh();
    }
  }
  dispose(): void { this.disposed = true; this.revision++; this.documents.clear(); this.syntaxCache.clear(); }
}
