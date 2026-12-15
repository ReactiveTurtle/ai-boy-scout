import { computed, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { TaskFileCommentsApiServiceInterface } from '../shared/services/task-file-comments-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { TaskDiffFileModel, TaskDiffVersionModel } from './task-diff.model';
import { PendingTaskFileCommentModel, TaskFileCommentDetailModel, TaskFileCommentDraftModel, TaskFileCommentModel, TaskFileCommentsModel, TaskFileCommentLineModel, TaskFileCommentLineContextModel } from './task-file-comments.model';

interface Context { runId: string | null; archived: boolean; ready: boolean; files: TaskDiffFileModel[]; }
interface DetailState { data: TaskFileCommentDetailModel | null; loading: boolean; error: string | null; }
const sameVersion = (a: TaskDiffVersionModel | null | undefined, b: TaskDiffVersionModel) => !!a && a.id === b.id && a.kind === b.kind;
const validVersion = (value: TaskDiffVersionModel | null | undefined) => !!value && typeof value.id === 'string' && /^v1:[0-9A-F]{64}$/.test(value.id) && ['ContentFingerprint', 'MetadataOnly'].includes(value.kind);
const validLine = (line: TaskFileCommentLineModel | null | undefined) => line == null || ['Old', 'New'].includes(line.side) && Number.isInteger(line.number) && line.number > 0 && line.number <= 2147483647;
const sameLine = (a: TaskFileCommentLineModel | null | undefined, b: TaskFileCommentLineModel | null | undefined) => a?.side === b?.side && a?.number === b?.number;
const lineLabel = (line: TaskFileCommentLineModel | null | undefined) => line ? `${line.side === 'Old' ? 'Было' : 'Стало'} · строка ${line.number}` : null;

export class TaskFileCommentsViewModel {
  private readonly model = signal<TaskFileCommentsModel>({ items: [], nextBefore: null, loaded: false, loading: false, historyOpen: false,
    filter: null, historyError: null, draft: null, pending: null, sending: false, requiresRebind: false, error: null, notice: null });
  private readonly details = signal<Record<string, DetailState>>({});
  private readonly expanded = signal<ReadonlySet<string>>(new Set());
  private readonly storageKey: string;
  private disposed = false;
  private revision = 0;
  private refreshPending = false;
  private focusSequence = 0;
  private focusedSequence = 0;
  private readonly recoveryBlock = signal(false);
  readonly recoveryBlocked = this.recoveryBlock.asReadonly();
  readonly focusRequest = signal(0);
  readonly historyFocusRequest = signal(0);
  readonly savedFocusRequest = signal(0);
  private readonly lastTargetPath = signal<string | null>(null);
  readonly editorPath = computed(() => this.model().draft?.path ?? this.lastTargetPath());
  readonly loading = computed(() => this.model().loading);
  readonly loaded = computed(() => this.model().loaded);
  readonly historyOpen = computed(() => this.model().historyOpen);
  readonly historyError = computed(() => this.model().historyError);
  readonly historyCount = computed(() => `${this.model().items.length}${this.model().nextBefore === null ? '' : '+'}`);
  readonly filter = computed(() => this.model().filter);
  readonly hasMore = computed(() => this.model().nextBefore !== null);
  readonly notice = computed(() => this.model().notice);
  readonly error = computed(() => this.model().error);
  readonly sending = computed(() => this.model().sending);
  readonly uncertain = computed(() => this.model().pending !== null && !this.model().sending);
  readonly needsAttention = computed(() => this.uncertain() || this.recoveryBlocked() || this.model().requiresRebind);
  readonly canStart = computed(() => !this.recoveryBlock() && !this.model().pending && this.context().ready && !this.context().archived);
  canStartLine(file: TaskDiffFileModel, text: string): boolean { return this.canStart() && file.kind === 'Text' && file.version?.kind === 'ContentFingerprint' && text.length <= 8000; }
  readonly draft = computed(() => {
    const state = this.model(), draft = state.draft;
    if (!draft) return null;
    const context = this.context();
    const current = context.files.find(file => file.path === draft.path);
    const changed = state.requiresRebind || context.runId !== draft.runId || !sameVersion(current?.version, draft.version);
    return { path: draft.path, text: draft.text, version: draft.version.id.slice(3, 15), metadataOnly: draft.version.kind === 'MetadataOnly',
      limitation: draft.limitation, line: draft.line ?? null, lineLabel: lineLabel(draft.line), frozen: state.pending !== null, changed,
      contextUnavailable: !context.ready || context.archived,
      canRebind: !draft.line && !state.pending && context.ready && !context.archived && !!current?.version,
      canSave: !state.sending && (state.pending !== null || context.ready && !context.archived && !changed && !!draft.text.trim() && draft.text.length <= 8000) };
  });
  private readonly allItems = computed(() => {
    const context = this.context(), state = this.model();
    return state.items.map(item => {
      const file = context.files.find(file => file.id === item.target.fileId) ?? context.files.find(file => file.path === item.target.path);
      const weak = item.target.fileVersion.kind === 'MetadataOnly' || file?.version?.kind === 'MetadataOnly';
      const versionLabel = !context.ready || file && !file.version ? 'Актуальность не проверена' : weak ? 'Содержимое не подтверждено'
        : !file ? 'Файла нет в текущем Diff' : sameVersion(file.version, item.target.fileVersion) ? 'Версия совпадает' : 'Другая версия';
      const detail = this.details()[item.id];
      return { id: item.id, text: item.text, path: item.target.path, oldPath: item.target.oldPath, lineLabel: lineLabel(item.target.line), lineText: item.target.line?.text ?? null,
        createdAt: new Date(item.createdAt).toLocaleString('ru-RU'), versionLabel,
        otherRun: item.target.runId !== context.runId, runLabel: item.target.runId ?? 'Без процесса',
        baseRef: item.target.baseRef, baseCommit: item.target.baseCommit, version: item.target.fileVersion.id,
        observedAt: new Date(item.target.observedAt).toLocaleString('ru-RU'), metadataOnly: item.target.fileVersion.kind === 'MetadataOnly',
        limitation: item.target.limitation, expanded: this.expanded().has(item.id),
        detail: detail ? { loading: detail.loading, error: detail.error, patch: detail.data?.patch ?? null, loaded: !!detail.data } : null };
    });
  });
  readonly items = computed(() => this.allItems().filter(item => this.filter() === null || item.path === this.filter()));
  forFile(path: string) { return this.allItems().filter(item => item.path === path); }
  focusEditor(): void { this.focusRequest.set(++this.focusSequence); }
  consumeEditorFocus(sequence: number): boolean {
    if (sequence <= this.focusedSequence) return false;
    this.focusedSequence = sequence; return true;
  }

  constructor(private readonly api: TaskFileCommentsApiServiceInterface, private readonly projectId: string, private readonly taskId: string,
    private readonly context: () => Context, private readonly invalidateDiff: () => void) {
    this.storageKey = `todograph:file-comment-pending:v1:${projectId}:${taskId}`;
    try {
      const raw = sessionStorage.getItem(this.storageKey);
      if (raw) {
        const pending = JSON.parse(raw) as PendingTaskFileCommentModel;
        const request = pending.request, draft = pending.draft;
        if (typeof request?.requestId !== 'string' || !/^[0-9a-f-]{36}$/i.test(request.requestId) || typeof request.fileId !== 'string' ||
          !validVersion(request.expectedVersion) || typeof request.text !== 'string' || !request.text.trim() || request.text.length > 8000 ||
          request.expectedRunId !== null && typeof request.expectedRunId !== 'string' || typeof draft?.path !== 'string' || !draft.path ||
            draft.fileId !== request.fileId || draft.runId !== request.expectedRunId || !sameVersion(draft.version, request.expectedVersion) ||
            !validLine(request.line) || !validLine(draft.line) || !sameLine(request.line, draft.line) || draft.line && typeof draft.line.text !== 'string')
          throw new Error('Invalid pending comment');
        this.model.update(state => ({ ...state, pending, draft: { ...pending.draft, text: pending.request.text },
          error: 'Исход прошлой отправки не подтверждён. Проверьте его повтором того же запроса; текст и версия не меняются.' }));
      }
    } catch {
      this.recoveryBlock.set(true);
      this.model.update(state => ({ ...state, error: 'Не удалось восстановить ожидающую отправку из этой вкладки. Не создавайте её заново, пока не проверите историю.' }));
    }
  }
  activate(): void { void this.refreshHistory(); if (this.model().draft) this.focusRequest.set(++this.focusSequence); }
  count(path: string): string | null {
    const state = this.model(), count = state.items.filter(item => item.target.path === path).length;
    return count ? `${state.loaded && state.nextBefore === null ? '' : '≥ '}${count}` : null;
  }
  setHistoryOpen(open: boolean): void { if (this.historyOpen() !== open) this.model.update(state => ({ ...state, historyOpen: open })); }
  showHistory(path: string | null = null): void {
    this.model.update(state => ({ ...state, historyOpen: true, filter: path }));
    this.historyFocusRequest.update(value => value + 1);
    if (!this.loaded()) void this.refreshHistory();
  }
  begin(file: TaskDiffFileModel, line?: TaskFileCommentLineContextModel): void {
    if (this.disposed) return;
    const state = this.model();
    if (line && (!validLine(line) || !this.canStartLine(file, line.text))) return;
    if (line && state.draft?.line && state.draft.path === file.path && this.draft()?.changed && !state.pending && this.canStart() && file.version) {
      this.lastTargetPath.set(file.path);
      this.model.update(current => ({ ...current, draft: { ...this.target(file, line), text: current.draft!.text }, requiresRebind: false, error: null,
        notice: 'Черновик явно привязан к заново выбранной строке показанной версии. Комментарий ещё не сохранён.' }));
      this.focusEditor(); return;
    }
    if (state.pending || state.draft?.text.trim()) {
      this.model.update(current => ({ ...current, error: state.pending ? 'Сначала подтвердите исход предыдущей отправки тем же запросом.'
        : state.draft?.fileId === file.id && sameLine(state.draft.line, line) ? current.error : 'Сначала сохраните или отмените открытый черновик. Его файл, строка и версия сохранены.' }));
    } else if (this.canStart() && file.version) {
      this.lastTargetPath.set(file.path);
      this.model.update(current => ({ ...current, draft: this.target(file, line), requiresRebind: false, error: null, notice: null }));
    }
    this.focusRequest.set(++this.focusSequence);
  }
  edit(text: string): void {
    if (this.model().pending || this.sending()) return;
    this.model.update(state => ({ ...state, draft: state.draft ? { ...state.draft, text } : null, notice: null }));
  }
  cancel(): void {
    if (!this.model().pending && !this.sending()) this.model.update(state => ({ ...state, draft: null, error: null, requiresRebind: false }));
  }
  acknowledgeRecovery(): void {
    if (!this.recoveryBlock()) return;
    try { sessionStorage.removeItem(this.storageKey); }
    catch { this.model.update(state => ({ ...state, error: 'Хранилище вкладки недоступно. Отправка заблокирована; история остаётся доступной для проверки.' })); return; }
    this.recoveryBlock.set(false);
    this.model.update(state => ({ ...state, error: null, notice: 'Повреждённая запись отправки сброшена после вашей проверки истории. Новый комментарий не создан.' }));
  }
  rebind(): void {
    const state = this.model(), context = this.context();
    const file = context.files.find(file => file.path === state.draft?.path);
    if (state.pending || !this.draft()?.canRebind || !file?.version) return;
    this.model.update(current => ({ ...current, draft: { ...this.target(file), text: current.draft!.text }, requiresRebind: false, error: null }));
    this.focusRequest.set(++this.focusSequence);
  }
  private target(file: TaskDiffFileModel, line?: TaskFileCommentLineContextModel): TaskFileCommentDraftModel {
    return { path: file.path, fileId: file.id, fileKind: file.kind, limitation: file.message,
      version: { ...file.version! }, runId: this.context().runId, text: '', ...(line ? { line: { ...line } } : {}) };
  }

  async save(): Promise<void> {
    if (this.disposed || !this.draft()?.canSave) return;
    const draft = this.model().draft!;
    const checkingUnknownOutcome = this.model().pending !== null;
    const pending = this.model().pending ?? { draft: { ...draft, text: draft.text.trim() }, request: { requestId: crypto.randomUUID(),
      expectedRunId: draft.runId, fileId: draft.fileId, expectedVersion: draft.version, text: draft.text.trim(),
      ...(draft.line ? { line: { side: draft.line.side, number: draft.line.number } } : {}) } };
    try { sessionStorage.setItem(this.storageKey, JSON.stringify(pending)); }
    catch { this.model.update(state => ({ ...state, error: 'Не удалось сохранить идентификатор отправки в этой вкладке. Запрос не отправлен; сохраните текст и проверьте доступность хранилища браузера.' })); return; }
    this.model.update(state => ({ ...state, pending, sending: true, error: null, notice: null }));
    try {
      const saved = await this.api.add(this.projectId, this.taskId, pending.request);
      if (!saved?.id || saved.text !== pending.request.text || saved.target?.fileId !== pending.request.fileId ||
        saved.target.runId !== pending.request.expectedRunId || !sameVersion(saved.target.fileVersion, pending.request.expectedVersion) || !sameLine(saved.target.line, pending.request.line))
        throw new Error('Unconfirmed comment receipt');
      if (this.disposed) return; // Pending payload remains available after reloading this tab.
      let notice = 'Комментарий сохранён. Это действие не передаёт замечание агенту.';
      try { sessionStorage.removeItem(this.storageKey); } catch { notice += ' Браузер не очистил квитанцию: после перезагрузки проверьте её тем же запросом.'; }
      this.revision++;
      this.lastTargetPath.set(saved.target.path);
      this.details.update(details => ({ ...details, [saved.id]: { data: saved, loading: false, error: null } }));
      this.model.update(state => ({ ...state, items: [this.summary(saved), ...state.items.filter(item => item.id !== saved.id)],
        draft: null, pending: null, requiresRebind: false, historyOpen: true, filter: saved.target.path, notice }));
      this.savedFocusRequest.update(value => value + 1);
      void this.refreshHistory();
    } catch (error) {
      if (this.disposed) return;
      // During recovery, validation/permission/scope errors can occur BEFORE the server looks up
      // RequestId. They do not prove that the earlier unknown send was never committed.
      const definitive = error instanceof HttpErrorResponse && [400, 403, 404, 409].includes(error.status) &&
        (!checkingUnknownOutcome || error.status === 409);
      const conflict = error instanceof HttpErrorResponse && error.status === 409;
      if (conflict) this.invalidateDiff();
      if (definitive) { try { sessionStorage.removeItem(this.storageKey); } catch { /* Same-ID recovery remains safe. */ } }
      this.model.update(state => ({ ...state, pending: definitive ? null : pending,
        requiresRebind: conflict,
        error: definitive ? apiErrorMessage(error, 'Комментарий не сохранён. Черновик оставлен.')
          : 'Не удалось подтвердить сохранение. Текст и версия зафиксированы; повторите тот же запрос, чтобы проверить исход без дубля.' }));
    } finally { this.model.update(state => ({ ...state, sending: false })); }
  }
  async refreshHistory(): Promise<void> { await this.readHistory(false); }
  async more(): Promise<void> { await this.readHistory(true); }
  private async readHistory(more: boolean): Promise<void> {
    if (this.disposed || more && (!this.loaded() || !this.hasMore())) return;
    if (this.loading()) { if (!more) this.refreshPending = true; return; }
    const revision = this.revision, previous = this.model();
    const known = new Set(previous.items.map(item => item.id));
    this.model.update(state => ({ ...state, loading: true, historyError: null }));
    try {
      let page = await this.api.list(this.projectId, this.taskId, more ? previous.nextBefore : null);
      const items = [...page.items];
      while (!more && known.size && page.nextBefore !== null && !page.items.some(item => known.has(item.id))) {
        page = await this.api.list(this.projectId, this.taskId, page.nextBefore); items.push(...page.items);
      }
      if (this.disposed || revision !== this.revision) return;
      const incoming = new Set(items.map(item => item.id));
      this.model.update(state => ({ ...state, items: more ? [...state.items, ...items.filter(item => !known.has(item.id))]
        : [...items, ...state.items.filter(item => !incoming.has(item.id))], loaded: true,
        nextBefore: more || !previous.loaded || known.size === 0 ? page.nextBefore : state.nextBefore }));
    } catch (error) { if (!this.disposed) this.model.update(state => ({ ...state, historyError: apiErrorMessage(error, 'Не удалось загрузить историю комментариев. Показанные ранее заметки сохранены.') })); }
    finally {
      this.model.update(state => ({ ...state, loading: false }));
      if (!this.disposed && (this.refreshPending || revision !== this.revision)) { this.refreshPending = false; void this.refreshHistory(); }
    }
  }
  async toggleDetail(id: string): Promise<void> {
    const open = !this.expanded().has(id);
    this.expanded.update(ids => { const next = new Set(ids); if (open) next.add(id); else next.delete(id); return next; });
    if (open && !this.details()[id]?.data) await this.loadDetail(id);
  }
  async loadDetail(id: string): Promise<void> {
    if (this.disposed || this.details()[id]?.loading) return;
    this.details.update(details => ({ ...details, [id]: { data: null, loading: true, error: null } }));
    try {
      const data = await this.api.detail(this.projectId, this.taskId, id);
      if (data.id !== id) throw new Error('Unexpected comment detail');
      if (!this.disposed) this.details.update(details => ({ ...details, [id]: { data, loading: false, error: null } }));
    } catch (error) { if (!this.disposed) this.details.update(details => ({ ...details, [id]: { data: null, loading: false,
      error: apiErrorMessage(error, 'Не удалось загрузить исходный Diff комментария.') } })); }
  }
  private summary(item: TaskFileCommentDetailModel): TaskFileCommentModel { return { id: item.id, text: item.text, createdAt: item.createdAt, target: item.target }; }
  dispose(): void { this.disposed = true; this.revision++; this.details.set({}); }
}
