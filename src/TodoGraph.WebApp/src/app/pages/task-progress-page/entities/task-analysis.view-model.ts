import { computed, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { TaskAnalysisModel, TaskAnalysisStatus, TaskAnalysisNoteModel } from '../../../shared/models/task-analysis.models';
import { TodoGraphApiServiceInterface } from '../../../shared/services/todo-graph-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { emptyTaskAnalysisPanel } from './task-analysis.model';

const statuses: Record<TaskAnalysisStatus, string> = {
  Queued: 'В очереди', Capturing: 'Собираем материалы', ChatQueued: 'Материалы готовы · ожидает агента',
  CreatingChat: 'Создаём чат анализатора', Analyzing: 'Анализируем историю задачи',
  Pausing: 'Останавливаем вызовы анализатора…', Paused: 'Анализ на паузе · выводы сохранены',
  Completed: 'Разбор доступных материалов завершён', Partial: 'Частичный разбор', Failed: 'Не удалось завершить анализ',
};
const statusLabel = (item: TaskAnalysisModel): string => item.mode === 'HistoryNavigation' && item.status === 'Completed' ? 'Адресный отчёт готов' :
  item.mode === 'HistoryNavigation' && item.status === 'Partial' ? 'Адресный отчёт готов · есть ограничения' :
  item.mode === 'HistoryNavigation' && item.status === 'Analyzing' ? 'Исследуем историю по ссылкам' : statuses[item.status] ?? item.status;
const dateLabel = (value: string | null): string | null => value ? new Date(value).toLocaleString('ru-RU') : null;
const tone = (status: TaskAnalysisStatus): string => status === 'Failed' ? 'failed' : status === 'Partial' ? 'partial' : status === 'Completed' ? 'completed' : 'running';
const sourceLabel = (source: TaskAnalysisModel['source']): string => source === 'Automatic' ? 'Автоматически после задачи' : 'Ручной запуск';
const reviewLabels = { Pending: 'Не разобрано', Reviewed: 'Анализатор отметил как разобранное', Blocked: 'Разбор заблокирован' };
const phaseOrder: Record<TaskAnalysisStatus, number> = { Queued: 0, Capturing: 1, ChatQueued: 2, CreatingChat: 3,
  Analyzing: 4, Pausing: 4, Paused: 4, Completed: 5, Partial: 5, Failed: 5 };
const gapLabels: Record<string, string> = { missing: 'Нет источника', unavailable: 'Недоступен', changed: 'Изменился',
  'not-collected': 'Вне собранного набора', 'archived-evidence': 'Исторический снимок', truncated: 'Неполный источник',
  'historical-log-unavailable': 'Исторический журнал недоступен', available: 'Доступен', timeout: 'Истекло ожидание', failed: 'Ошибка сбора' };
export type AnalysisContent = 'notes' | 'report' | 'materials';
const numberLabel = (value: number): string => new Intl.NumberFormat('ru-RU').format(value);
const durationLabel = (seconds: number): string => seconds < 3600 ? `${Math.max(1, Math.ceil(seconds / 60))} мин` :
  seconds < 86400 ? `${Math.ceil(seconds / 3600)} ч` : `${Math.ceil(seconds / 86400)} дн`;
function recordedDurationLabel(seconds: number | null): string {
  if (seconds === null) return 'Неизвестно';
  const hours = Math.floor(seconds / 3600), minutes = Math.floor(seconds % 3600 / 60);
  const remainder = new Intl.NumberFormat('ru-RU', { maximumFractionDigits: 3 }).format(seconds % 60);
  return `${hours ? `${hours} ч ` : ''}${hours || minutes ? `${minutes} мин ` : ''}${remainder} с`;
}
const plainPreview = (value: string): string => value.replace(/<[^>]*>/g, '').replace(/!?(\[([^\]]*)\])\([^)]*\)/g, '$2')
  .replace(/^[\s#>*-]+/gm, '').replace(/[`*]/g, '').replace(/\s+/g, ' ').trim();
function groupGaps(gaps: { status: string; reason: string; source: string }[]) {
  const groups = new Map<string, { label: string; reason: string; sources: string[] }>();
  for (const gap of gaps) {
    const key = JSON.stringify([gap.status, gap.reason]);
    if (!groups.has(key)) groups.set(key, { label: gapLabels[gap.status] ?? gap.status, reason: gap.reason, sources: [] });
    groups.get(key)!.sources.push(gap.source);
  }
  return [...groups.values()];
}

export class TaskAnalysisViewModel {
  private readonly model = signal(emptyTaskAnalysisPanel());
  readonly open = signal(false);
  readonly hasRun = signal(false);
  readonly sending = signal(false);
  readonly loading = signal(false);
  readonly loadingMore = signal(false);
  readonly detailLoading = signal(false);
  readonly error = signal<string | null>(null);
  readonly historyError = signal<string | null>(null);
  readonly detailError = signal<string | null>(null);
  readonly selectedId = signal<number | null>(null);
  readonly commentDraft = signal('');
  readonly composing = signal(false);
  readonly images = signal<readonly File[]>([]);
  readonly notes = signal<TaskAnalysisNoteModel[]>([]);
  readonly notesLoading = signal(false);
  readonly notesError = signal<string | null>(null);
  readonly notesCursor = signal<number | null>(null);
  readonly content = signal<AnalysisContent>('notes');
  readonly expandedNoteId = signal<number | null>(null);
  readonly archiveExpanded = signal(false);
  readonly historyExpanded = signal(false);
  readonly timeline = signal<import('../../../shared/models/task-analysis.models').TaskAnalysisHistoryResource['data']['transitions']>([]);
  readonly timelineLoading = signal(false);
  readonly timelineError = signal<string | null>(null);
  readonly timelineNextPage = signal<number | null>(0);
  readonly sourceLimit = signal(6);
  readonly increaseSourceLimit = (value: number): number => value + 20;
  readonly timelineCards = computed(() => this.timeline().map(e => ({ ...e, startedLabel: dateLabel(e.startedAt),
    wallLabel: recordedDurationLabel(e.wallSeconds),
    processingLabel: recordedDurationLabel(e.processingSeconds),
    waitingLabel: recordedDurationLabel(e.waitingSeconds),
    fromLabel: e.fromExecutionId ? this.timeline().find(p => p.executionId === e.fromExecutionId)?.title ?? 'Предыдущее исполнение этого процесса' : 'Начало процесса' })));
  readonly noteCards = computed(() => [...this.notes()].sort((a, b) => (b.completionSequence ?? b.id) - (a.completionSequence ?? a.id)).map(note => {
    const lines = note.conclusion.trim().split('\n').filter(line => line.trim());
    const title = plainPreview(lines[0] ?? '') || `Заключение #${note.id}`;
    return { ...note, title: title.length > 120 ? title.slice(0, 120) + '…' : title,
      preview: plainPreview(lines.slice(1).join(' ')).slice(0, 220),
      kindLabel: note.kind === 'Historical' ? 'Из прошлого анализа' : note.kind === 'Synthesis' ? 'Обобщение' : 'Новый вывод' };
  }));
  readonly noteSummary = computed(() => {
    const total = this.selected()?.progress?.savedConclusions ?? 0;
    if (this.notesLoading() || this.notes().length < total) return `Загружено ${this.notes().length} из ${total} заключений`;
    const historical = this.notes().filter(note => note.kind === 'Historical').length;
    const synthesis = this.notes().filter(note => note.kind === 'Synthesis').length;
    return `Новых выводов: ${this.notes().length - historical - synthesis} · Из прошлого анализа: ${historical}` +
      (synthesis ? ` · Обобщений: ${synthesis}` : '');
  });
  private readonly pendingControl = signal<{ id: number; action: 'pause' | 'resume' | 'enable-parallel'; requestId: string; revision: number } | null>(null);
  readonly controlPending = computed(() => this.pendingControl()?.action ?? null);
  readonly commentLimit = 4000;
  private readonly limits = signal<{ passes: number; minutes: number } | null>(null);
  readonly budgetLabel = computed(() => this.limits() ? `Адресное исследование: до ${this.limits()!.passes} обращений к модели или ${this.limits()!.minutes} минут за цикл. Затем — пауза с сохранением хода исследования.` : null);
  private pendingComment: string | null = null;
  private readonly pendingRequestId = signal<string | null>(null);
  private readonly pendingContinuation = signal<{ sourceId: number; requestId: string } | null>(null);
  readonly continuationPending = computed(() => this.pendingContinuation() !== null);
  readonly continuationLabel = computed(() => this.sending() && this.continuationPending() ? 'Сохраняем продолжение…' :
    this.continuationPending() ? 'Повторить продолжение анализа' : this.selected()?.canOptimize ? 'Продолжить новым алгоритмом' : 'Продолжить анализ');
  readonly canContinue = computed(() => {
    const pending = this.pendingContinuation();
    if (!this.selected()?.isNavigation) return false;
    return this.selected()?.canContinue === true || this.selected()?.canOptimize === true || (pending !== null && pending.sourceId === this.selected()?.id);
  });
  readonly continuationDisabled = computed(() => this.sending() || this.pendingRequestId() !== null || (this.active() !== null && !this.continuationPending()));
  readonly commentLocked = computed(() => this.sending() || this.pendingRequestId() !== null || this.continuationPending() || this.controlPending() !== null || this.active() !== null);
  readonly showComment = computed(() => this.hasRun() && (this.composing() || this.pendingRequestId() !== null || this.commentDraft().length > 0 || this.images().length > 0));
  readonly items = computed(() => this.model().items.map(item => ({ id: item.id, statusLabel: statusLabel(item),
    modeLabel: item.mode === 'HistoryNavigation' ? 'Адресный разбор' : 'Архив прежнего анализа',
    tone: tone(item.status), sourceLabel: sourceLabel(item.source), createdLabel: dateLabel(item.createdAt), selected: item.id === this.selectedId(),
    continuationLabel: item.continuationOfId ? `Продолжение анализа #${item.continuationOfId}` : null })));
  readonly hasMore = computed(() => this.model().cursor !== null);
  readonly active = computed(() => this.model().items.find(item => item.activeTaskId !== null) ?? null);
  readonly activeLabel = computed(() => this.active() ? statuses[this.active()!.status] : null);
  readonly startLabel = computed(() => this.sending() && this.pendingRequestId() ? 'Сохраняем запрос…' : this.pendingRequestId() ? 'Повторить запрос анализа' :
    this.active() ? 'Открыть текущий анализ' : this.showComment() ? 'Запустить анализ' : 'Новый анализ');
  readonly selected = computed(() => {
    const detail = this.model().detail;
    if (!detail || detail.analysis.id !== this.selectedId()) return null;
    const progress = detail.progress;
    const estimate = progress?.estimate;
    const measured = progress != null && progress.unmeasuredFiles === 0;
    const etaLow = estimate?.remainingLowSeconds != null ? durationLabel(estimate.remainingLowSeconds) : null;
    const etaHigh = estimate?.remainingHighSeconds != null ? durationLabel(estimate.remainingHighSeconds) : null;
    const eta = estimate?.state === 'Completed' ? 'Обработка завершена' : estimate?.remainingLowSeconds != null && estimate.remainingHighSeconds != null ?
      etaLow === etaHigh ? `Примерно ${etaLow}` : `Примерно ${etaLow} – ${etaHigh}` : 'Пока недостаточно измерений скорости';
    return { id: detail.analysis.id, statusLabel: statusLabel(detail.analysis),
      cumulative: detail.analysis.cumulative === true, progress: detail.progress ?? null, revision: detail.analysis.revision ?? 0,
      navigation: detail.navigation ?? null, isNavigation: detail.analysis.mode === 'HistoryNavigation',
      sourceLinks: [...(detail.navigation?.openedLinks ?? [])].reverse().slice(0, this.sourceLimit()).map(url => ({ url,
        label: url.includes('/history/') ? 'История переходов' : url.includes('/executions/') ? 'Материалы исполнения' : url.includes('/sessions/') ? 'Связанные сессии' :
          url.includes('/messages/') ? 'Сообщения сессии' : url.includes('/artifacts/') ? 'Документы исполнения' : url.includes('/logs/') ? 'Журнал исполнения' : url.includes('/definitions/') ? 'Инструкции этапа' : 'Страница источника' })),
      moreSources: (detail.navigation?.openedLinks.length ?? 0) > this.sourceLimit(),
      pauseReason: detail.analysis.pauseReason ?? null,
      reportReady: ['Completed', 'Partial'].includes(detail.analysis.status) && detail.report !== null,
      processedLabel: numberLabel(detail.progress?.processedCharacters ?? 0),
      optimized: (detail.analysis.projectionVersion ?? 1) >= 2,
      sharedBlocks: (detail.analysis.projectionVersion ?? 1) >= 3,
      parallel: detail.analysis.executionVersion === 2,
      canEnableParallel: detail.canEnableParallel === true,
      slotLabel: detail.analysis.executionVersion === 2 ? `Активных вызовов: ${progress?.activeCalls ?? 0} из ${progress?.concurrencyLimit ?? 4} · Лимит цикла общий для всех слотов` : null,
      contiguousLabel: progress?.contiguousCharacters !== undefined && progress.contiguousCharacters < progress.processedCharacters ?
        `Из них непрерывно с начала файлов: ${numberLabel(progress.contiguousCharacters)}. Остальные завершённые диапазоны сохранены и не будут перечитаны.` : null,
      optimizationHint: ((detail.analysis.images?.length ?? 0) > 0 ?
        'Новый связанный разбор на прежнем снимке использует компактный формат для запроса с изображениями. ' :
        'Новый связанный разбор на прежнем снимке: общие блоки между файлами, пакеты до 96 тыс. символов. ') +
        'Старые выводы сохранятся как исторические, покрытие начнётся заново. Нажатие запустит новый цикл.',
      normalizedLabel: measured ? numberLabel(progress.knownCharacters) : null,
      originalLabel: progress?.originalCharacters != null ? numberLabel(progress.originalCharacters) : null,
      remainingLabel: estimate && (measured || (progress?.knownCharacters ?? 0) > 0) ? numberLabel(estimate.remainingCharacters) : null,
      percentLabel: measured && progress.knownCharacters > 0 ? new Intl.NumberFormat('ru-RU', { maximumFractionDigits: 1 }).format(100 * progress.processedCharacters / progress.knownCharacters) : null,
      etaLabel: eta,
      etaScopeLabel: estimate?.includesUnmeasuredSources ? 'Предварительно: рассчитано только по измеренным материалам, объём остальных ещё уточняется.' :
        'Оценка чтения и обобщения всех выводов. Время ручных пауз не включено.',
      etaTimingLabel: estimate?.state === 'ParallelTimingUnmeasured' ? 'Для параллельного режима оценка длительности ещё не подтверждена; последовательную оценку нельзя просто делить на четыре.' : estimate?.state === 'WarmingUp' ? 'Нужны хотя бы 3 завершённых пакета с измеренным временем; восстановленные ответы не считаются новой скоростью.' :
        estimate?.synthesisIsEstimated ? 'Обобщение ещё не измерено; его время ориентировочное.' : 'Оценка обновляется по последним завершённым пакетам.',
      cycleLabel: ['Completed', 'Partial', 'Failed'].includes(detail.analysis.status) ? null : detail.analysis.status === 'Paused' ? 'На паузе; отсчёт цикла остановлен' : estimate?.cycleRemainingSeconds != null ?
        (estimate.estimatedCycleSeconds != null ? `До конца текущего цикла: примерно ${durationLabel(estimate.estimatedCycleSeconds)}. ` : '') +
           `Лимит времени: ещё ${durationLabel(estimate.cycleRemainingSeconds)} · Осталось пакетов: ${estimate.cycleRemainingPackets}` : null,
      currentFileLabel: progress?.phase === 'OutputRepair' ? 'Материал исходного пакета (не перечитывается)' : 'Материал пакета · чтение частями',
      currentFile: (progress?.projectionVersion ?? 1) >= 2 ? detail.files.find(file => file.fileId === progress?.currentFileId) ?? null :
        detail.files.find(file => file.projectionCharacters != null && (file.analysisThrough ?? 0) < file.projectionCharacters) ?? null,
      phaseLabel: ['Completed', 'Partial'].includes(detail.analysis.status) ? 'Обработка доступных материалов завершена' :
        detail.progress?.phase === 'OutputRepair' ? 'Уплотнение сохранённого вывода · без перечитывания материалов' :
        detail.progress?.phase === 'Preparing' ? 'Подготовка уникальных структурных пакетов' :
          detail.progress?.phase === 'Synthesis' ? 'Этап: обобщение всех сохранённых выводов' : 'Этап: чтение материалов',
      canContinue: detail.canContinue === true, canOptimize: detail.canOptimize === true, continuationId: detail.continuationId ?? null, previousId: detail.analysis.continuationOfId ?? null,
      tone: tone(detail.analysis.status), sourceLabel: sourceLabel(detail.analysis.source),
      scopeLabel: detail.isInterim === true ? 'Промежуточный анализ' : detail.isInterim === false ? 'Итоговый анализ' : 'Срез ещё не сформирован',
      capturedLabel: dateLabel(detail.capturedAt), completedLabel: dateLabel(detail.analysis.completedAt),
      chatUrl: detail.analysis.chatUrl, error: detail.analysis.error, report: detail.report,
       comment: detail.analysis.comment,
       images: (detail.analysis.images ?? []).map(image => ({ ...image, url: `/api/projects/${this.projectId}/tasks/${this.taskId}/analyses/${detail.analysis.id}/images/${image.id}` })),
      reviewSummary: `Отмечено как разобранное: ${detail.files.filter(file => file.reviewStatus === 'Reviewed').length} из ${detail.files.length} файлов`,
      gaps: detail.gaps.map(gap => ({ ...gap, statusLabel: gapLabels[gap.status] ?? gap.status })),
      gapGroups: groupGaps(detail.gaps),
      files: detail.files.map(file => ({ ...file, reviewLabel: reviewLabels[file.reviewStatus] ?? file.reviewStatus })),
    };
  });
  private disposed = false;
  private reading = false;
  private revision = 0;
  private detailRevision = 0;
  private detailRequestId: number | null = null;
  private noteRevision = 0;
  private timelineRevision = 0;
  private readonly timer: number;

  constructor(private readonly api: TodoGraphApiServiceInterface, private readonly projectId: string, private readonly taskId: string) {
    this.timer = window.setInterval(() => void this.refresh(), 2000);
  }
  setHasRun(value: boolean): void {
    const first = value && !this.hasRun(); this.hasRun.set(value);
    if (first) void this.refresh();
  }
  toggle(): void {
    this.open.update(value => !value);
    if (this.open()) {
      if (this.selectedId() === null && this.model().items[0]) void this.select(this.model().items[0].id);
      else if (this.selectedId() !== null) void this.loadDetail(this.selectedId()!);
      void this.refresh();
    }
  }
  setContent(content: AnalysisContent): void { this.content.set(content); }
  async revealArchive(): Promise<void> { this.archiveExpanded.set(true); if (this.selected()?.cumulative) await this.loadNotes(); }
  async toggleTimeline(): Promise<void> { this.historyExpanded.update(v => !v); if (this.historyExpanded() && !this.timeline().length) await this.loadTimeline(); }
  async loadTimeline(): Promise<void> {
    const id = this.selectedId(), page = this.timelineNextPage();
    if (id === null || page === null || this.timelineLoading()) return;
    const revision = ++this.timelineRevision;
    this.timelineLoading.set(true); this.timelineError.set(null);
    try {
      const result = await this.api.getTaskAnalysisHistory(this.projectId, this.taskId, id, page);
      if (this.disposed || this.selectedId() !== id || revision !== this.timelineRevision) return;
      this.timeline.update(rows => [...rows, ...result.data.transitions]);
      this.timelineNextPage.set(result.data.nextUrl ? result.data.page + 1 : null);
    } catch (error) { if (this.selectedId() === id && revision === this.timelineRevision) this.timelineError.set(apiErrorMessage(error, 'Не удалось открыть историю переходов.')); }
    finally { if (revision === this.timelineRevision) this.timelineLoading.set(false); }
  }
  toggleNote(id: number): void { this.expandedNoteId.update(current => current === id ? null : id); }
  editComment(value: string): void {
    if (!this.commentLocked()) { this.commentDraft.set(value); this.error.set(null); }
  }
  setImages(files: readonly File[]): void {
    if (!this.commentLocked()) { this.images.set(files); this.error.set(null); }
  }
  async start(): Promise<void> {
    if (this.disposed || !this.hasRun() || this.sending() || this.continuationPending() || this.controlPending()) return;
    this.open.set(true); this.error.set(null);
    if (!this.pendingRequestId() && this.active()) { await this.select(this.active()!.id); return; }
    if (!this.showComment()) { this.composing.set(true); return; }
    if (this.commentDraft().length > this.commentLimit) { this.error.set('Комментарий должен быть не длиннее 4000 символов.'); return; }
    if (!this.pendingRequestId()) {
      this.pendingRequestId.set(crypto.randomUUID());
      this.pendingComment = this.commentDraft().trim() ? this.commentDraft() : null;
    }
    this.revision++; this.sending.set(true);
    try {
      const saved = await this.api.requestTaskAnalysis(this.projectId, this.taskId, this.pendingRequestId()!, this.pendingComment, this.images());
      if (this.disposed) return;
      this.revision++; this.pendingRequestId.set(null); this.pendingComment = null; this.commentDraft.set(''); this.images.set([]); this.composing.set(false); this.merge([saved]);
      await this.select(saved.id);
    } catch (error) {
      if (error instanceof HttpErrorResponse && [400, 404, 409].includes(error.status)) this.pendingRequestId.set(null);
      if (!this.disposed) this.error.set(apiErrorMessage(error,
        'Не удалось подтвердить сохранение запроса. Повтор использует тот же идентификатор и не создаст второй анализ.'));
    } finally { if (!this.disposed) this.sending.set(false); }
  }
  async continueAnalysis(): Promise<void> {
    if (this.disposed || !this.canContinue() || this.continuationDisabled()) return;
    if (!this.pendingContinuation()) this.pendingContinuation.set({ sourceId: this.selected()!.id, requestId: crypto.randomUUID() });
    const pending = this.pendingContinuation()!;
    this.open.set(true); this.error.set(null); this.revision++; this.sending.set(true);
    try {
      const saved = await this.api.continueTaskAnalysis(this.projectId, this.taskId, pending.sourceId, pending.requestId);
      if (this.disposed) return;
      this.revision++; this.pendingContinuation.set(null); this.merge([saved]);
      await this.select(saved.id);
    } catch (error) {
      if (error instanceof HttpErrorResponse && [400, 404, 409].includes(error.status)) this.pendingContinuation.set(null);
      if (!this.disposed) this.error.set(apiErrorMessage(error,
        'Не удалось подтвердить сохранение продолжения. Повтор использует тот же запрос и не создаст второй проход.'));
    } finally { if (!this.disposed) this.sending.set(false); }
  }
  async control(action: 'pause' | 'resume' | 'enable-parallel'): Promise<void> {
    const selected = this.selected();
    if (!selected || !selected.isNavigation && !selected.cumulative || this.sending() || this.continuationPending() || this.pendingRequestId()) return;
    if (this.pendingControl() && (this.pendingControl()!.id !== selected.id || this.pendingControl()!.action !== action)) return;
    if (!this.pendingControl()) this.pendingControl.set({ id: selected.id, action, requestId: crypto.randomUUID(), revision: selected.revision });
    const pending = this.pendingControl()!; this.sending.set(true); this.error.set(null); this.revision++;
    try {
      const saved = await this.api.controlTaskAnalysis(this.projectId, this.taskId, pending.id, action, pending.requestId, pending.revision);
      if (this.disposed) return;
      this.revision++; this.pendingControl.set(null); this.merge([saved]);
      if (action === 'enable-parallel') { this.noteRevision++; this.notes.set([]); this.notesError.set(null); this.notesCursor.set(null); }
      await this.loadDetail(pending.id);
    } catch (error) {
      if (error instanceof HttpErrorResponse && [400, 404, 409].includes(error.status)) { this.pendingControl.set(null); await this.loadDetail(pending.id); }
      if (!this.disposed) this.error.set(apiErrorMessage(error, 'Не удалось подтвердить действие. Повтор использует тот же запрос и не выдаёт дополнительный лимит.'));
    } finally { if (!this.disposed) this.sending.set(false); }
  }
  async loadNotes(): Promise<void> {
    const id = this.selectedId();
    if (id === null || this.notesLoading() || this.disposed) return;
    const revision = this.noteRevision;
    this.notesLoading.set(true); this.notesError.set(null);
    try {
      const completionOrder = this.model().detail?.analysis.executionVersion === 2;
      let after: number | null = completionOrder ? Math.max(0, ...this.notes().map(n => n.completionSequence ?? 0)) : this.notes().at(-1)?.id ?? null;
      do {
        const page = await this.api.getTaskAnalysisNotes(this.projectId, this.taskId, id, after, completionOrder);
        if (this.disposed || this.selectedId() !== id || revision !== this.noteRevision) return;
        const rows = new Map(this.notes().map(note => [note.id, note]));
        for (const note of page.items) if (!rows.has(note.id)) rows.set(note.id, note);
        const cursor = completionOrder ? page.nextCompletionCursor ?? null : page.nextCursor;
        this.notes.set([...rows.values()].sort((a, b) => a.id - b.id)); this.notesCursor.set(cursor);
        if (cursor === null) break;
        if (cursor === after) throw new Error('Курсор заключений не продвинулся.');
        after = cursor;
      } while (!this.disposed);
    } catch (error) { if (!this.disposed && this.selectedId() === id && revision === this.noteRevision) this.notesError.set(apiErrorMessage(error, 'Не удалось загрузить сохранённые выводы.')); }
    finally {
      this.notesLoading.set(false);
      if (!this.disposed && this.archiveExpanded() && (this.selectedId() !== id || revision !== this.noteRevision) && this.selected()?.cumulative) void this.loadNotes();
    }
  }
  async select(id: number): Promise<void> {
    if (this.controlPending() && id !== this.pendingControl()!.id) return;
    if (this.continuationPending() && id !== this.pendingContinuation()!.sourceId) return;
    this.open.set(true);
    if (id !== this.selectedId()) { this.noteRevision++; this.selectedId.set(id); this.model.update(model => ({ ...model, detail: null })); this.notes.set([]); this.notesCursor.set(null); this.notesError.set(null); this.expandedNoteId.set(null);
      this.timelineRevision++; this.timelineLoading.set(false); this.timelineError.set(null);
      this.archiveExpanded.set(false); this.historyExpanded.set(false); this.timeline.set([]); this.timelineNextPage.set(0); this.sourceLimit.set(6); }
    await this.loadDetail(id);
  }
  async retryDetail(): Promise<void> { if (this.selectedId() !== null) await this.loadDetail(this.selectedId()!); }

  async refresh(): Promise<void> {
    if (this.disposed || !this.hasRun() || this.reading || this.loadingMore()) return;
    this.reading = true; this.loading.set(true);
    const revision = this.revision; const oldest = this.model().items.at(-1)?.id;
    try {
      let page = await this.api.getTaskAnalyses(this.projectId, this.taskId, null);
      if (!this.disposed) this.limits.set(page.limits ?? null);
      const items = [...page.items];
      while (oldest !== undefined && page.nextCursor !== null && page.items.length && page.items.at(-1)!.id > oldest) {
        page = await this.api.getTaskAnalyses(this.projectId, this.taskId, page.nextCursor); items.push(...page.items);
      }
      if (this.disposed || revision !== this.revision) return;
      this.merge(items); this.model.update(model => ({ ...model, cursor: page.nextCursor })); this.historyError.set(null);
      {
        const id = this.selectedId() ?? this.active()?.id ?? this.model().items[0]?.id;
        if (id !== undefined) {
          if (this.selectedId() === null) this.selectedId.set(id);
          const latest = this.model().items.find(item => item.id === id); const detail = this.model().detail;
          if (!detail || latest?.activeTaskId || detail.analysis.status === 'Partial' || latest?.status !== detail.analysis.status || latest?.completedAt !== detail.analysis.completedAt)
            await this.loadDetail(id);
        }
      }
    } catch (error) { if (!this.disposed && revision === this.revision) this.historyError.set(apiErrorMessage(error, 'История анализов временно недоступна. Последние данные сохранены.')); }
    finally { this.reading = false; if (!this.disposed) this.loading.set(false); }
  }
  async loadMore(): Promise<void> {
    const cursor = this.model().cursor;
    if (cursor === null || this.loadingMore() || this.disposed) return;
    this.revision++; this.loadingMore.set(true); const revision = this.revision;
    try {
      const page = await this.api.getTaskAnalyses(this.projectId, this.taskId, cursor);
      if (!this.disposed && revision === this.revision) { this.merge(page.items); this.model.update(model => ({ ...model, cursor: page.nextCursor })); this.historyError.set(null); }
    } catch (error) { if (!this.disposed) this.historyError.set(apiErrorMessage(error, 'Не удалось загрузить прежние анализы.')); }
    finally { if (!this.disposed) this.loadingMore.set(false); }
  }
  dispose(): void { this.disposed = true; this.detailRevision++; window.clearInterval(this.timer); }
  private merge(items: TaskAnalysisModel[]): void {
    this.model.update(model => {
      const rows = new Map(model.items.map(item => [item.id, item]));
      for (const item of items) {
        const previous = rows.get(item.id);
        // A slow head request must not rewind a phase already observed in the detail/POST response.
        if (!previous) { rows.set(item.id, item); continue; }
        const revisioned = item.cumulative || item.mode === 'HistoryNavigation';
        const newerRevision = revisioned && (item.revision ?? 0) > (previous.revision ?? 0);
        const sameRevision = !revisioned || (item.revision ?? 0) === (previous.revision ?? 0);
        if (newerRevision || sameRevision && phaseOrder[item.status] >= phaseOrder[previous.status]) rows.set(item.id, item);
      }
      return { ...model, items: [...rows.values()].sort((a, b) => b.id - a.id) };
    });
  }
  private async loadDetail(id: number): Promise<void> {
    if (this.disposed || this.detailRequestId === id) return;
    const revision = ++this.detailRevision; this.detailRequestId = id; this.detailLoading.set(true); this.detailError.set(null);
    try {
      const detail = await this.api.getTaskAnalysis(this.projectId, this.taskId, id);
      if (!this.disposed && revision === this.detailRevision && this.selectedId() === id) {
        const first = this.model().detail === null;
        this.merge([detail.analysis]); this.model.update(model => ({ ...model, detail }));
        if (first) this.content.set(detail.analysis.mode === 'HistoryNavigation' || !detail.analysis.cumulative ? 'report' : 'notes');
        if (this.archiveExpanded() && detail.analysis.cumulative && !this.notesError() && (detail.progress?.savedConclusions ?? 0) > this.notes().length) void this.loadNotes();
      }
    } catch (error) { if (!this.disposed && revision === this.detailRevision) this.detailError.set(apiErrorMessage(error, 'Не удалось загрузить отчёт. Выбранный анализ сохранён.')); }
    finally { if (revision === this.detailRevision) { this.detailRequestId = null; if (!this.disposed) this.detailLoading.set(false); } }
  }
}
