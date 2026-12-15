import { computed, signal } from '@angular/core';
import { PluginContext, PluginServiceInterface } from '../../plugin.service.interface';
import { confirmedProjectAvailability } from '../../project-plugin-availability';
import { comparePluginContributions } from '../../plugin-contribution-order';
export class PluginSlotViewModel {
  readonly slot = signal(''); readonly context = signal<PluginContext>({ projectId: '' }); readonly error = signal<string | null>(null);
  readonly pluginId = signal('');
  readonly element = signal(''); readonly importing = signal(false); readonly renderEpoch = signal(0);
  readonly platformError = computed(() => this.service.error());
  readonly persistentSurface = computed(() => this.slot() === 'project.tab' || this.slot() === 'project.content' || this.slot() === 'worktree.panel' || this.slot() === 'repository.content');
  readonly hasMounted = signal(false);
  private readonly projectState = computed(() => this.context().projectId ? this.service.projectStates().get(this.context().projectId) : null);
  private readonly confirmed = computed(() => confirmedProjectAvailability(this.projectState() ?? undefined));
  readonly checking = computed(() => !!this.context().projectId && (!this.projectState() || !!this.projectState()?.loading));
  readonly loading = computed(() => this.checking() && (!this.persistentSurface() || !this.hasMounted()));
  readonly projectError = computed(() => this.projectState()?.error ?? this.platformError());
  readonly holdImports = computed(() => this.persistentSurface() && (!this.context().projectId || this.checking() || !!this.projectError()));
  readonly stale = computed(() => this.persistentSurface() && !!this.confirmed() && !!this.projectError());
  readonly availabilityUpdatedAt = computed(() => this.persistentSurface() ? this.confirmed()?.updatedAt ?? null : null);
  readonly availabilityCheckedAt = computed(() => this.availabilityUpdatedAt() === null ? null : new Date(this.availabilityUpdatedAt()!).toLocaleString('ru-RU'));
   private readonly candidates = computed(() => this.service.catalog().plugins.filter(plugin => (!this.pluginId() || plugin.id === this.pluginId()) &&
      (!plugin.ownerProjectId || plugin.ownerProjectId === this.context().projectId)).flatMap(plugin => plugin.contributions.filter(ui => ui.slot === this.slot() && (!this.element() || ui.element === this.element())).map(ui => ({ ...ui, pluginId: plugin.id, pluginName: plugin.name }))).sort(comparePluginContributions));
  // A managed slot never falls back to a legacy implementation just because a plugin is disabled or failed.
   readonly managed = computed(() => !!this.pluginId() || this.loading() || !!this.projectError() || this.candidates().length > 0);
  readonly disabledReason = computed(() => {
    if (this.checking() || this.projectError()) return null;
     const ids = new Set(this.candidates().map(item => item.pluginId));
     if (this.pluginId()) ids.add(this.pluginId());
     const states = this.projectState()?.catalog?.plugins.filter(plugin => ids.has(plugin.id)) ?? [];
     if (this.pluginId() && !states.length) return 'Пакет не установлен или недоступен в текущем запуске.';
    return states.length && states.every(plugin => !plugin.enabled) ? states.map(plugin => plugin.reason).filter(Boolean).join(' ') : null;
  });
  readonly contributions = computed(() => {
    if (this.persistentSurface()) {
      if (!this.context().projectId) return [];
      const enabled = new Set(this.confirmed()?.catalog.plugins.filter(plugin => plugin.enabled).map(plugin => plugin.id) ?? []);
      return this.candidates().filter(item => enabled.has(item.pluginId));
    }
    if (!this.context().projectId) return this.candidates(); // Application pages have no project scope.
    if (this.loading() || this.projectError()) return [];
    const enabled = new Set(this.projectState()?.catalog?.plugins.filter(plugin => plugin.enabled).map(plugin => plugin.id) ?? []);
    return this.candidates().filter(item => enabled.has(item.pluginId));
  });
  constructor(readonly service: PluginServiceInterface) { void service.load(); }
  activate(projectId: string, refresh = true): void { if (projectId) void this.service.loadProject(projectId, refresh); }
  retryRender(): void { this.renderEpoch.update(value => value + 1); }
}
