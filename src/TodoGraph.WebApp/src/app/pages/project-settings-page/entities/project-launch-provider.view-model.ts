import { computed, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { ApplicationApiServiceInterface } from '../../../shared/services/application-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { LaunchProviderDraft, ProjectLaunchProviderModel } from './project-launch-provider.model';

export class ProjectLaunchProviderViewModel {
  private readonly model = signal<ProjectLaunchProviderModel>({ selection: null, loading: true, refreshing: false, selectionReadAt: null, busy: null, error: null, notice: null, noticeTone: 'neutral',
    confirmed: false, unconfirmed: false, draft: { pluginId: '', pendingSave: null } });
  private disposed = false;
  private epoch = 0;
  readonly technicalOpen = signal(false);
  private readonly key: string;
  readonly loading = computed(() => this.model().loading);
  readonly refreshing = computed(() => this.model().refreshing);
  readonly selectionReadAt = computed(() => this.model().selectionReadAt);
  readonly selectionReadLabel = computed(() => this.time(this.selectionReadAt()));
  readonly busy = computed(() => this.model().busy);
  readonly error = computed(() => this.model().error);
  readonly notice = computed(() => this.model().notice);
  readonly noticeSaved = computed(() => this.model().noticeTone === 'success');
  readonly selection = computed(() => this.model().selection);
  readonly providers = computed(() => this.selection()?.providers ?? []);
  readonly unavailable = computed(() => this.providers().filter(item => !item.enabled));
  readonly selectedId = computed(() => this.model().draft.pluginId);
  readonly confirmed = computed(() => this.model().confirmed);
  readonly current = computed(() => this.providers().find(item => item.pluginId === this.selection()?.pluginId));
  readonly currentLabel = computed(() => this.current()?.name ?? this.selection()?.pluginId ?? 'Провайдер ещё не выбран');
  readonly currentState = computed(() => !this.selection()?.pluginId ? 'Прежний запуск' : this.current()?.enabled ? 'Доступен' : 'Недоступен');
  readonly currentReason = computed(() => !this.selection()?.pluginId ? null : this.current()?.reason ??
    (!this.current() ? 'Выбранный провайдер не загружен или не зарегистрирован для проекта. Привязка сохранена; прежний запуск не используется.' : null));
  readonly missingDraft = computed(() => !!this.selectedId() && !this.providers().some(item => item.pluginId === this.selectedId()));
  readonly canSave = computed(() => !this.loading() && !this.refreshing() && !this.busy() && !this.model().unconfirmed && !!this.selection() &&
    !this.selection()?.changeDisabledReason && this.selectedId() !== this.selection()?.pluginId && this.confirmed() &&
    this.providers().some(item => item.pluginId === this.selectedId() && item.enabled));
  readonly helpVisible = computed(() => !this.selection()?.pluginId && !this.providers().some(item => item.enabled) ||
    !!this.currentReason() || !!this.selection()?.changeDisabledReason);

  constructor(private readonly api: ApplicationApiServiceInterface, private readonly projectId: string) {
    this.key = `todograph:launch-provider:${projectId}`;
    try {
      const raw = localStorage.getItem(this.key);
      if (raw) {
        const draft = JSON.parse(raw) as LaunchProviderDraft;
        if (typeof draft.pluginId === 'string' && (!draft.pendingSave || typeof draft.pendingSave.pluginId === 'string' && Number.isSafeInteger(draft.pendingSave.revision)))
          this.model.update(model => ({ ...model, draft: { pluginId: draft.pluginId, pendingSave: draft.pendingSave }, unconfirmed: !!draft.pendingSave }));
      }
    } catch { this.model.update(model => ({ ...model, error: 'Не удалось восстановить локальный черновик выбора. Серверная привязка не изменена.' })); }
  }
  private persist(beforeSend = false): boolean {
    try { localStorage.setItem(this.key, JSON.stringify(this.model().draft)); return true; }
    catch { this.model.update(model => ({ ...model, error: 'Не удалось сохранить контекст выбора в браузере. Разрешите локальное хранилище. ' +
      (beforeSend ? 'Новое действие не отправлено.' : 'Серверную привязку проверяйте повторным чтением.') })); return false; }
  }
  private time(value: string | null): string { return value ? new Date(value).toLocaleTimeString('ru-RU') : ''; }
  async load(): Promise<void> {
    if (this.busy() || this.refreshing() || this.disposed) return;
    const epoch = ++this.epoch;
    this.model.update(model => ({ ...model, loading: !model.selection, refreshing: !!model.selection }));
    try {
      const selection = await this.api.getLaunchSelection(this.projectId);
      if (this.disposed || epoch !== this.epoch) return;
      const pending = this.model().draft.pendingSave;
      const recovered = pending && selection.pluginId === pending.pluginId && selection.revision === pending.revision + 1;
      this.model.update(model => ({ ...model, selection, loading: false, refreshing: false, error: null, unconfirmed: false, selectionReadAt: new Date().toISOString(),
        confirmed: model.selection?.revision === selection.revision && !model.unconfirmed ? model.confirmed : false,
        notice: recovered ? 'Сохранение подтверждено повторным чтением. Приложение не запускалось.' : pending || model.unconfirmed ? 'Актуальная привязка прочитана. Проверьте выбор перед новой отправкой.' : model.notice,
        noticeTone: recovered ? 'success' : pending || model.unconfirmed ? 'neutral' : model.noticeTone,
        draft: { ...model.draft, pluginId: model.draft.pluginId || selection.pluginId || '', pendingSave: null } }));
      this.persist();
    } catch (error) {
      if (!this.disposed && epoch === this.epoch) this.model.update(model => ({ ...model, loading: false, refreshing: false, unconfirmed: true,
        error: apiErrorMessage(error, 'Не удалось прочитать провайдеров запуска. Повторите чтение; привязка не изменена.') }));
    }
  }
  select(pluginId: string): void {
    if (this.busy()) return;
    this.model.update(model => ({ ...model, confirmed: false, notice: null, noticeTone: 'neutral', draft: { ...model.draft, pluginId } })); this.persist();
  }
  confirm(value: boolean): void { this.model.update(model => ({ ...model, confirmed: value })); }
  toggleTechnical(): void { this.technicalOpen.update(open => !open); }
  async save(): Promise<void> {
    if (!this.canSave()) return;
    const pluginId = this.selectedId(), revision = this.selection()!.revision;
    this.model.update(model => ({ ...model, draft: { ...model.draft, pendingSave: { pluginId, revision } } }));
    if (!this.persist(true)) return;
    this.model.update(model => ({ ...model, busy: 'save', error: null, notice: null, noticeTone: 'neutral' }));
    try {
      const receipt = await this.api.saveLaunchSelection(this.projectId, pluginId, revision);
      if (this.disposed) return;
      this.model.update(model => ({ ...model, selection: { ...receipt, providers: model.selection!.providers }, confirmed: false,
        draft: { ...model.draft, pendingSave: null }, notice: 'Провайдер сохранён для проекта и всех его worktree. Приложение не запускалось.', noticeTone: 'success' })); this.persist();
    } catch (error) {
      if (!this.disposed) {
        const refused = error instanceof HttpErrorResponse && [400, 403, 404, 409].includes(error.status);
        this.model.update(model => ({ ...model, unconfirmed: true, confirmed: false,
          draft: { ...model.draft, pendingSave: refused ? null : model.draft.pendingSave },
          error: apiErrorMessage(error, 'Сохранение не подтверждено. Перечитайте привязку, не повторяйте отправку вслепую. Выбор сохранён.') }));
        this.persist();
      }
    } finally { if (!this.disposed) this.model.update(model => ({ ...model, busy: null })); }
  }
  dispose(): void { this.disposed = true; ++this.epoch; }
}
