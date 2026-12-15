import { computed, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { OpenCodeModelModel } from '../../../shared/models/todo-graph.models';
import { TaskDiffFileModel } from '../../../shared/git-diff/entities/task-diff.model';
import { GitDiffViewModel } from '../../../shared/git-diff/entities/git-diff.view-model';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { WorktreeReviewApiServiceInterface } from '../shared/services/worktree-review-api.service.interface';
import { PendingReviewMutation, ReplyPage, ReviewDetail, ReviewDraft, ReviewLine, ReviewState, WorktreeComment } from './worktree-review.model';
import { AiProfileSelection } from '../../../shared/components/ai-profile/entities/ai-profile.view-model';
import { CommentDiscussionViewModel } from './comment-discussion.view-model';
import { CommentLineRelevance, unknownLineRelevance } from '../../../shared/git-diff/entities/comment-line-relevance';
import { ReviewCodeViewModel } from './review-code.view-model';

const empty = (): ReviewState => ({ items: [], nextBefore: null, openCount: 0, totalCount: 0, activeJob: null, latestJob: null });
const statusLabel = (status: string) => ({ Pending: 'В очереди', CreatingChat: 'Создаём чат', Awaiting: 'ИИ отвечает', Answered: 'Ответ ИИ',
  NeedsClarification: 'Нужно уточнение', Blocked: 'Недостаточно данных', Failed: 'Ошибка обработки', Queued: 'В очереди', Running: 'Обработка',
  Completed: 'Обработка завершена', CompletedWithIssues: 'Обработка завершена с ошибками' })[status] ?? status;
const lineLabel = (line: ReviewLine | null) => line ? `${line.side === 'Old' ? 'Было' : 'Стало'} · ${line.endNumber && line.endNumber > line.number ? `строки ${line.number}–${line.endNumber}` : `строка ${line.number}`}` : 'Весь файл';
interface Context { directory: string; comparison: 'Staged' | 'Unstaged'; ready: boolean; }
interface DetailState { loading: boolean; error: string | null; detail: ReviewDetail | null; replies: ReplyPage; }

export class WorktreeReviewViewModel {
  private readonly state = signal<ReviewState>(empty());
  private readonly draftModel = signal<ReviewDraft | null>(null);
  private readonly details = signal<Record<string, DetailState>>({});
  private readonly expanded = signal<ReadonlySet<string>>(new Set());
  private readonly cardExpansion = signal<Readonly<Record<string, boolean>>>({});
  private readonly lineRelevance = signal<Record<string, CommentLineRelevance>>({});
  private readonly relevanceLoading = signal(false);
  private relevanceRevision = 0;
  private readonly discussions = signal<Record<string, CommentDiscussionViewModel>>({});
  private readonly codeSnippets = new Map<string, ReviewCodeViewModel>();
  private readonly pending = signal<PendingReviewMutation | null>(null);
  private readonly storageBlocked = signal(false);
  private readonly storageKey: string;
  private directory = '';
  private revision = 0;
  private disposed = false;
  private refreshAgain = false;
  private poll: number | null = null;
  readonly activeView = signal<'diff' | 'comments'>('diff');
  readonly embeddedNavigation = signal(true);
  readonly commentActionsAvailable = signal(false);
  readonly filter = signal<'open' | 'resolved' | 'all'>('open');
  readonly loading = signal(false);
  readonly loadingMore = signal(false);
  readonly loaded = signal(false);
  readonly readError = signal<string | null>(null);
  readonly lastUpdated = signal<string | null>(null);
  readonly updatedLabel = computed(() => this.lastUpdated() ? new Date(this.lastUpdated()!).toLocaleTimeString('ru-RU') : '');
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly models = signal<OpenCodeModelModel[]>([]);
  readonly modelsLoading = signal(false);
  readonly modelError = signal<string | null>(null);
  readonly selectedModel = signal('');
  readonly selectedVariant = signal('');
  readonly settingsExpanded = signal(false);
  readonly profileSummary = computed(() => this.modelsLoading() ? 'Читаем профиль…' : this.modelError() ? 'Проверьте настройки' : this.selectedModel() ? this.selectedModel().split('/').slice(1).join('/') + (this.selectedVariant() ? ' · ' + this.selectedVariant() : '') : 'Выберите модель');
  readonly profileDirectory = signal('');
  readonly profileAddress = computed(() => ({ projectId: this.projectId, pluginId: 'git-changes', purpose: 'remarks', directory: this.profileDirectory(), legacyPurpose: 'remarks' as const }));
  readonly variants = computed(() => this.models().find(x => x.id === this.selectedModel())?.variants ?? []);
  readonly uncertain = computed(() => this.pending() !== null && !this.busy());
  readonly mutationsBlocked = computed(() => this.busy() || this.pending() !== null || this.storageBlocked());
  readonly openCount = computed(() => this.state().openCount);
  readonly totalCount = computed(() => this.state().totalCount);
  readonly hasMore = computed(() => this.state().nextBefore !== null);
  readonly job = computed(() => {
    const job = this.state().activeJob ?? this.state().latestJob;
    return job ? { ...job, label: statusLabel(job.status), active: !!this.state().activeJob } : null;
  });
  readonly needsAttention = computed(() => !!this.readError() || this.uncertain() || this.storageBlocked() || !!this.job()?.failed || !!this.job()?.needsAttention || Object.values(this.discussions()).some(item => item.needsAttention()));
  readonly canStart = computed(() => !this.mutationsBlocked() && !this.readError() && !this.modelsLoading() && !this.modelError() && !this.state().activeJob && this.openCount() > 0 && this.models().some(model => model.id === this.selectedModel()));
  readonly draft = computed(() => {
    const draft = this.draftModel(); if (!draft) return null;
    const ctx = this.context(), file = this.diff.files().find(x => x.path === draft.path);
    const changed = ctx.directory !== draft.directory || ctx.comparison !== draft.comparison || file?.version?.id !== draft.version.id || file.version.kind !== draft.version.kind;
    return { ...draft, lineLabel: lineLabel(draft.line),
      changed, canSave: !this.mutationsBlocked() && ctx.ready && !changed && !!draft.text.trim() && draft.text.length <= 8000 };
  });
  readonly editorInFeed = computed(() => this.activeView() === 'diff' && this.draft()?.directory === this.context().directory &&
    this.diff.cards().some(x => x.file.path === this.draft()?.path));
  readonly allItems = computed(() => this.state().items.map((item, index) => {
    const file = this.diff.files().find(x => x.path === item.target.path), reply = item.latestReply, discussion = this.discussions()[item.id];
    const execution = discussion?.latestExecutionReplySequence() === reply?.sequence ? discussion?.latestExecution() : null;
    const version = !this.diff.loaded() || this.diff.stale() ? 'Актуальность не проверена' : !file ? 'Файла нет в текущем Diff'
      : item.target.comparison !== this.context().comparison ? 'Другой вид изменений' : item.target.fileVersion.kind !== 'ContentFingerprint' || file.version?.kind !== 'ContentFingerprint' ? 'Содержимое не подтверждено'
        : file.version.id === item.target.fileVersion.id ? 'Версия совпадает' : 'Другая версия';
    const status = item.resolved ? 'Resolved' : execution?.status ?? reply?.status ?? 'NotSubmitted';
    const statusText = status === 'Resolved' ? 'Закрыто' : status === 'NotSubmitted' ? 'Не обработано' : execution && !item.resolved ? ({ Queued: 'Правки в очереди', CreatingChat: 'Подготовка правок', Running: 'Вносятся правки', Completed: 'Правки выполнены', Blocked: 'Правки заблокированы', Cancelled: 'Правки остановлены', Interrupted: 'Правки прерваны', Uncertain: 'Проверьте исполнение' })[status] ?? statusLabel(status) : statusLabel(status);
    const statusIcon = ({ Pending: 'schedule', Queued: 'schedule', CreatingChat: 'progress_activity', Running: 'progress_activity', Awaiting: 'progress_activity', Answered: 'task_alt', Completed: 'task_alt', Uncertain: 'help', Failed: 'error', Blocked: 'block', NeedsClarification: 'help', Resolved: 'task_alt', NotSubmitted: 'chat_bubble_outline' })[status] ?? 'info';
    return { ...item, ordinal: index + 1, fileName: item.target.path.split('/').at(-1) ?? item.target.path,
      lineCode: item.target.line ? `L${item.target.line.number}${item.target.line.endNumber && item.target.line.endNumber > item.target.line.number ? '–' + item.target.line.endNumber : ''}` : 'Файл',
      cardExpanded: this.cardExpanded(item), statusText, statusIcon, discussion,
      lineRelevance: item.target.line ? this.lineRelevance()[item.id] ?? unknownLineRelevance() : null,
      relevanceLoading: !!item.target.line && this.relevanceLoading() && !this.lineRelevance()[item.id],
      statusTone: status === 'Failed' || status === 'Blocked' ? 'error' : ['Pending', 'Queued', 'CreatingChat', 'Running', 'Awaiting', 'Uncertain', 'NeedsClarification'].includes(status) ? 'pending' : ['Answered', 'Completed', 'Resolved'].includes(status) ? 'success' : 'neutral',
      path: item.target.path, lineLabel: lineLabel(item.target.line),
      comparisonLabel: item.target.comparison === 'Parent' ? 'Parent · родительская ветка' : item.target.comparison === 'Staged' ? 'Staged · индекс' : 'Unstaged · рабочее дерево',
      lineText: item.target.line?.text ?? null, code: this.codeSnippets.get(item.id) ?? null, date: new Date(item.createdAt).toLocaleString('ru-RU'), version,
      reply: reply ? { ...reply, label: statusLabel(reply.status), chatUrl: reply.chatId ? `/api/opencode/chats/${encodeURIComponent(reply.chatId)}` : null } : null,
      expanded: this.expanded().has(item.id), detail: this.details()[item.id] ?? null };
  }));
  readonly items = computed(() => this.allItems().filter(x => this.filter() === 'all' || x.resolved === (this.filter() === 'resolved')));
  forFile(path: string) { return this.allItems().filter(x => x.path === path && !x.resolved); }
  selectFilter(value: string): void { if (value === 'open' || value === 'resolved' || value === 'all') this.filter.set(value); }
  private codeFor(item: WorktreeComment): ReviewCodeViewModel | null {
    const line = item.target.line; if (!line) return null;
    const path = line.side === 'Old' ? item.target.oldPath ?? item.target.path : item.target.path;
    const prior = this.codeSnippets.get(item.id);
    if (prior && prior.text === line.text && prior.path === path && prior.firstLine === line.number) return prior;
    prior?.dispose();
    const snippet = new ReviewCodeViewModel(path, line.text, line.number);
    this.codeSnippets.set(item.id, snippet); void snippet.prepare(); return snippet;
  }
  private cardExpanded(item: WorktreeComment): boolean { return this.cardExpansion()[item.id] ?? false; }
  toggleCard(id: string): void {
    const item = this.state().items.find(item => item.id === id); if (!item) return;
    const expanded = !this.cardExpanded(item);
    this.cardExpansion.set(expanded ? { [id]: true } : {});
    if (expanded && item.latestReply) void this.discussions()[id]?.load();
  }
  collapseCards(): void { this.cardExpansion.set({}); }
  private ensureDiscussions(items: WorktreeComment[]): void {
    const discussions = { ...this.discussions() };
    for (const item of items) {
      this.codeFor(item);
      if (!discussions[item.id]) discussions[item.id] = new CommentDiscussionViewModel(this.api, this.projectId, item.id, this.directory,
        () => this.state().items.find(row => row.id === item.id), () => ({ model: this.selectedModel(), variant: this.selectedVariant() }), () => this.refresh());
    }
    this.discussions.set(discussions);
  }
  async openComment(id: string): Promise<void> {
    if (!/^[0-9a-f-]{36}$/i.test(id)) return;
    this.activeView.set('comments'); await this.refresh();
    try {
      if (!this.state().items.some(item => item.id === id)) {
        const detail = await this.api.detail(this.projectId, id);
        this.ensureDiscussions([detail.comment]); this.state.update(state => ({ ...state, items: [detail.comment, ...state.items] }));
        void this.checkLineRelevance();
      }
      this.cardExpansion.set({ [id]: true }); void this.discussions()[id]?.load();
    } catch (error) { this.error.set(apiErrorMessage(error, 'Замечание недоступно.')); }
  }

  constructor(private readonly api: WorktreeReviewApiServiceInterface, private readonly projectId: string,
    private readonly context: () => Context, readonly diff: GitDiffViewModel) {
    this.storageKey = `todograph:worktree-review-pending:v1:${projectId}`;
    try {
      const raw = sessionStorage.getItem(this.storageKey);
      if (raw) {
        const pending = JSON.parse(raw) as PendingReviewMutation;
        if (!['comment', 'job', 'comment-job', 'decision'].includes(pending.kind) || !pending.request || !/^[0-9a-f-]{36}$/i.test(pending.request.requestId) ||
          pending.kind === 'comment' && (!pending.request.directory || !pending.request.text || !pending.request.expectedVersion?.id) ||
          pending.kind === 'job' && (!pending.request.directory || !pending.request.model) || pending.kind === 'comment-job' && (!pending.id || !pending.request.model || !Number.isInteger(pending.request.expectedRevision)) || pending.kind === 'decision' && !pending.id) throw new Error('Invalid pending');
        this.pending.set(pending); this.error.set('Исход прошлой отправки не подтверждён. Проверьте его тем же запросом; новая отправка заблокирована.');
      }
    } catch { this.storageBlocked.set(true); this.error.set('Запись ожидающей отправки повреждена. Сначала проверьте историю; новые действия заблокированы.'); }
  }
  activate(): void {
    const directory = this.context().directory;
    if (directory !== this.directory) { this.codeSnippets.forEach(item => item.dispose()); this.codeSnippets.clear(); }
    if (directory !== this.directory) { Object.values(this.discussions()).forEach(item => item.dispose()); this.discussions.set({}); this.directory = directory; this.revision++; this.state.set(empty()); this.loaded.set(false); this.readError.set(null); this.lastUpdated.set(null); this.lineRelevance.set({}); this.expanded.set(new Set()); this.cardExpansion.set({}); this.details.set({}); this.selectedModel.set(''); this.selectedVariant.set(''); this.profileDirectory.set(directory); }
    if (directory) void this.refresh();
  }
  show(view: 'diff' | 'comments'): void { this.activeView.set(view); if (view === 'comments') void this.refresh(); }
  private async checkLineRelevance(): Promise<void> {
    const revision = ++this.relevanceRevision, directory = this.directory;
    if (!this.commentActionsAvailable()) { this.lineRelevance.set({}); this.relevanceLoading.set(false); return; }
    this.relevanceLoading.set(true);
    try {
      const result = await this.api.lineRelevance(this.projectId, directory, this.state().items);
      if (!this.disposed && revision === this.relevanceRevision && directory === this.context().directory) this.lineRelevance.set(result);
    } finally { if (revision === this.relevanceRevision) this.relevanceLoading.set(false); }
  }
  async refresh(more = false): Promise<void> {
    if (this.disposed || !this.context().directory || more && !this.hasMore()) return;
    if (this.loading()) { if (!more) this.refreshAgain = true; return; }
    const directory = this.context().directory, revision = this.revision, before = more ? this.state().nextBefore : null;
    this.loading.set(true);
    this.loadingMore.set(more);
    try {
      let page = await this.api.read(this.projectId, directory, before);
      if (!more) {
        const loadedCount = this.state().items.length;
        while (page.nextBefore !== null && page.items.length < loadedCount) {
          if (this.disposed || revision !== this.revision || directory !== this.context().directory) return;
          const previous = await this.api.read(this.projectId, directory, page.nextBefore);
          if (previous.nextBefore !== null && previous.nextBefore >= page.nextBefore) throw new Error('Invalid review cursor');
          const ids = new Set(page.items.map(x => x.id));
          page = { ...page, items: [...page.items, ...previous.items.filter(x => !ids.has(x.id))], nextBefore: previous.nextBefore };
        }
      }
      if (this.disposed || revision !== this.revision || directory !== this.context().directory) return;
      this.loaded.set(true);
      this.ensureDiscussions(page.items);
      this.state.update(state => ({ ...page, items: more ? [...state.items, ...page.items.filter(x => !state.items.some(old => old.id === x.id))]
        : page.items }));
      this.readError.set(null);
      if (!more) this.lastUpdated.set(new Date().toISOString());
      for (const item of this.state().items) if (item.latestReply) void this.discussions()[item.id]?.load();
      void this.checkLineRelevance();
      this.schedulePoll(!!page.activeJob);
    } catch (error) { if (!this.disposed && revision === this.revision) this.readError.set(apiErrorMessage(error, 'Не удалось загрузить замечания worktree.')); }
    finally {
      this.loading.set(false);
      this.loadingMore.set(false);
      if (!this.disposed && this.refreshAgain) { this.refreshAgain = false; void this.refresh(); }
      else if (!this.disposed) this.schedulePoll(!!this.state().activeJob);
    }
  }
  private schedulePoll(active: boolean): void {
    if (this.poll !== null) window.clearTimeout(this.poll);
    this.poll = active && !this.disposed ? window.setTimeout(() => { this.poll = null; void this.refresh(); }, 1800) : null;
  }
  profileChanged(selection: AiProfileSelection): void {
    this.selectedModel.set(selection.model); this.selectedVariant.set(selection.variant); this.modelsLoading.set(selection.loading); this.modelError.set(selection.error || null);
    this.models.set(selection.models.map(model => ({ id: model.id, name: model.name ?? model.id, providerId: model.id.split('/')[0], variants: [...model.variants] })));
  }
  canComment(file: TaskDiffFileModel, line?: ReviewLine & { text: string }): boolean {
    return !this.mutationsBlocked() && this.context().ready && !!file.version && (!line || file.kind === 'Text' && file.version.kind === 'ContentFingerprint' && line.text.length <= 8000);
  }
  begin(file: TaskDiffFileModel, line?: ReviewLine & { text: string }): void {
    if (!this.canComment(file, line)) return;
    const old = this.draftModel(), changed = this.draft()?.changed;
    if (old?.text.trim() && (!changed || old.path !== file.path || old.directory !== this.context().directory)) { this.error.set('Сначала сохраните или отмените открытый черновик. Его адрес и текст сохранены.'); return; }
    this.draftModel.set({ directory: this.context().directory, comparison: this.context().comparison, path: file.path, fileId: file.id,
      version: file.version!, text: old?.text ?? '', line: line ?? null }); this.error.set(null); this.activeView.set('diff');
  }
  edit(text: string): void { if (!this.mutationsBlocked()) this.draftModel.update(draft => draft ? { ...draft, text } : null); }
  cancel(): void { if (!this.mutationsBlocked()) this.draftModel.set(null); }
  save(): Promise<void> {
    const draft = this.draft(); if (!draft?.canSave) return Promise.resolve();
    return this.mutate({ kind: 'comment', request: { requestId: crypto.randomUUID(), directory: draft.directory, comparison: draft.comparison,
      fileId: draft.fileId, expectedVersion: draft.version, text: draft.text.trim(), ...(draft.line ? { line: { side: draft.line.side, number: draft.line.number, ...(draft.line.endNumber != null ? { endNumber: draft.line.endNumber } : {}) } } : {}) } });
  }
  start(): Promise<void> {
    if (!this.canStart()) return Promise.resolve();
    return this.mutate({ kind: 'job', request: { requestId: crypto.randomUUID(), directory: this.context().directory,
      model: this.selectedModel(), variant: this.selectedVariant() || null } });
  }
  startComment(item: WorktreeComment): Promise<void> {
    if (item.resolved || !this.canStart() || this.loading() || !this.commentActionsAvailable()) return Promise.resolve();
    return this.mutate({ kind: 'comment-job', id: item.id, request: { requestId: crypto.randomUUID(), expectedRevision: item.revision,
      model: this.selectedModel(), variant: this.selectedVariant() || null } });
  }
  decide(item: WorktreeComment): Promise<void> {
    if (this.mutationsBlocked()) return Promise.resolve();
    return this.mutate({ kind: 'decision', id: item.id, request: { requestId: crypto.randomUUID(), expectedRevision: item.revision, resolved: !item.resolved } });
  }
  retry(): Promise<void> { const pending = this.pending(); return pending && !this.busy() ? this.mutate(pending, true) : Promise.resolve(); }
  private async mutate(pending: PendingReviewMutation, recovery = false): Promise<void> {
    if (this.disposed || this.busy() || this.storageBlocked()) return;
    try { sessionStorage.setItem(this.storageKey, JSON.stringify(pending)); }
    catch { this.error.set('Не удалось сохранить RequestId в этой вкладке. Действие не отправлено.'); return; }
    this.pending.set(pending); this.busy.set(true); this.error.set(null); this.notice.set(null);
    try {
      if (pending.kind === 'comment') {
        const saved = await this.api.add(this.projectId, pending.request);
        if (!saved.comment?.id || saved.comment.text !== pending.request.text || saved.comment.target.fileId !== pending.request.fileId ||
          saved.comment.target.comparison !== pending.request.comparison || saved.comment.target.fileVersion.kind !== pending.request.expectedVersion.kind ||
          saved.comment.target.fileVersion.id !== pending.request.expectedVersion.id || saved.comment.target.line?.side !== pending.request.line?.side ||
          saved.comment.target.line?.number !== pending.request.line?.number ||
          (saved.comment.target.line?.endNumber ?? saved.comment.target.line?.number) !== (pending.request.line?.endNumber ?? pending.request.line?.number)) throw new Error('Unconfirmed comment receipt');
        this.draftModel.set(null); this.notice.set('Замечание сохранено. Обработка ИИ запускается отдельно.');
      } else if (pending.kind === 'job' || pending.kind === 'comment-job') {
        const saved = pending.kind === 'job' ? await this.api.start(this.projectId, pending.request) : await this.api.startComment(this.projectId, pending.id, pending.request);
        if (saved.requestId !== pending.request.requestId || !saved.jobId || !saved.commentIds?.length || new Set(saved.commentIds).size !== saved.commentIds.length) throw new Error('Unconfirmed job receipt');
        if (pending.kind === 'comment-job' && (saved.commentIds.length !== 1 || saved.commentIds[0] !== pending.id)) throw new Error('Unconfirmed single-comment receipt');
        this.notice.set(`Передано замечаний: ${saved.commentIds.length}. Новые комментарии останутся для следующего запуска.`);
      } else {
        const saved = await this.api.decide(this.projectId, pending.id, pending.request);
        if (saved.commentId !== pending.id || saved.requestId !== pending.request.requestId || saved.resolved !== pending.request.resolved || saved.revision !== pending.request.expectedRevision + 1) throw new Error('Unconfirmed decision receipt');
        this.state.update(state => ({ ...state, items: state.items.map(item => item.id === pending.id ? { ...item, resolved: saved.resolved, revision: saved.revision } : item) }));
      }
      if (this.disposed) return;
      sessionStorage.removeItem(this.storageKey); this.pending.set(null); await this.refresh();
    } catch (error) {
      if (this.disposed) return;
      const definitive = !recovery && error instanceof HttpErrorResponse && [400, 403, 404, 409].includes(error.status);
      if (definitive) { this.pending.set(null); try { sessionStorage.removeItem(this.storageKey); } catch { /* Exact replay remains safe. */ } }
      this.error.set(definitive ? apiErrorMessage(error, 'Действие не выполнено. Обновите данные перед повтором.')
        : 'Исход отправки не подтверждён. Повторите исходный запрос кнопкой проверки; новый RequestId не создаётся.');
    } finally { this.busy.set(false); }
  }
  acknowledgeStorage(): void {
    try { sessionStorage.removeItem(this.storageKey); this.storageBlocked.set(false); this.error.set(null); }
    catch { this.error.set('Хранилище вкладки недоступно. Новые действия заблокированы.'); }
  }
  readonly recoveryBlocked = this.storageBlocked.asReadonly();
  async toggleDetail(id: string): Promise<void> {
    if (this.expanded().has(id)) { this.expanded.update(set => { const next = new Set(set); next.delete(id); return next; }); return; }
    this.expanded.update(set => new Set([...set, id]));
    await this.loadDetail(id);
  }
  async openOriginalContext(id: string): Promise<void> {
    if (!this.state().items.some(item => item.id === id)) return;
    this.expanded.update(set => new Set([...set, id]));
    await this.loadDetail(id);
  }
  async loadDetail(id: string, more = false): Promise<void> {
    if (this.details()[id]?.loading) return;
    const prior = this.details()[id];
    this.details.update(all => ({ ...all, [id]: { loading: true, error: null, detail: prior?.detail ?? null, replies: prior?.replies ?? { items: [], nextBefore: null } } }));
    try {
      const [detail, replies] = await Promise.all([prior?.detail ? Promise.resolve(prior.detail) : this.api.detail(this.projectId, id), this.api.replies(this.projectId, id, more ? prior?.replies.nextBefore ?? null : null)]);
      if (this.disposed) return;
      this.details.update(all => ({ ...all, [id]: { loading: false, error: null, detail, replies: { ...replies, items: more ? [...(prior?.replies.items ?? []), ...replies.items] : replies.items } } }));
    } catch (error) { if (!this.disposed) this.details.update(all => ({ ...all, [id]: { loading: false, error: apiErrorMessage(error, 'Исходный контекст недоступен.'), detail: prior?.detail ?? null, replies: prior?.replies ?? { items: [], nextBefore: null } } })); }
  }
  jump(id: string): void {
    const item = this.state().items.find(x => x.id === id), file = this.diff.files().find(x => x.path === item?.target.path);
    if (!file || item?.target.comparison !== this.context().comparison) { this.cardExpansion.set({ [id]: true }); void this.toggleDetail(id); return; }
    this.activeView.set('diff'); this.diff.setFilter(''); this.diff.select(file.id);
  }
  dispose(): void { this.disposed = true; this.revision++; this.codeSnippets.forEach(item => item.dispose()); this.codeSnippets.clear(); Object.values(this.discussions()).forEach(item => item.dispose()); if (this.poll !== null) window.clearTimeout(this.poll); }
}
