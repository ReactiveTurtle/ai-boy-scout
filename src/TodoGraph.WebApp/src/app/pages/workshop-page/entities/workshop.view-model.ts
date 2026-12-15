import { computed, signal } from '@angular/core';
import { availableAiModelPreference, readAiModelPreference, saveAiModelPreference } from '../../../../../../ui/ai-model-preferences';
import { WorkshopHttpError, WorkshopServiceInterface } from '../shared/workshop.service.interface';
import { WorkshopAccess, WorkshopAiModel, WorkshopChat, WorkshopChatView, WorkshopCheckReport, WorkshopDiff, WorkshopExecution, WorkshopIntent, WorkshopList, WorkshopModel, WorkshopPermission, WorkshopBuildWriteReport, WorkshopIntegrationView } from './workshop.model';
import { WorkshopAttentionServiceInterface } from '../../../shared/services/workshop-attention.service.interface';
import { WorkshopIntegrationCardView } from './workshop-integration-card.view-model';
import { WorkshopInspectionTarget, WorkshopInspectionView } from './workshop-inspection.view-model';
import { WorkshopProgressView } from './workshop-progress.view-model';
import { WorkshopImageDraftsService } from '../shared/workshop-image-drafts.service';
import { WorkshopImageDraftsServiceInterface } from '../shared/workshop-image-drafts.service.interface';
import { WorkshopTurn } from './workshop.model';

const active = (status: string | undefined) => ['Queued', 'CreatingChat', 'Running', 'Uncertain'].includes(status ?? '');
const states: Record<string, string> = { AccessRejected: 'Доступ отклонён пользователем', Queued: 'Ожидает запуска', CreatingChat: 'Подготавливаем агента', Running: 'В работе', Completed: 'Ответ готов', Blocked: 'Работа приостановлена', Cancelled: 'Остановлено', Interrupted: 'Прервано', Uncertain: 'Исход неизвестен', Unconfirmed: 'Отправка не подтверждена', Rejected: 'Не допущено' };
interface SetupReplyState { busy?: boolean; decision?: string; status?: string; error?: string; notice?: string; }
interface IntegrationState { data?: WorkshopIntegrationView; busy?: boolean; loading?: boolean; updatedAt?: number; error?: string; savedAction?: string; notice?: string; }
export class WorkshopViewModel {
  private readonly model = signal<WorkshopModel>({ models: [], projectId: '', selected: '', list: null, view: null,
    modelsLoading: true, modelsError: '', viewLoading: false, listUpdatedAt: null, viewUpdatedAt: null, accessUpdatedAt: null,
    loading: true, busy: false, stale: false, error: '', notice: '', pending: null, invalidIntent: false, delivery: 'idle', model: '', variant: '', draft: '', changes: null, changesLoading: false, changesError: '', access: null, accessLoading: false, accessBusy: false, accessError: '' });
  readonly state = computed(() => this.model());
  readonly last = computed(() => this.model().view?.turns.at(-1)?.execution);
  readonly active = computed(() => !!this.model().view?.sendingUnconfirmed || active(this.last()?.status));
  readonly blocked = computed(() => this.model().busy || this.model().loading || this.model().stale || !!this.model().pending || this.model().invalidIntent);
  readonly variants = computed(() => this.model().models.find(model => model.id === this.model().model)?.variants ?? []);
   readonly canSend = computed(() => !this.blocked() && !this.imageBusy() && !this.imageError() && !this.model().accessBusy && !this.active() && !this.model().viewLoading && !this.model().modelsLoading && !this.model().modelsError && !!this.model().selected && !!this.model().model && (!!this.model().draft.trim() || this.files().length > 0));
   readonly files = signal<readonly File[]>([]);
   readonly imageBusy = signal(false);
   readonly imageError = signal('');
   readonly attachmentsDisabled = computed(() => this.imageBusy() || this.model().busy || !!this.model().pending);
   private imageRevision = 0;
   private imageKey(projectKey = this.key(), selected = this.model().selected): string {
     const storageKey = 'todograph:workshop:image-tab';
     let tab = sessionStorage.getItem(storageKey);
     if (!tab) { tab = crypto.randomUUID(); sessionStorage.setItem(storageKey, tab); }
     return projectKey + ':images:' + tab + ':' + selected;
   }
   async loadImages(): Promise<void> {
     const revision = ++this.imageRevision;
     this.imageBusy.set(true); this.imageError.set(''); this.files.set([]);
     try {
       const pending = this.model().pending;
       const files = await this.imageDrafts.read(pending?.imageCount ? this.key() + ':request-images:' + pending.body.requestId : this.imageKey());
       if (pending?.imageCount && files.length !== pending.imageCount) throw new Error('Исходные вложения не найдены.');
       if (revision === this.imageRevision && !this.disposed) this.files.set(files);
      } catch (error) {
        if (revision === this.imageRevision && !this.disposed) {
          const reason = error instanceof Error ? `${error.name}: ${error.message}` : 'Браузер не сообщил причину сбоя.';
          this.imageError.set('Не удалось восстановить вложения. ' + reason + ' Локальные данные не очищались.');
        }
      }
     finally { if (revision === this.imageRevision) this.imageBusy.set(false); }
   }
   async images(files: readonly File[]): Promise<void> {
     if (this.attachmentsDisabled()) return;
     if (files.length > 20) { this.imageError.set('Выберите не больше 20 изображений. Ранее выбранные вложения сохранены.'); return; }
     const revision = ++this.imageRevision;
     this.imageBusy.set(true); this.imageError.set('');
     try {
       await this.imageDrafts.write(this.imageKey(), files);
       if (revision === this.imageRevision && !this.disposed) this.files.set(files);
     } catch { if (revision === this.imageRevision) this.imageError.set('Не удалось сохранить изображения в браузере. Вложения не изменены; освободите место и повторите.'); }
     finally { if (revision === this.imageRevision) this.imageBusy.set(false); }
   }
   turnImages(turn: WorkshopTurn): { id: string; fileName: string; url: string }[] {
     return (turn.input.images ?? []).map((image, index) => ({ id: turn.input.requestId + ':' + index, fileName: image.name,
       url: this.api('/' + this.model().selected + '/messages/' + turn.input.requestId + '/images/' + index) }));
   }
  readonly ownerErrors = computed(() => this.model().list?.owners.filter(owner => owner.error) ?? []);
  readonly chats = computed(() => this.model().list?.items ?? []);
  readonly outgoing = computed(() => {
    const state = this.model(), intent = state.pending;
    return intent?.kind === 'send' && intent.selected === state.selected && !state.view?.turns.some(turn => turn.input.requestId === intent.body.requestId)
      ? { text: String(intent.body['text'] ?? ''), requestId: intent.body.requestId } : null;
  });
   readonly uncertainDelivery = computed(() => this.model().delivery === 'unknown' || this.model().invalidIntent);
   readonly accessVisible = computed(() => ['Running', 'CreatingChat'].includes(this.last()?.status ?? '') && (!!this.model().access?.items.length || !!this.model().accessError));
   readonly currentStep = computed(() => {
     const state = this.model();
     const step = (label: string, detail = '', spinning = false, needsDecision = false) => ({ label, detail, spinning, needsDecision });
     if (state.pending?.kind === 'send' && (state.delivery === 'sending' || state.delivery === 'checking')) return step(state.delivery === 'checking' ? 'Проверяем отправку…' : 'Отправляем сообщение…', '', true);
     const last = this.last();
     if (last?.status === 'Queued') return last.error?.startsWith('Ожидаем подключения AInbox')
       ? step('Ожидает подключения к AInbox', last.error)
       : step('Ожидает запуска', last.error ?? '', true);
     if (this.accessVisible() && state.access?.items.some(item => item.state === 'pending')) return step('Нужно ваше решение', 'Агент ждёт ответ на запрос в переписке.', false, true);
     if (this.accessVisible() && state.access?.items.some(item => item.state === 'unknown')) return step('Нужно сверить ответ', 'Результат передачи решения пока не подтверждён.', false, true);
     const check = state.view?.turns.at(-1)?.checks?.at(-1);
     if (active(last?.status) && check) {
       if (check.status === 'Queued') return step('Проверка ждёт очереди', check.plugin, true);
       if (check.status === 'Running') return step('Проверяем снимок', check.plugin, true);
       if (check.status === 'Publishing') return step('Сохраняем запрос настройки', 'Содержание запроса уже видно в переписке.', true);
       if (check.status === 'Waiting') {
         const stage = this.setupStage(check);
         if (stage === 'sending') return step('Обрабатываем ваш ответ', 'Сверяем исходное обращение, не создавая новое.', true);
         if (stage === 'answered') return step('Ответ получен', 'Ожидаем подтверждённый итог исходной операции.', true);
         if (stage === 'closed') return step('Обращение закрыто', 'Ожидаем подтверждённый итог проверки; новое решение не требуется.', true);
         if (stage === 'reconcile') return step('Нужно сверить ответ', 'Автоматического повтора нет; сверка доступна в переписке.', false, true);
         return step('Нужно ваше решение', 'Запрос настройки — в переписке, отвечать во Входящих не обязательно.', false, true);
       }
     }
     if (last?.status === 'Running') return step('Работаем над поручением', '', true);
     if (last?.status === 'CreatingChat') return step('Подготавливаем агента', '', true);
     return step(this.label(last?.status));
   });
   readonly activity = computed(() => this.active() || this.model().pending?.kind === 'send' ? this.currentStep().label : '');
   readonly activitySpinning = computed(() => this.currentStep().spinning);
   executionError(execution: WorkshopExecution | null): string {
     if (execution?.id === this.last()?.id && execution?.status === 'Queued' && execution.error?.startsWith('Ожидает допуска к работе:')) return '';
     return execution?.error ?? '';
   }
   readonly progress = computed<WorkshopProgressView>(() => ({ ...this.currentStep(), icon: this.currentStep().needsDecision ? 'help' : this.statusIcon(this.last()?.status),
     canStop: !!this.last()?.id && this.active(), canReconcile: this.last()?.status === 'Uncertain', disabled: this.model().busy || !!this.model().pending, reconcileDisabled: this.blocked() }));
   private readonly inspectionTarget = signal<WorkshopInspectionTarget | null>(null);
   private readonly inspectionFile = signal('');
   readonly inspection = computed<WorkshopInspectionView | null>(() => {
     const target = this.inspectionTarget(), state = this.model();
     if (!target || !state.view) return null;
     if (target.kind === 'changes') {
       const files = (state.changes?.repositories ?? []).flatMap((repository, index) => [repository.staged, repository.unstaged].flatMap((group, area) => group.state === 'Ready' ? group.files.map(file => ({
         key: `${index}:${area}:${file.path}`, path: file.path, group: `${repository.name} · ${area === 0 ? 'Подготовлено к коммиту' : 'Рабочая копия'}`, patch: file.patch || file.message || 'Содержимое недоступно.' })) : []));
       return { key: 'changes', kind: 'changes', title: 'Изменения', loading: state.changesLoading, error: state.changesError,
         attribution: state.changes?.attribution ?? '', warnings: (state.changes?.repositories ?? []).flatMap(repository => [repository.staged, repository.unstaged].filter(group => group.state !== 'Ready').map(group => `${repository.name}: ${group.message || group.warning || 'Diff недоступен.'}`)),
         files, selected: files.find(file => file.key === this.inspectionFile()) ?? files[0] ?? null, loaded: state.changes !== null };
     }
     if (target.kind === 'evidence') {
       const turn = state.view.turns.find(turn => turn.input.requestId === target.id);
       return turn?.execution?.result ? { key: 'evidence:' + target.id, kind: 'text', title: 'Полный отчёт', text: turn.execution.result.evidence, markdown: true } : null;
     }
     const report = state.view.turns.flatMap(turn => turn.checks ?? []).find(check => check.requestId === target.id);
     if (!report) return null;
     return target.kind === 'history' ? { key: 'history:' + target.id, kind: 'text', title: 'История запроса · ' + report.plugin, text: report.setupMessage ?? '', markdown: false }
       : { key: 'check:' + target.id, kind: 'check', title: report.plugin, report };
   });
   openCheck(check: WorkshopCheckReport): void { this.inspectionTarget.set({ kind: 'check', id: check.requestId }); }
   openHistory(check: WorkshopCheckReport): void { this.inspectionTarget.set({ kind: 'history', id: check.requestId }); }
   openEvidence(id: string): void { this.inspectionTarget.set({ kind: 'evidence', id }); }
   closeInspection(): void { this.inspectionTarget.set(null); this.inspectionFile.set(''); }
   selectInspectionFile(key: string): void { this.inspectionFile.set(key); }
   checkVisible(check: WorkshopCheckReport): boolean { return !['Queued', 'Running'].includes(check.status); }
   currentSetup(check: WorkshopCheckReport): boolean { return !!check.setupMessage && (check.status === 'Publishing' || check.status === 'Waiting' && !['answered', 'closed'].includes(this.setupStage(check))); }
   private setupStage(check: WorkshopCheckReport): 'sending' | 'answered' | 'closed' | 'reconcile' | 'waiting' {
     const reply = this.setupReply(check.requestId);
     if (reply.busy) return 'sending';
     if (reply.error || reply.decision) return 'reconcile';
     if (['cancelled', 'applied', 'rejected'].includes(reply.status ?? '')) return 'closed';
     return reply.status && reply.status !== 'pending' ? 'answered' : 'waiting';
   }
   checkBadge(check: WorkshopCheckReport): { label: string; icon: string; tone: string } {
     const stage = check.status === 'Waiting' ? this.setupStage(check) : null;
     const status = stage === 'sending' || stage === 'answered' || stage === 'closed' ? 'Running' : stage === 'reconcile' ? 'Unknown' : check.status;
     return { label: stage ? ({ sending: 'Обрабатываем ваш ответ', answered: 'Ответ получен — ожидаем итог', closed: 'Обращение закрыто — ожидаем итог', reconcile: 'Нужно сверить ответ', waiting: 'Нужно ваше действие' })[stage] : this.checkLabel(check.status), icon: this.statusIcon(status), tone: this.statusTone(status) };
   }
   checkSummary(check: WorkshopCheckReport): string {
     if (check.status === 'Waiting') {
       const stage = this.setupStage(check);
       if (stage === 'answered' || stage === 'closed') return 'Исходное обращение обработано. Повторно отвечать не нужно; подтверждённый итог операции появится здесь.';
       if (stage === 'reconcile') return 'Сохранён исходный ответ. Его передача требует сверки; новое обращение не создаётся.';
       if (stage === 'sending') return 'Передаём или сверяем исходный ответ; повторная отправка временно недоступна.';
     }
     if (check.status === 'Passed') return 'Сборка и заявленные проверки пройдены. Это не установка и не полная проверка пользовательского сценария.';
     if (check.status === 'Failed') return check.diagnostics.split(/\r?\n/).find(line => /error CS\d+|\[ERROR\]/.test(line))?.trim() || check.message;
     return check.message;
   }
  private revision = 0; private viewRevision = 0; private diffRevision = 0; private accessRevision = 0; private disposed = false;
  private readonly timer = setInterval(() => { if ((this.active() || this.model().view?.turns.some(turn => turn.integrations?.some(item => !['Completed', 'Rejected', 'Deferred', 'Cancelled', 'RepairRejected', 'RepairDeferred', 'RepairCancelled'].includes(item.status))) || this.model().list?.items.some(chat => active(chat.status ?? undefined))) && !this.blocked()) void this.load(true); }, 3000);
  readonly attentionItems = computed(() => this.attention.items());
  readonly attentionError = computed(() => this.attention.error());
  readonly attentionLoading = computed(() => this.attention.loading() && !this.attention.confirmed());
  readonly attentionRefreshing = computed(() => this.attention.loading());
  readonly attentionUpdatedAt = computed(() => this.attention.lastUpdatedAt());
  updatedTime(value: number | null): string { return value === null ? '' : new Date(value).toLocaleTimeString('ru-RU'); }
  updatedIso(value: number | null): string | null { return value === null ? null : new Date(value).toISOString(); }
  private readonly setupReplies = signal<Record<string, SetupReplyState>>({});
  setupReply(id: string): SetupReplyState { return this.setupReplies()[id] ?? {}; }
  private setSetup(id: string, value: SetupReplyState): void { this.setupReplies.update(items => ({ ...items, [id]: { ...items[id], ...value } })); }
  private setupKey(id: string): string { return this.key() + ':setup:' + this.model().selected + ':' + id; }
  async closeStaleSetup(check: WorkshopCheckReport, assignmentId: number): Promise<void> {
    if (!check.canCloseSetup || this.setupReply(check.requestId).busy) return;
    const path = this.api('/' + this.model().selected + '/setup/' + check.requestId);
    this.setSetup(check.requestId, { busy: true, error: '', notice: '' });
    try {
      await this.service.request(path, { assignmentId, decision: 'close-stale' });
      this.setSetup(check.requestId, { notice: 'Закрытие исходного обращения подтверждено. Исполнитель не перезапускался.' });
      await this.load(true);
    } catch (error) { this.setSetup(check.requestId, { error: this.error(error) + ' Закрытие не подтверждено. Повторите сверку той же кнопкой: новый запрос не создаётся.' }); }
    finally { this.setSetup(check.requestId, { busy: false }); void this.attention.refresh(); }
  }
  async replySetup(check: WorkshopCheckReport, decision: string): Promise<void> {
    const state = this.setupReply(check.requestId), assignment = this.last();
    if (state.busy || !assignment || check.status !== 'Waiting' || state.decision && state.decision !== decision) return;
    const key = this.setupKey(check.requestId), path = this.api('/' + this.model().selected + '/setup/' + check.requestId);
    try { sessionStorage.setItem(key, decision); }
    catch { this.setSetup(check.requestId, { error: 'Не удалось сохранить исходный ответ. Отправка не выполнена.' }); return; }
    this.setSetup(check.requestId, { busy: true, decision, error: '', notice: '' });
    try {
      const response = await this.service.request<{ status: string; reply: string | null }>(path, { assignmentId: assignment.id, decision });
      sessionStorage.removeItem(key);
      this.setSetup(check.requestId, { status: response.status, decision: undefined, notice: 'Ответ сохранён в исходном обращении AInbox. Проверка повторно сверит условия.' });
    } catch (error) { this.setSetup(check.requestId, { error: this.error(error) + ' Исход ответа не подтверждён. Сверьте то же обращение перед повтором.' }); }
    finally { this.setSetup(check.requestId, { busy: false }); void this.attention.refresh(); }
  }
  async reconcileSetup(check: WorkshopCheckReport): Promise<void> {
    if (this.setupReply(check.requestId).busy) return;
    const key = this.setupKey(check.requestId), path = this.api('/' + this.model().selected + '/setup/' + check.requestId);
    this.setSetup(check.requestId, { busy: true, error: '' });
    try {
      const response = await this.service.request<{ status: string; reply: string | null }>(path);
      if (response.status !== 'pending') sessionStorage.removeItem(key);
      this.setSetup(check.requestId, { status: response.status, decision: response.status === 'pending' ? this.setupReply(check.requestId).decision : undefined, notice: response.status === 'pending' ? 'Исходное обращение ожидает ответа. Можно повторить только сохранённый ответ.' : 'В AInbox уже сохранён ответ или запрос закрыт: ' + (response.reply ?? response.status) });
    } catch (error) { this.setSetup(check.requestId, { error: this.error(error) + ' Согласие не подтверждено; восстановите подключение и повторите сверку.' }); }
    finally { this.setSetup(check.requestId, { busy: false }); void this.attention.refresh(); }
  }
  private readonly ready: Promise<void>;
  private readonly integrations = signal<Record<string, IntegrationState>>({});
  private readonly integrationRevisions = new Map<string, number>();
  private integrationPath(id: string): string { return this.api('/' + this.model().selected + '/integrations/' + id); }
  integration(id: string): IntegrationState { return this.integrations()[this.integrationPath(id)] ?? {}; }
  integrationReport(report: WorkshopBuildWriteReport): WorkshopBuildWriteReport { return this.integration(report.requestId).data?.report ?? report; }
  integrationCard(initial: WorkshopBuildWriteReport): WorkshopIntegrationCardView {
    const local = this.integration(initial.requestId), plan = local.data?.report ?? initial;
    const initialLoading = !!local.loading && !local.updatedAt, busy = !!local.busy;
    return {
      plan, intent: this.integrationIntent(plan), label: this.integrationLabel(plan.status), tone: this.statusTone(plan.status), icon: this.statusIcon(plan.status),
      initialLoading, busy, updatedAt: local.updatedAt, updatedIso: this.updatedIso(local.updatedAt ?? null), updatedTime: this.updatedTime(local.updatedAt ?? null),
      error: local.error, notice: local.notice, requestNotice: local.data?.notice, reply: local.data?.reply, refreshDisabled: busy || initialLoading,
      actions: (local.data?.actions ?? []).map(id => ({ id, label: this.integrationAction(id, !!plan.repairMessage), primary: ['agree', 'apply', 'repair'].includes(id),
        disabled: busy || initialLoading || !!local.error || (!!local.savedAction && local.savedAction !== id && id !== 'reconcile') })),
    };
  }
  integrationIntent(report: WorkshopBuildWriteReport): { before: string; files: string[]; after: string } {
    const text = report.repairMessage || report.requestMessage;
    const lines = text.split('\n'), files = report.files;
    const start = files.length ? lines.findIndex(line => line === '• ' + files[0]) : -1;
    // Only decorate the exact, contiguous file list supplied by this plan.
    // Unknown/older request formats remain verbatim, never rewritten or omitted.
    if (start < 0 || files.some((file, index) => lines[start + index] !== '• ' + file)) return { before: text, files: [], after: '' };
    return { before: lines.slice(0, start).join('\n'), files, after: lines.slice(start + files.length).join('\n') };
  }
  integrationLabel(status: string): string { return ({ Completed: 'Проект включён в сборку', Publishing: 'Сохраняем запрос', Waiting: 'Нужно ваше решение', Ready: 'План готов к явному применению', RepairRequired: 'Требуется восстановление', RepairPublishing: 'Сохраняем запрос восстановления', Queued: 'Ожидаем очередь сборок', RepairQueued: 'Ожидаем очередь восстановления', Unknown: 'Исход требует сверки', Conflict: 'Конфликт с изменёнными файлами', Blocked: 'Подключите AInbox', Interrupted: 'Остановлено — план сохранён', Rejected: 'Интеграция отклонена', Deferred: 'Интеграция отложена', Cancelled: 'Интеграция отменена', RepairRejected: 'Восстановление отклонено', RepairDeferred: 'Восстановление отложено', RepairCancelled: 'Восстановление отменено' } as Record<string, string>)[status] ?? status; }
  integrationAction(action: string, repair = false): string { return ({ agree: repair ? 'Разрешить восстановление' : 'Включить в сборку', reject: 'Отказаться', defer: 'Отложить', cancel: 'Отменить', reconcile: 'Сверить файлы плана', publish: 'Восстановить исходный запрос', 'prepare-repair': 'Запросить восстановление', apply: 'Применить согласованный план', repair: 'Завершить восстановление' } as Record<string, string>)[action] ?? action; }
  private setIntegration(path: string, value: Partial<IntegrationState>): void { this.integrations.update(items => ({ ...items, [path]: { ...items[path], ...value } })); }
  private integrationResponse(value: WorkshopIntegrationView, id: string): WorkshopIntegrationView {
    if (!value || value.report?.requestId !== id || typeof value.report.message !== 'string' || !Array.isArray(value.report.files) || !Array.isArray(value.actions) || value.actions.some(item => !['agree', 'reject', 'defer', 'cancel', 'reconcile', 'publish', 'prepare-repair', 'apply', 'repair'].includes(item))) throw new Error('Сервер вернул некорректный статус интеграции. Проверьте совместимость UI/API и восстановите подключение.');
    return value;
  }
  async readIntegration(report: WorkshopBuildWriteReport): Promise<void> {
    const path = this.integrationPath(report.requestId), state = this.integrations()[path] ?? {};
    if (state.loading || state.busy) return;
    const revision = (this.integrationRevisions.get(path) ?? 0) + 1; this.integrationRevisions.set(path, revision);
    const current = () => !this.disposed && this.integrationRevisions.get(path) === revision;
    this.setIntegration(path, { loading: true });
    try {
      const data = this.integrationResponse(await this.service.request<WorkshopIntegrationView>(path), report.requestId);
      if (!current()) return;
      let savedAction = state.savedAction;
      try { savedAction ??= sessionStorage.getItem(path + ':decision') ?? undefined; } catch { throw new Error('Не удалось прочитать сохранённое решение; сверьте исходное обращение без повторной отправки.'); }
      const decisionKnown = savedAction && ['agree', 'reject', 'defer', 'cancel'].includes(savedAction) && !!data.requestStatus && data.requestStatus !== 'pending';
      const publicationKnown = savedAction === 'publish' && !!data.report.inboxRequestId || savedAction === 'prepare-repair' && !!data.report.repairRequestId;
      if (savedAction && (decisionKnown || publicationKnown || data.report.status === 'Completed' || ['Rejected', 'Deferred', 'Cancelled', 'RepairRejected', 'RepairDeferred', 'RepairCancelled'].includes(data.report.status))) { sessionStorage.removeItem(path + ':decision'); savedAction = undefined; }
      if (current()) this.setIntegration(path, { data, loading: false, updatedAt: Date.now(), error: '', savedAction, notice: savedAction ? 'Сохранено исходное действие. Автоматического повтора нет; сверьте результат и повторяйте только его в подтверждённых границах.' : '' });
    } catch (error) { if (current()) this.setIntegration(path, { loading: false, error: this.error(error) + ' Последний подтверждённый результат сохранён; ответы заблокированы до успешной сверки.' }); }
  }
  async actIntegration(report: WorkshopBuildWriteReport, assignmentId: number, action: string): Promise<void> {
    const path = this.integrationPath(report.requestId), state = this.integrations()[path];
    if (!state || state.busy || state.error || !state.data?.actions.includes(action) || state.savedAction && state.savedAction !== action && action !== 'reconcile') return;
    if (action !== 'reconcile') {
      try { sessionStorage.setItem(path + ':decision', action); }
      catch { this.setIntegration(path, { error: 'Исходное решение не сохранено. Отправка не выполнена.' }); return; }
    }
    // Background reads are independent of commands. Ignore an older GET result
    // rather than periodically disabling ready actions and stealing keyboard focus.
    this.integrationRevisions.set(path, (this.integrationRevisions.get(path) ?? 0) + 1);
    this.setIntegration(path, { busy: true, loading: false, savedAction: action === 'reconcile' ? state.savedAction : action, error: '', notice: '' });
    try {
      const data = this.integrationResponse(await this.service.request<WorkshopIntegrationView>(path, { assignmentId, action }), report.requestId);
      sessionStorage.removeItem(path + ':decision');
      if (!this.disposed) this.setIntegration(path, { data, savedAction: undefined, error: '', notice: 'Ответ/действие подтверждены для исходного плана. Установка и запуск не выполнялись.' });
    } catch (error) { if (!this.disposed) this.setIntegration(path, { error: this.error(error) + ' Исход не подтверждён; сначала получите состояние того же обращения/плана.' }); }
    finally { if (!this.disposed) { this.setIntegration(path, { busy: false }); void this.attention.refresh(); } }
  }
   constructor(private readonly service: WorkshopServiceInterface, private readonly attention: WorkshopAttentionServiceInterface,
     private readonly imageDrafts: WorkshopImageDraftsServiceInterface = new WorkshopImageDraftsService()) { this.ready = this.initialize(); }
  attentionFor(chat: WorkshopChat): string { const item = this.attention.items().find(item => item.chatId === chat.id && item.projectId === chat.projectId); return item && item.requests > 0 ? item.reason : ''; }
  async openAttention(): Promise<void> {
    await this.ready; await this.attention.refresh();
    const item = this.attention.items().find(item => this.chats().some(chat => chat.id === item.chatId && chat.projectId === item.projectId));
    const chat = item && this.chats().find(chat => chat.id === item.chatId && chat.projectId === item.projectId);
    if (chat) await this.selectChat(chat);
  }
  refreshAttention(): Promise<void> { return this.attention.refresh(); }
  private set(value: Partial<WorkshopModel>): void { this.model.update(state => ({ ...state, ...value })); }
  label(status: string | null | undefined): string { return status ? states[status] ?? status : 'Начните разговор'; }
  checkLabel(status: string): string { return ({ Queued: 'В очереди проверок', Running: 'Проверяем снимок', Passed: 'Проверки снимка пройдены', Failed: 'Проверка снимка не пройдена', Publishing: 'Публикуем запрос настройки', Waiting: 'Нужно ваше действие', Blocked: 'Проверка недоступна', Cancelled: 'Проверка отменена', Deferred: 'Проверка отложена', Interrupted: 'Проверка остановлена', Unknown: 'Исход требует сверки' } as Record<string, string>)[status] ?? status; }
  statusIcon(status: string | null | undefined): string {
    return ({ Completed: 'check_circle', Passed: 'check_circle', Failed: 'error', Rejected: 'error', AccessRejected: 'block',
      Cancelled: 'pause_circle', Interrupted: 'pause_circle', Deferred: 'pause_circle', Blocked: 'warning', Waiting: 'help',
      Unknown: 'help', Uncertain: 'help', Unconfirmed: 'help', Queued: 'hourglass_empty', CreatingChat: 'hourglass_empty', Running: 'pending',
      Publishing: 'hourglass_empty', Ready: 'help', Conflict: 'warning', RepairRequired: 'warning', RepairPublishing: 'hourglass_empty', RepairQueued: 'hourglass_empty', RepairRejected: 'block', RepairDeferred: 'pause_circle', RepairCancelled: 'pause_circle' } as Record<string, string>)[status ?? ''] ?? 'chat_bubble_outline';
  }
  statusTone(status: string | null | undefined): string {
    if (status === 'Passed' || status === 'Completed') return 'success';
    if (status === 'Failed' || status === 'Rejected' || status === 'AccessRejected' || status === 'RepairRejected') return 'failure';
    if (['Waiting', 'Blocked', 'Unknown', 'Uncertain', 'Unconfirmed', 'Conflict', 'RepairRequired', 'Ready'].includes(status ?? '')) return 'attention';
    return 'neutral';
  }
  chatLabel(chat: WorkshopChat): string {
    const state = this.model();
    return chat.projectId === state.projectId && chat.id === state.selected && state.pending?.kind === 'send' && (state.delivery === 'sending' || state.delivery === 'checking')
      ? 'Отправляем сообщение' : this.label(chat.status);
  }
  private key(): string { return `todograph:plugin-workshop:v1:${this.model().projectId}`; }
  private api(suffix = ''): string { return `/api/workshop/projects/${this.model().projectId}/chats${suffix}`; }
  private error(error: unknown): string { return error instanceof TypeError ? 'Не удалось получить ответ сервера.' : error instanceof Error ? error.message : 'Операция не выполнена.'; }
  async initialize(): Promise<void> {
    void this.loadModels();
    await this.load();
    if (!this.model().list || this.disposed) return;
    try {
      const saved = sessionStorage.getItem('todograph:workshop:owner');
      const owners = this.model().list!.owners;
      const pending = [...owners.map(owner => owner.projectId).filter((id): id is string => !!id), 'todograph']
        .find(id => sessionStorage.getItem(`todograph:plugin-workshop:v1:${id}:pending`));
      const projectId = pending ?? (saved === 'todograph' || owners.some(owner => owner.projectId === saved) ? saved : '');
      if (projectId) await this.chooseProject(projectId);
    } catch { this.set({ error: 'Не удалось восстановить выбранный чат. История сохранена.' }); }
  }
  async loadModels(): Promise<void> {
    this.set({ modelsLoading: true, modelsError: '' });
    try {
      const models = await this.service.request<WorkshopAiModel[]>('/api/opencode/models');
      if (!this.disposed) this.set({ models, ...availableAiModelPreference(readAiModelPreference('plugin:plugin-workshop', this.model().projectId), models) });
    } catch (error) { if (!this.disposed) this.set({ modelsError: this.error(error) }); }
    finally { if (!this.disposed) this.set({ modelsLoading: false }); }
  }
   async chooseProject(projectId: string): Promise<void> {
     if (this.model().busy) return;
     this.closeInspection();
    this.viewRevision++; this.diffRevision++; this.accessRevision++;
    this.set({ projectId, selected: '', view: null, viewLoading: false, viewUpdatedAt: null, accessUpdatedAt: null, pending: null, invalidIntent: false, delivery: 'idle', draft: '', changes: null, changesLoading: false, changesError: '', error: '', notice: '', access: null, accessLoading: false, accessBusy: false, accessError: '' });
     if (!projectId) { this.imageRevision++; this.files.set([]); this.imageBusy.set(false); this.imageError.set(''); return; }
    try {
      const pending = JSON.parse(sessionStorage.getItem(this.key() + ':pending') ?? 'null') as WorkshopIntent | null;
      if (pending) {
        const legacy = `/api/plugins/plugin-workshop/projects/${projectId}/workshops`;
        if (!['create', 'send', 'control'].includes(pending.kind) || !/^[a-f0-9-]{36}$/i.test(pending.body?.requestId) ||
            !(pending.path.startsWith(this.api()) || pending.path.startsWith(legacy) || pending.kind === 'create' && ['/api/workshop/todograph/chats', '/api/workshop/chats'].includes(pending.path))) throw new Error('Некорректный исходный запрос');
        // Only the address changes; original request identity/body are retained across the native migration.
        if (pending.path.startsWith(legacy)) pending.path = pending.path.replace(legacy, this.api()) + (pending.kind === 'create' ? '/legacy' : '');
      }
      const selected = pending?.kind === 'create' ? '' : sessionStorage.getItem(this.key() + ':selected') ?? '';
      sessionStorage.setItem('todograph:workshop:owner', projectId);
      const profile = availableAiModelPreference(readAiModelPreference('plugin:plugin-workshop', projectId), this.model().models);
      this.set({ pending, delivery: pending ? 'unknown' : 'idle', selected, draft: sessionStorage.getItem(this.key() + ':draft:' + selected) ?? '', ...profile });
    } catch { this.set({ invalidIntent: true, error: 'Запись исходного запроса повреждена. Новая отправка заблокирована; проверьте историю.' }); }
      const images = this.loadImages(); await this.loadView(); await images;
  }
  async load(silent = false): Promise<void> {
    const revision = ++this.revision; if (!this.model().list) this.set({ loading: true });
    try {
      const list = await this.service.request<WorkshopList>('/api/workshop/chats');
      if (revision !== this.revision || this.disposed) return;
      this.set({ list, listUpdatedAt: Date.now(), stale: false, error: this.model().invalidIntent ? this.model().error : '' });
    } catch (error) { if (revision === this.revision) this.set({ stale: true, error: this.error(error) }); }
    finally { if (revision === this.revision) this.set({ loading: false }); }
    if (revision === this.revision && !this.model().stale) await this.loadView(silent);
  }
  private async loadView(silent = false): Promise<void> {
    if (!this.model().selected) return;
    const revision = ++this.viewRevision; if (!this.model().view) this.set({ viewLoading: true });
    try {
      const view = await this.service.request<WorkshopChatView>(this.api('/' + this.model().selected));
      if (revision !== this.viewRevision || this.disposed) return;
      const list = this.model().list;
      this.set({ view, viewUpdatedAt: Date.now(), stale: false, ...(list ? { list: { ...list, items: list.items.map(chat => chat.id === view.chat.id && chat.projectId === view.chat.projectId ? view.chat : chat) } } : {}) });
      for (const check of view.turns.flatMap(turn => turn.checks ?? [])) {
        if (this.setupReplies()[check.requestId]) continue;
        try {
          const decision = sessionStorage.getItem(this.setupKey(check.requestId));
          if (decision) this.setSetup(check.requestId, { decision, error: 'Сохранён исходный ответ. Сверьте его доставку в то же обращение AInbox.' });
        } catch { this.setSetup(check.requestId, { error: 'Не удалось прочитать сохранённое состояние ответа. Сверьте исходное обращение.' }); }
      }
      for (const integration of view.turns.flatMap(turn => turn.integrations ?? [])) void this.readIntegration(integration);
      void this.loadAccess();
    } catch (error) { if (revision === this.viewRevision) this.set({ stale: true, error: this.error(error) }); }
    finally { if (revision === this.viewRevision) this.set({ viewLoading: false }); }
  }
  async selectChat(chat: WorkshopChat): Promise<void> {
    if (this.model().busy || this.model().loading) return;
    this.set({ stale: false, error: '' });
    if (chat.projectId !== this.model().projectId) await this.chooseProject(chat.projectId);
    if (this.model().selected !== chat.id) await this.select(chat.id);
  }
   async select(id: string): Promise<void> {
     if (this.blocked()) return; this.diffRevision++; this.viewRevision++; this.accessRevision++;
     this.closeInspection();
    this.set({ selected: id, view: null, viewUpdatedAt: null, accessUpdatedAt: null, changes: null, changesLoading: false, changesError: '', access: null, accessLoading: false, accessBusy: false, accessError: '' });
    try { sessionStorage.setItem(this.key() + ':selected', id); this.set({ draft: sessionStorage.getItem(this.key() + ':draft:' + id) ?? '' }); }
    catch { this.set({ error: 'Не удалось прочитать сохранённый черновик.' }); return; }
      const images = this.loadImages(); await this.loadView(); await images;
  }
  draft(value: string): void {
    this.set({ draft: value });
    try { sessionStorage.setItem(this.key() + ':draft:' + this.model().selected, value); }
    catch { this.set({ error: 'Не удалось сохранить черновик вкладки.' }); }
  }
  profile(model: string, variant = ''): void {
    this.set({ model, variant }); saveAiModelPreference('plugin:plugin-workshop', this.model().projectId, '', { model, variant });
  }
  newChat(): Promise<void> { return this.act('create', '/api/workshop/chats', {}); }
  send(): Promise<void> {
    if (!this.canSend()) return Promise.resolve();
    return this.act('send', this.api('/' + this.model().selected + '/messages'), { text: this.model().draft, model: this.model().model, variant: this.model().variant || null });
  }
  control(action: string): Promise<void> {
    const last = this.last(); if (!last) return Promise.resolve();
    return this.act('control', this.api('/' + this.model().selected + '/control'), { assignmentId: last.id, expectedRevision: last.revision, action });
  }
  replay(): Promise<void> { return this.act('send', '', {}, true); }
  private async act(kind: WorkshopIntent['kind'], path: string, body: Record<string, unknown>, replay = false): Promise<void> {
    if (this.model().busy || !replay && this.blocked()) return;
     const intent: WorkshopIntent | null = replay ? this.model().pending : { path, body: { ...body, requestId: crypto.randomUUID() }, kind, selected: this.model().selected,
       ...(kind === 'send' && this.files().length ? { imageCount: this.files().length } : {}) };
    if (!intent) return;
    const key = intent.kind === 'create' && intent.path === '/api/workshop/chats' ? 'todograph:plugin-workshop:v1:todograph' : this.key();
     this.set({ busy: true });
     try {
       if (!replay && intent.imageCount) await this.imageDrafts.write(key + ':request-images:' + intent.body.requestId, this.files());
       sessionStorage.setItem(key + ':pending', JSON.stringify(intent));
     }
     catch { this.set({ busy: false, error: 'Исходный запрос с вложениями не сохранён. Отправка не выполнена.' }); return; }
    this.revision++; this.viewRevision++; // Older reads cannot replace a newer accepted/optimistic message.
    this.set({ busy: true, pending: intent, delivery: replay ? 'checking' : 'sending', error: '', notice: '' });
    if (intent.kind === 'send' && !replay) this.draft('');
    try {
       let payload: unknown = intent.body;
       if (intent.imageCount) {
         const files = await this.imageDrafts.read(key + ':request-images:' + intent.body.requestId);
         if (files.length !== intent.imageCount) throw new Error('Исходные изображения не восстановлены. Новая отправка не выполнена.');
         const form = new FormData(); form.append('payload', JSON.stringify(intent.body));
         files.forEach(file => form.append('images', file, file.name)); payload = form;
       }
       const response = await this.service.request<WorkshopChat | WorkshopChatView>(intent.path, payload);
       if (intent.kind === 'create') {
         this.closeInspection();
        const chat = response as WorkshopChat; if (chat.id !== intent.body.requestId) throw new Error('Создание чата не подтверждено.');
         this.accessRevision++;
         this.imageRevision++; this.files.set([]); this.imageError.set(''); this.imageBusy.set(false);
        this.set({ projectId: chat.projectId, selected: chat.id, draft: '', view: { chat, turns: [], sendingUnconfirmed: false }, viewUpdatedAt: null, accessUpdatedAt: null, access: null, accessBusy: false, accessLoading: false, accessError: '' });
        sessionStorage.setItem('todograph:workshop:owner', chat.projectId); sessionStorage.setItem(this.key() + ':selected', chat.id);
      } else {
        const view = response as WorkshopChatView; if (view.chat.id !== intent.selected) throw new Error('Ответ относится к другому чату.');
        const turn = view.turns.find(item => item.input.requestId === intent.body.requestId);
        if (intent.kind === 'send' && !turn?.execution && !turn?.rejection) throw new Error('Отправка не подтверждена.');
        if (intent.kind === 'send' && turn?.rejection) this.restoreDraft(intent);
        this.set({ view, notice: turn?.rejection ? 'Поручение не допущено. Черновик сохранён; исправьте причину.' : '' });
      }
       if (intent.imageCount && !(response as WorkshopChatView).turns.find(turn => turn.input.requestId === intent.body.requestId)?.rejection) {
         // Clear the accepted draft BEFORE releasing the replay fence. A tab crash
         // here must not expose already-sent blobs as a fresh request with a new UUID.
          await this.imageDrafts.write(this.imageKey(key, intent.selected), []);
         this.files.set([]); this.imageError.set('');
       }
       sessionStorage.removeItem(key + ':pending'); this.set({ pending: null, delivery: 'idle', busy: false });
       if (intent.imageCount) {
         try { await this.imageDrafts.write(key + ':request-images:' + intent.body.requestId, []); }
         catch { this.set({ notice: 'Отправка подтверждена. Не удалось очистить локальную копию вложений; она не будет отправлена автоматически.' }); }
       }
       void this.load(true);
    } catch (error) {
      if (error instanceof WorkshopHttpError && ((intent.kind === 'create' && error.status === 400) ||
           (error.receipt['code'] === 'WorkshopRequestNotAdmitted' && (error.receipt['requestId'] === intent.body.requestId || error.status === 400 && error.receipt['requestId'] === null)))) {
        sessionStorage.removeItem(key + ':pending'); this.restoreDraft(intent); this.set({ pending: null, delivery: 'idle', error: this.error(error) });
      } else { this.restoreDraft(intent); this.set({ delivery: 'unknown', error: this.error(error) + ' Сохранён исходный запрос. Сверьте его перед новой отправкой.' }); }
    } finally { this.set({ busy: false }); }
  }
  private restoreDraft(intent: WorkshopIntent): void {
    if (intent.kind === 'send' && !this.model().draft.trim()) this.draft(String(intent.body['text'] ?? ''));
  }
   async changes(): Promise<void> {
     if (!this.model().selected || this.model().changesLoading) return;
     this.inspectionTarget.set({ kind: 'changes' });
    const revision = ++this.diffRevision; this.set({ changesLoading: true, changesError: '' });
    try { const changes = await this.service.request<WorkshopDiff>(this.api('/' + this.model().selected + '/changes')); if (revision === this.diffRevision) this.set({ changes }); }
    catch (error) { if (revision === this.diffRevision) this.set({ changesError: this.error(error) }); }
    finally { if (revision === this.diffRevision) this.set({ changesLoading: false }); }
  }
  refresh(): Promise<void> { void this.attention.refresh(); return this.load(); }
   async loadAccess(): Promise<void> {
    if (!this.model().selected || this.model().accessBusy || this.model().accessLoading) return;
    if (!['Running', 'CreatingChat'].includes(this.last()?.status ?? '')) { this.accessRevision++; this.set({ access: null, accessLoading: false, accessUpdatedAt: null, accessError: '' }); return; }
     const actor = this.last()?.id;
     const revision = ++this.accessRevision; this.set({ accessLoading: true });
     const current = () => revision === this.accessRevision && !this.disposed && this.last()?.id === actor && ['Running', 'CreatingChat'].includes(this.last()?.status ?? '');
     try {
       const access = await this.service.request<WorkshopAccess>(this.api('/' + this.model().selected + '/access'));
       if (current()) {
         if (access.assignmentId !== null && access.assignmentId !== actor) throw new Error('Запросы относятся к другому поручению. Обновите переписку; прежнее решение не переносится.');
         this.set({ access, accessUpdatedAt: Date.now(), accessError: '' });
       }
     }
     catch (error) { if (current()) this.set({ accessError: this.error(error) + ' Свежесть разрешений не подтверждена; обновите запросы перед ответом.' }); }
    finally { if (revision === this.accessRevision) this.set({ accessLoading: false }); }
  }
  permissionLabel(action: string): string { return ({ read: 'Чтение файла или папки', glob: 'Поиск файлов', grep: 'Поиск текста', external_directory: 'Доступ к внешней папке для чтения' } as Record<string, string>)[action] ?? action; }
  permissionParameters(request: WorkshopPermission): { name: string; value: string }[] {
    const labels: Record<string, string> = { path: 'Путь', directory: 'Каталог', filePath: 'Файл', pattern: 'Шаблон поиска', query: 'Искомый текст', include: 'Типы файлов' };
    return Object.entries(request.parameters ?? {}).map(([name, value]) => ({ name: labels[name] ?? name, value }));
  }
  async decideAccess(id: number, decision: 'once' | 'reject' | 'reconcile'): Promise<void> {
    const state = this.model(); if (state.accessBusy || state.accessLoading || state.accessError || !state.access?.assignmentId || !state.access.items.some(item => item.id === id && (decision === 'reconcile' ? item.state === 'unknown' && item.canReconcile : item.state === 'pending'))) return;
    const revision = ++this.accessRevision; this.set({ accessBusy: true, accessError: '' });
    const current = () => revision === this.accessRevision && !this.disposed && this.model().selected === state.selected && this.model().projectId === state.projectId;
    try { await this.service.request(this.api('/' + state.selected + '/access/' + id), { assignmentId: state.access.assignmentId, decision }); }
    catch (error) { if (current()) this.set({ accessError: this.error(error) + ' Не повторяйте решение вслепую; сначала обновите запрос.' }); }
    finally { if (current()) this.set({ accessBusy: false }); }
    void this.attention.refresh();
    if (current()) void this.load(true);
  }
  dispose(): void { this.disposed = true; this.revision++; this.viewRevision++; this.diffRevision++; this.accessRevision++; clearInterval(this.timer); }
}
