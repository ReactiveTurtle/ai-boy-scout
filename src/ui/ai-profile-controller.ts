import { AiModelPreference, readAiModelPreference, AiModelPurpose } from './ai-model-preferences';

export interface AiProfileModel { id: string; name?: string; variants: readonly string[]; }
export interface AiProfileResource { profile: AiModelPreference | null; revision: number; source?: string; hasOverride?: boolean; }
export interface AiProfileTransport { request<T>(path: string, body?: unknown): Promise<T>; }
export interface AiProfileAddress { projectId: string; pluginId?: string; purpose?: string; directory?: string; legacyPurpose?: AiModelPurpose; }
export interface AiProfileState {
  models: readonly AiProfileModel[]; model: string; variant: string; source: string; revision: number;
  loading: boolean; saving: boolean; loaded: boolean; dirty: boolean; error: string; notice: string;
  saved: AiModelPreference | null; hasOverride: boolean;
}

const transport: AiProfileTransport = {
  async request<T>(path: string, body?: unknown): Promise<T> {
    const response = await fetch(path, { ...(body === undefined ? {} : { method: 'PUT', body: JSON.stringify(body), headers: { 'Content-Type': 'application/json' } }) });
    const value = await response.json().catch(() => ({}));
    if (!response.ok) throw new Error(value.error ?? value.detail ?? `Настройка недоступна (HTTP ${response.status}).`);
    return value as T;
  },
};

/** Framework-neutral UI controller. Reading/restoring never writes settings or starts AI work. */
export class AiProfileController {
  state: AiProfileState = { models: [], model: '', variant: '', source: 'unset', revision: 0, loading: true, saving: false, loaded: false, dirty: false, error: '', notice: '', saved: null, hasOverride: false };
  private ticket = 0;
  private disposed = false;
  private readonly channel = typeof BroadcastChannel === 'undefined' ? null : new BroadcastChannel('todograph-ai-profiles-v1');
  private readonly changed = (event: Event) => {
    const detail = (event as CustomEvent<{ projectId: string }>).detail;
    if (detail?.projectId === this.address.projectId && !this.state.dirty && !this.state.saving) void this.load();
  };
  constructor(readonly address: AiProfileAddress, private readonly update: (state: AiProfileState) => void,
    private readonly api: AiProfileTransport = transport) {
    globalThis.addEventListener?.('todograph-ai-profile-changed', this.changed);
    if (this.channel) this.channel.onmessage = event => this.changed({ detail: event.data } as CustomEvent);
  }
  get url(): string {
    const project = encodeURIComponent(this.address.projectId);
    if (!this.address.purpose) return `/api/projects/${project}/ai/defaults`;
    if (!this.address.pluginId) throw new Error('Переопределению сценария нужен ID плагина.');
    const root = `/api/plugins/${encodeURIComponent(this.address.pluginId)}/projects/${project}/ai-profiles`;
    return `${root}/${encodeURIComponent(this.address.purpose)}${this.address.directory ? '?' + new URLSearchParams({ directory: this.address.directory }) : ''}`;
  }
  get invalid(): string {
    if (!this.state.model) return '';
    const model = this.state.models.find(item => item.id === this.state.model);
    return !model ? 'Выбранная модель недоступна. Обновите каталог или выберите другую модель.'
      : this.state.variant && !model.variants.includes(this.state.variant) ? 'Выбранный вариант размышлений недоступен. Выберите поддерживаемый вариант.' : '';
  }
  get ready(): boolean { return this.state.loaded && !this.state.loading && !this.state.saving && !this.state.dirty && !this.state.error && !this.invalid && !!this.state.model; }
  get sourceLabel(): string {
    if (this.state.dirty) return this.state.source === 'browser' ? 'Выбор из этого браузера — ещё не сохранён для проекта' : 'Выбор изменён — ещё не сохранён';
    return ({ project: 'Из настроек проекта', case: 'Переопределено для сценария', worktree: 'Переопределено для этого worktree', unset: 'Профиль не задан' } as Record<string, string>)[this.state.source] ?? 'Общий профиль проекта';
  }
  private set(value: Partial<AiProfileState>): void { if (!this.disposed) { this.state = { ...this.state, ...value }; this.update(this.state); } }
  async load(preserveDraft = true): Promise<void> {
    if (this.state.saving) return;
    const ticket = ++this.ticket;
    this.set({ loading: true, error: '', notice: '' });
    try {
      const [raw, models] = await Promise.all([this.api.request<AiProfileResource>(this.url), this.api.request<AiProfileModel[]>('/api/opencode/models')]);
      if (ticket !== this.ticket || this.disposed) return;
      const resource = checkedResource(raw, !!this.address.purpose);
      if (!Array.isArray(models) || models.some(model => typeof model.id !== 'string' || !Array.isArray(model.variants))) throw new Error('Каталог моделей не подтверждён.');
      const legacy = !this.state.loaded && resource.revision === 0 && !resource.hasOverride && this.address.legacyPurpose
        ? readAiModelPreference(this.address.legacyPurpose, this.address.projectId, this.address.directory ?? '', !this.address.directory) : null;
      const draft = preserveDraft && this.state.dirty;
      const pair = draft ? { model: this.state.model, variant: this.state.variant } : legacy ?? resource.profile;
      this.set({ models, revision: resource.revision, saved: resource.profile, hasOverride: !!resource.hasOverride,
        source: draft ? this.state.source : legacy ? 'browser' : resource.source ?? 'defaults', loaded: true,
        model: pair?.model ?? '', variant: pair?.variant ?? '', dirty: draft || !!legacy,
        notice: draft ? 'Сохранённый профиль перечитан. Ваш выбор оставлен в форме; перед сохранением сравните его с текущим.' : '' });
    } catch (error) { if (ticket === this.ticket) this.set({ error: message(error) }); }
    finally { if (ticket === this.ticket) this.set({ loading: false }); }
  }
  chooseModel(model: string): void { this.set({ model, variant: '', dirty: true, notice: '' }); }
  chooseVariant(variant: string): void { this.set({ variant, dirty: true, notice: '' }); }
  async save(reset = false): Promise<void> {
    if (!this.state.loaded || this.state.loading || this.state.saving || !reset && this.invalid) return;
    const profile = reset || !this.state.model ? null : { model: this.state.model, variant: this.state.variant };
    const expectedRevision = this.state.revision;
    this.set({ saving: true, error: '', notice: '' });
    try {
      const resource = checkedResource(await this.api.request<AiProfileResource>(this.url, { profile, expectedRevision }), !!this.address.purpose);
      if (this.disposed) return;
      if (resource.revision <= expectedRevision) throw new Error('Сервер не подтвердил сохранение новой версии профиля. Перечитайте настройку; ваш выбор остался в форме.');
      this.set({ revision: resource.revision, saved: resource.profile, model: resource.profile?.model ?? '', variant: resource.profile?.variant ?? '',
        hasOverride: !!resource.hasOverride, source: resource.source ?? 'defaults', dirty: false, notice: reset ? 'Переопределение сброшено. Используется наследуемый профиль.' : 'Профиль сохранён. Начатые запросы не изменены.' });
      const detail = { projectId: this.address.projectId };
      globalThis.dispatchEvent?.(new CustomEvent('todograph-ai-profile-changed', { detail }));
      this.channel?.postMessage(detail);
    } catch (error) { this.set({ error: message(error) }); }
    finally { this.set({ saving: false }); }
  }
  dispose(): void { this.disposed = true; this.ticket++; this.channel?.close(); globalThis.removeEventListener?.('todograph-ai-profile-changed', this.changed); }
}
function message(error: unknown): string { return error instanceof Error ? error.message : 'Не удалось прочитать или сохранить AI-профиль.'; }

function checkedResource(value: AiProfileResource, pluginCase: boolean): AiProfileResource {
  const pair = value?.profile;
  if (!value || !Number.isSafeInteger(value.revision) || value.revision < 0 || pair !== null &&
      (!pair || typeof pair.model !== 'string' || !pair.model || typeof pair.variant !== 'string') ||
      pluginCase && (!['worktree', 'case', 'project', 'unset'].includes(value.source ?? '') || typeof value.hasOverride !== 'boolean'))
    throw new Error('Сервер не подтвердил контракт AI-профиля. Нужен host с поддержкой проектных профилей; обновите приложение и повторите.');
  return value;
}
