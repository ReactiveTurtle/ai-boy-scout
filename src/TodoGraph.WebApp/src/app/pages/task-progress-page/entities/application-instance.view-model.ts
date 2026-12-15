import { computed, signal } from '@angular/core';
import { ApplicationApiServiceInterface } from '../../../shared/services/application-api.service.interface';
import { ApplicationReadinessReport, TaskApplicationStatus } from '../../../shared/models/application.models';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { ApplicationInstanceModel } from './application-instance.model';

const stateLabels = { NotStarted: 'Не запущен', Starting: 'Процесс работает · ждём порты', Running: 'Работает',
  WaitingForLaunch: 'Ждём порты проекта · lock управляется скриптом',
  Conflict: 'Процесс работает · конфликт порта', Stopping: 'Останавливается', Stopped: 'Остановлен', Failed: 'Ошибка', Exited: 'Завершён' };

export class ApplicationInstanceViewModel {
  private readonly model = signal<ApplicationInstanceModel>({ status: null, selectedComponents: [], loading: true, busy: false, error: null, statusError: null, portStopPlan: null,
    readiness: null, readinessError: null, checkingHttp: false });
  private timer: number | null = null;
  private disposed = false;
  private refreshing = false;
  private revision = 0;
  readonly projectLink: string[];
  readonly loading = computed(() => this.model().loading);
  readonly busy = computed(() => this.model().busy);
  readonly error = computed(() => this.model().error ?? this.model().statusError);
  readonly generationSummary = computed(() => this.model().status?.profile.generationSummary ?? null);
  readonly taskLabel = computed(() => this.model().status?.taskLabel ?? 'текущая задача');
  readonly taskIdentity = computed(() => this.model().status?.taskId ?? this.taskId);
  readonly ownershipLabel = computed(() => `${this.model().status?.canStop ? 'Запущено' : 'Будет запущено'} для задачи «${this.taskLabel()}»`);
  readonly worktreePath = computed(() => this.model().status?.worktreePath ?? null);
  readonly reason = computed(() => this.model().status?.startDisabledReason ?? null);
  readonly hasPresets = computed(() => !!this.model().status?.panel?.definition.launches.length);
  readonly panelReason = computed(() => this.model().status?.panel?.unavailableReason ?? null);
  private readonly runtimeCanStart = computed(() => !!this.model().status?.canStart && !this.busy() && !this.model().statusError);
  readonly presets = computed(() => (this.model().status?.panel?.definition.launches ?? []).map(preset => ({
    id: preset.id, title: preset.title, composition: preset.components?.join(', ') ?? 'Полный состав профиля',
    canStart: this.runtimeCanStart() && !this.panelReason(),
  })));
  readonly launchLabel = computed(() => {
    const status = this.model().status;
    return status?.launchPreset ? `${status.canStop ? 'Текущий' : 'Последний'} сценарий: ${status.launchPreset.title} · версия панели ${status.launchPreset.panelRevision}` : null;
  });
  readonly launchedComponents = computed(() => this.model().status?.selectedComponents?.join(', ') ?? null);
  readonly canCheckHttp = computed(() => !!this.model().status?.canStop && !!this.model().status?.instanceId &&
    !!this.model().status?.panel?.definition.checks?.length && !this.busy() && !this.model().checkingHttp && !this.model().statusError);
  readonly httpReadiness = computed(() => {
    const model = this.model(), status = model.status, report = model.readiness;
    const labels: Record<string, string> = { Passed: 'Проверки пройдены', Failed: 'Проверка не пройдена', TimedOut: 'Истёк timeout', Unconfirmed: 'Не подтверждён владелец порта',
      NotApplicable: 'Не применяется к выбранному составу', Superseded: 'Результат устарел', Unavailable: 'Проверка недоступна', NotConfigured: 'Не настроено' };
    const fresh = !!report && this.reportMatches(status, report) && Date.now() - Date.parse(report.observedAt) <= 10000;
    return {
      label: model.statusError ? 'HTTP-готовность сейчас не подтверждена' : !status?.panel?.definition.checks?.length ? 'HTTP-проверки не настроены' :
        !status.canStop ? 'Нет работающего управляемого экземпляра' : status.panel.readinessUnavailableReason ? 'HTTP-проверки недоступны' :
        model.checkingHttp ? 'Проверяем HTTP…' : model.readinessError ? 'HTTP-проверка сейчас не подтверждена' : fresh ? labels[report.state] ?? report.state : 'HTTP ещё не проверен или результат устарел',
      error: status?.panel?.readinessUnavailableReason ?? model.readinessError ?? (fresh ? report.error ?? report.checks.find(check => !['Passed', 'NotApplicable'].includes(check.state))?.error ?? null : null),
      observed: report ? new Date(report.observedAt).toLocaleTimeString('ru-RU') : null,
      failed: !!model.readinessError || !!status?.panel?.readinessUnavailableReason || fresh && ['Failed', 'Unavailable', 'Superseded'].includes(report.state),
      checks: report?.checks.map(check => ({ ...check, stateLabel: labels[check.state] ?? check.state })) ?? [],
    };
  });
  readonly startComponents = computed(() => (this.model().status?.profile.startComponents ?? []).map(component => ({
    name: component.name, selected: this.model().selectedComponents.includes(component.name),
    requiresLabel: component.requires.length ? `Требует: ${component.requires.join(', ')}` : null,
  })));
  readonly selectionReason = computed(() => {
    const components = this.model().status?.profile.startComponents;
    if (!components) return null;
    const selected = this.model().selectedComponents;
    if (!selected.length) return 'Выберите хотя бы один компонент для запуска.';
    const selectedNames = new Set(selected.map(name => name.toLowerCase()));
    const missing = components.filter(component => selected.includes(component.name))
      .flatMap(component => component.requires.filter(name => !selectedNames.has(name.toLowerCase())));
    return missing.length ? `Дополнительно выберите: ${[...new Set(missing)].join(', ')}.` : null;
  });
  readonly canStart = computed(() => this.runtimeCanStart() && !this.selectionReason());
  readonly canStop = computed(() => Boolean(this.model().status?.canStop) && !this.busy());
  readonly canPreviewPortStop = computed(() => !this.busy() && !this.model().statusError &&
    !this.model().status?.canWaitForProjectLaunch &&
    Boolean(this.model().status?.services.some(service => service.ports.some(port => port.state === 'Occupied'))));
  readonly portStopPlan = computed(() => {
    const plan = this.model().portStopPlan;
    return plan ? { ...plan, expiresLabel: new Date(plan.expiresAt).toLocaleTimeString('ru-RU'),
      targets: plan.targets.map(target => ({ ...target, kindLabel: target.kind === 'Managed' ? 'Запуск TodoGraph' : 'Ручной запуск',
        portsLabel: target.ports.join(', '), processesLabel: target.processIds.join(', ') })) } : null;
  });
  readonly observedAt = computed(() => this.model().status ? new Date(this.model().status!.observedAt).toLocaleTimeString('ru-RU') : null);
  readonly services = computed(() => (this.model().status?.services ?? []).map(service => ({
    ...service, stateLabel: stateLabels[service.state], failed: service.state === 'Failed' || service.state === 'Conflict',
    processesLabel: service.processIds.length ? `PID: ${service.processIds.join(', ')}` : 'Нет работающих процессов',
    ports: service.ports.map(port => ({ ...port,
      label: port.state === 'Free' ? 'Свободен' : port.state === 'Owned' ? 'Занят этим экземпляром' : 'Занят другим процессом',
      ownersLabel: port.owners.map(owner => `${owner.name || 'Процесс'} · PID ${owner.pid}`).join(', '),
      url: port.state === 'Owned' ? `http://localhost:${port.port}` : null,
    })),
  })));
  constructor(private readonly api: ApplicationApiServiceInterface, private readonly projectId: string, private readonly taskId: string) {
    this.projectLink = ['/projects', projectId, 'settings'];
  }
  async refresh(): Promise<void> {
    if (this.disposed || this.busy() || this.refreshing) return;
    this.refreshing = true;
    const revision = this.revision;
    try {
      const status = await this.api.getStatus(this.projectId, this.taskId);
      if (this.disposed || revision !== this.revision) return;
      this.update({ status, loading: false, statusError: null });
      if (status.canStop && status.instanceId && status.panel?.definition.checks?.length) {
        this.update({ checkingHttp: true });
        try {
          const readiness = await this.api.checkReadiness(this.projectId, this.taskId, status.panel.revision, status.panel.profileVersion, status.instanceId);
          if (!this.disposed && revision === this.revision && this.reportMatches(this.model().status, readiness)) this.update({ readiness, readinessError: null });
        } catch (error) {
          if (!this.disposed && revision === this.revision) this.update({ readiness: null, readinessError: apiErrorMessage(error, 'Не удалось проверить HTTP. Успех сейчас не подтверждён.') });
        } finally { if (!this.disposed) this.update({ checkingHttp: false }); }
      }
    } catch (error) {
      if (!this.disposed && revision === this.revision) this.update({ loading: false, readiness: null, statusError: apiErrorMessage(error, 'Не удалось проверить приложение и порты. Показаны последние полученные данные.') });
    } finally { this.refreshing = false; this.schedule(); }
  }
  selectComponent(name: string, selected: boolean): void {
    if (this.busy() || !this.startComponents().some(component => component.name === name)) return;
    const names = new Set(this.model().selectedComponents);
    if (selected) names.add(name); else names.delete(name);
    this.update({ selectedComponents: this.startComponents().filter(component => names.has(component.name)).map(component => component.name), error: null });
  }
  async start(): Promise<void> {
    if (!this.canStart()) return;
    const components = this.model().status?.profile.startComponents ? [...this.model().selectedComponents] : undefined;
    this.cancelPortStop();
    await this.action(() => this.api.start(this.projectId, this.taskId, components), 'Не удалось запустить приложение.');
  }
  async startPreset(id: string): Promise<void> {
    if (!this.presets().some(preset => preset.id === id && preset.canStart)) return;
    const panel = this.model().status!.panel!;
    this.cancelPortStop();
    await this.action(() => this.api.startPreset(this.projectId, this.taskId, id, panel.revision, panel.profileVersion), 'Не удалось запустить выбранный сценарий.');
  }
  async stop(): Promise<void> { if (this.canStop()) await this.action(() => this.api.stop(this.projectId, this.taskId), 'Не удалось остановить приложение.'); }
  cancelPortStop(): void { this.update({ portStopPlan: null }); }
  async previewPortStop(): Promise<void> {
    if (!this.canPreviewPortStop()) return;
    this.revision++;
    this.update({ busy: true, error: null, portStopPlan: null });
    try {
      const portStopPlan = await this.api.previewPortStop(this.projectId, this.taskId);
      if (!this.disposed) this.update({ portStopPlan });
    } catch (error) {
      if (!this.disposed) this.update({ error: apiErrorMessage(error, 'Не удалось проверить владельцев занятых портов.') });
    } finally { if (!this.disposed) this.update({ busy: false }); this.schedule(); }
  }
  async confirmPortStop(): Promise<void> {
    const plan = this.model().portStopPlan;
    if (!plan?.targets.length || this.busy()) return;
    this.update({ portStopPlan: null });
    await this.action(() => this.api.confirmPortStop(this.projectId, this.taskId, plan.confirmationId), 'Не удалось остановить владельцев портов. Обновите статус и проверьте их снова.');
  }
  private async action(action: () => Promise<TaskApplicationStatus>, fallback: string): Promise<void> {
    this.revision++;
    this.update({ busy: true, error: null, readiness: null, readinessError: null, checkingHttp: false });
    try {
      const status = await action();
      if (!this.disposed) this.update({ status, loading: false, statusError: null });
    } catch (error) {
      if (!this.disposed) this.update({ error: apiErrorMessage(error, fallback) });
    } finally { if (!this.disposed) this.update({ busy: false }); this.schedule(); }
  }
  private schedule(): void {
    if (this.timer !== null) window.clearTimeout(this.timer);
    if (!this.disposed) this.timer = window.setTimeout(() => void this.refresh(), 2500);
  }
  private update(change: Partial<ApplicationInstanceModel>): void {
    this.model.update(model => ({ ...model, ...change,
      ...(change.status && model.readiness && !this.reportMatches(change.status, model.readiness) ? { readiness: null, readinessError: null } : {}),
      ...(change.status && change.status.profile.version !== model.status?.profile.version ? { selectedComponents: [] } : {}),
    }));
  }
  private reportMatches(status: TaskApplicationStatus | null, report: ApplicationReadinessReport): boolean {
    return !!status?.canStop && status.instanceId === report.instanceId && status.panel?.revision === report.panelRevision && status.panel?.profileVersion === report.profileVersion;
  }
  dispose(): void { this.disposed = true; if (this.timer !== null) window.clearTimeout(this.timer); }
}
