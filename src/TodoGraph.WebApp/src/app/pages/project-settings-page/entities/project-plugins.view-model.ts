import { computed, signal } from '@angular/core';
import { PluginServiceInterface, ProjectPluginInfo } from '../../../shared/plugins/plugin.service.interface';
import { ProjectPluginFilter, ProjectPluginsModel } from './project-plugins.model';
import { pluginReleaseDate } from '../../../shared/plugins/plugin-release-date';

export class ProjectPluginsViewModel {
  private readonly model = signal<ProjectPluginsModel>({ busy: null, notice: null, query: '', filter: 'all' });
  readonly busy = computed(() => this.model().busy);
  readonly notice = computed(() => this.model().notice);
  private readonly state = computed(() => this.service.projectStates().get(this.projectId));
  readonly loading = computed(() => !this.state() || !!this.state()?.loading);
  readonly error = computed(() => this.state()?.error ?? null);
  readonly plugins = computed(() => this.state()?.catalog?.plugins ?? []);
  readonly confirmed = computed(() => !!this.state()?.catalog && !this.error());
  readonly query = computed(() => this.model().query);
  readonly filter = computed(() => this.model().filter);
  readonly counts = computed(() => {
    const plugins = this.plugins(), enabled = plugins.filter(plugin => plugin.enabled).length;
    return { all: plugins.length, enabled, inactive: plugins.length - enabled };
  });
  readonly filters = computed(() => [
    { id: 'all' as const, label: 'Все', count: this.counts().all },
    { id: 'enabled' as const, label: 'Включённые', count: this.counts().enabled },
    { id: 'inactive' as const, label: 'Неактивные', count: this.counts().inactive },
  ]);
  readonly visiblePlugins = computed(() => {
    const query = this.query().trim().toLocaleLowerCase('ru'), filter = this.filter();
    return this.plugins().filter(plugin => (filter === 'all' || plugin.enabled === (filter === 'enabled')) &&
      (!query || [plugin.name, plugin.id, plugin.version].some(value => value.toLocaleLowerCase('ru').includes(query))))
      .map(plugin => ({ ...plugin, releaseDate: pluginReleaseDate(plugin.releasedAt) }));
  });

  constructor(private readonly service: PluginServiceInterface, readonly projectId: string) { }
  setQuery(query: string): void { this.model.update(model => ({ ...model, query })); }
  setFilter(filter: ProjectPluginFilter): void { this.model.update(model => ({ ...model, filter })); }
  resetFilters(): void { this.model.update(model => ({ ...model, query: '', filter: 'all' })); }
  statusLabel(plugin: ProjectPluginInfo): string {
    return plugin.enabled ? 'Включён для проекта' : !plugin.available ? 'Не загружен' :
      !plugin.configuredEnabled ? 'Отключён для проекта' : 'Зависимость недоступна';
  }
  load(): Promise<void> { this.model.update(model => ({ ...model, notice: null })); return this.service.loadProject(this.projectId, true); }
  async toggle(plugin: ProjectPluginInfo): Promise<void> {
    if (this.busy() || this.loading() || this.error() || !plugin.available) return;
    this.model.update(model => ({ ...model, busy: plugin.id, notice: null }));
    try {
      await this.service.setProjectEnabled(this.projectId, plugin.id, !plugin.configuredEnabled);
      this.model.update(model => ({ ...model, notice: 'Настройка применена к этому проекту. Перезапуск не нужен; данные сохранены.' }));
    } catch { /* The shared project state displays the unconfirmed result and blocks dependent actions. */ }
    finally { this.model.update(model => ({ ...model, busy: null })); }
  }
}
