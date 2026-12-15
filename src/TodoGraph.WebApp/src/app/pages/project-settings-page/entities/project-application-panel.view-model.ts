import { computed, signal } from '@angular/core';
import { ApplicationApiServiceInterface } from '../../../shared/services/application-api.service.interface';
import { apiErrorMessage } from '../../../shared/utils/api-error-message';
import { ProjectApplicationPanelModel } from './project-application-panel.model';
import { ApplicationHttpCheck, ApplicationLaunchPreset } from '../../../shared/models/application.models';

export class ProjectApplicationPanelViewModel {
  private readonly model = signal<ProjectApplicationPanelModel>({ panel: null, profile: null, draft: { launches: [], checks: [] }, expandedId: null,
    loading: true, saving: false, dirty: false, error: null, notice: null });
  private disposed = false;
  readonly loading = computed(() => this.model().loading);
  readonly saving = computed(() => this.model().saving);
  readonly dirty = computed(() => this.model().dirty);
  readonly error = computed(() => this.model().error);
  readonly notice = computed(() => this.model().notice);
  readonly revision = computed(() => this.model().panel?.revision ?? 0);
  readonly expandedId = computed(() => this.model().expandedId);
  readonly canAdd = computed(() => !this.loading() && !this.saving() && !!this.model().profile?.services.length && this.model().draft.launches.length < 16);
  readonly canAddCheck = computed(() => !this.loading() && !this.saving() && !!this.model().profile?.services.length && this.checks().length < 8);
  readonly services = computed(() => (this.model().profile?.services ?? []).map(service => service.name));
  readonly components = computed(() => (this.model().profile?.startComponents ?? []).map(component => component.name));
  readonly checks = computed(() => this.model().draft.checks ?? []);
  readonly presets = computed(() => this.model().draft.launches.map(preset => ({ id: preset.id, title: preset.title,
    components: (this.model().profile?.startComponents ?? []).map(component => ({ name: component.name,
      selected: preset.components?.some(name => name.toLowerCase() === component.name.toLowerCase()) ?? false,
      requiresLabel: component.requires.length ? `Требует: ${component.requires.join(', ')}` : null })),
    missing: (preset.components ?? []).filter(name => !this.model().profile?.startComponents?.some(component => component.name.toLowerCase() === name.toLowerCase())),
    fullLaunch: preset.components === null,
  })));
  readonly profileHint = computed(() => !this.model().profile?.services.length ? 'Сначала подготовьте управляемый запуск через координатора.' :
    this.model().profile?.startComponents ? 'Каждый сценарий запускает только отмеченные компоненты. Зависимости выбираются явно.' :
    'У профиля нет выбора компонентов: каждый сценарий запускает весь сохранённый состав, без изменения скриптов.');
  readonly validationReason = computed(() => {
    const launches = this.model().draft.launches;
    const titles = launches.map(preset => preset.title.trim().toLowerCase());
    if (titles.some(title => !title || title.length > 120) || new Set(titles).size !== titles.length) return 'Названия сценариев должны быть непустыми и уникальными (до 120 символов).';
    const components = this.model().profile?.startComponents;
    for (const preset of launches) {
      if (!components) { if (preset.components !== null) return 'Профиль больше не поддерживает выбор компонентов. Удалите старый сценарий и создайте его заново для полного запуска.'; continue; }
      const selected = new Set((preset.components ?? []).map(name => name.toLowerCase()));
      if (!selected.size) return `Выберите компоненты сценария «${preset.title}».`;
      if ((preset.components ?? []).some(name => !components.some(component => component.name.toLowerCase() === name.toLowerCase()))) return `В сценарии «${preset.title}» есть отсутствующие компоненты — уберите их.`;
      const missing = components.filter(component => selected.has(component.name.toLowerCase())).flatMap(component => component.requires.filter(name => !selected.has(name.toLowerCase())));
      if (missing.length) return `Для сценария «${preset.title}» дополнительно выберите: ${[...new Set(missing)].join(', ')}.`;
    }
    const checks = this.checks();
    const checkTitles = checks.map(check => check.title.trim().toLowerCase());
    if (checkTitles.some(title => !title || title.length > 120) || new Set(checkTitles).size !== checkTitles.length) return 'Названия HTTP-проверок должны быть непустыми и уникальными (до 120 символов).';
    for (const check of checks) {
      if (!this.services().includes(check.service)) return `Выберите сервис HTTP-проверки «${check.title}».`;
      if (check.component && !this.components().includes(check.component)) return `Компонент HTTP-проверки «${check.title}» отсутствует в профиле.`;
      if (!Number.isInteger(check.port) || check.port < 1 || check.port > 65535 || !check.path.startsWith('/') || check.path.startsWith('//') || /[?#\\\x00-\x1f]/u.test(check.path) || check.path.length > 512)
        return `Для «${check.title}» укажите порт 1–65535 и путь от / без query/fragment.`;
      if (!Number.isInteger(check.expectedStatus) || check.expectedStatus < 200 || check.expectedStatus > 299 || !Number.isInteger(check.timeoutSeconds) || check.timeoutSeconds < 1 || check.timeoutSeconds > 10)
        return `Для «${check.title}» укажите статус 200–299 и timeout 1–10 с.`;
    }
    return null;
  });
  readonly canSave = computed(() => this.dirty() && !this.loading() && !this.saving() && !this.validationReason());

  constructor(private readonly api: ApplicationApiServiceInterface, private readonly projectId: string) {}
  async load(): Promise<void> {
    if (this.saving() || this.dirty() && !window.confirm('Перечитать панель и отказаться от несохранённых изменений?')) return;
    this.model.update(model => ({ ...model, loading: true, error: null }));
    try {
      const [panel, profile] = await Promise.all([this.api.getPanel(this.projectId), this.api.getProfile(this.projectId)]);
      if (panel.profileVersion !== profile.version) throw new Error('Профиль изменился во время загрузки. Перечитайте панель.');
      if (!this.disposed) this.model.update(model => ({ ...model, panel, profile, draft: structuredClone(panel.definition), loading: false, dirty: false,
        error: panel.unavailableReason ?? panel.readinessUnavailableReason ?? null, notice: null, expandedId: null }));
    } catch (error) { if (!this.disposed) this.model.update(model => ({ ...model, loading: false, error: apiErrorMessage(error, 'Не удалось загрузить панель приложения.') })); }
  }
  add(): void {
    if (!this.canAdd()) return;
    const preset = { id: crypto.randomUUID(), title: 'Новый сценарий', components: this.model().profile?.startComponents ? [] : null };
    this.model.update(model => ({ ...model, draft: { ...model.draft, launches: [...model.draft.launches, preset] }, dirty: true, expandedId: preset.id, notice: null }));
  }
  title(id: string, title: string): void { this.edit(id, preset => ({ ...preset, title })); }
  component(id: string, name: string, selected: boolean): void {
    this.edit(id, preset => ({ ...preset, components: selected ? [...(preset.components ?? []).filter(item => item.toLowerCase() !== name.toLowerCase()), name] : (preset.components ?? []).filter(item => item.toLowerCase() !== name.toLowerCase()) }));
  }
  remove(id: string): void {
    if (this.saving()) return;
    this.model.update(model => ({ ...model, draft: { ...model.draft, launches: model.draft.launches.filter(preset => preset.id !== id) }, dirty: true, notice: null }));
  }
  private edit(id: string, update: (preset: ApplicationLaunchPreset) => ApplicationLaunchPreset): void {
    if (this.saving()) return;
    this.model.update(model => ({ ...model, draft: { ...model.draft, launches: model.draft.launches.map(preset => preset.id === id ? update(preset) : preset) }, dirty: true, notice: null }));
  }
  addCheck(): void {
    if (!this.canAddCheck()) return;
    const check: ApplicationHttpCheck = { id: crypto.randomUUID(), title: 'Новая HTTP-проверка', service: '', component: null, port: 0, path: '', expectedStatus: 200, timeoutSeconds: 3 };
    this.model.update(model => ({ ...model, draft: { ...model.draft, checks: [...(model.draft.checks ?? []), check] }, dirty: true, expandedId: check.id, notice: null }));
  }
  changeCheck(id: string, field: 'title' | 'service' | 'path' | 'component', value: string): void {
    this.editCheck(id, check => ({ ...check, [field]: field === 'component' && !value ? null : value }));
  }
  numberCheck(id: string, field: 'port' | 'expectedStatus' | 'timeoutSeconds', value: number): void { this.editCheck(id, check => ({ ...check, [field]: value })); }
  removeCheck(id: string): void {
    if (this.saving()) return;
    this.model.update(model => ({ ...model, draft: { ...model.draft, checks: (model.draft.checks ?? []).filter(check => check.id !== id) }, dirty: true, notice: null }));
  }
  private editCheck(id: string, update: (check: ApplicationHttpCheck) => ApplicationHttpCheck): void {
    if (this.saving()) return;
    this.model.update(model => ({ ...model, draft: { ...model.draft, checks: (model.draft.checks ?? []).map(check => check.id === id ? update(check) : check) }, dirty: true, notice: null }));
  }
  async save(): Promise<void> {
    const panel = this.model().panel;
    if (!this.canSave() || !panel) return;
    const definition = structuredClone(this.model().draft);
    this.model.update(model => ({ ...model, saving: true, error: null, notice: null }));
    try {
      const saved = await this.api.savePanel(this.projectId, panel.revision, panel.profileVersion, definition);
      if (!this.disposed) this.model.update(model => ({ ...model, panel: saved, draft: structuredClone(saved.definition), dirty: false,
        notice: 'Панель сохранена. Скрипты и работающие экземпляры не изменены.' }));
    } catch (error) { if (!this.disposed) this.model.update(model => ({ ...model, error: apiErrorMessage(error, 'Не удалось сохранить панель. Черновик сохранён.') })); }
    finally { if (!this.disposed) this.model.update(model => ({ ...model, saving: false })); }
  }
  dispose(): void { this.disposed = true; }
}
