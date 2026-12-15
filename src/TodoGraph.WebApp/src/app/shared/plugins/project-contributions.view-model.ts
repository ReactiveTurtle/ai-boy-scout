import { computed } from '@angular/core';
import { PluginServiceInterface } from './plugin.service.interface';
import { confirmedProjectAvailability } from './project-plugin-availability';
import { comparePluginContributions } from './plugin-contribution-order';

/** Discovery only: each consumer mounts its own filtered PluginSlot after host availability checks. */
export class ProjectContributionsViewModel {
  private readonly state = computed(() => this.service.projectStates().get(this.projectId()));
  readonly confirmed = computed(() => confirmedProjectAvailability(this.state()));
  readonly loading = computed(() => !this.confirmed() && (!this.state() || !!this.state()?.loading));
  readonly error = computed(() => this.state()?.error ?? this.service.error());
  readonly updatedAt = computed(() => this.confirmed()?.updatedAt ?? null);
  readonly checkedAt = computed(() => this.updatedAt() === null ? null : new Date(this.updatedAt()!).toLocaleString('ru-RU'));
  readonly entries = computed(() => {
    const states = new Map((this.confirmed()?.catalog ?? this.state()?.catalog)?.plugins.map(plugin => [plugin.id, plugin]) ?? []);
    return this.service.catalog().plugins
      .filter(plugin => !plugin.ownerProjectId || plugin.ownerProjectId === this.projectId())
      .flatMap(plugin => plugin.contributions.filter(ui => ui.slot === this.slot && !!ui.title)
        .map(ui => ({ ...ui, title: ui.title!, key: `${plugin.id}:${ui.element}`, pluginId: plugin.id,
          pluginName: plugin.name, enabled: !!states.get(plugin.id)?.enabled,
          reason: states.get(plugin.id)?.reason ?? 'Пакет не установлен или недоступен для этого проекта.' })))
      .sort(comparePluginContributions);
  });
  readonly available = computed(() => !this.confirmed() ? [] : this.entries().filter(item => item.enabled));
  constructor(private readonly service: PluginServiceInterface, private readonly projectId: () => string, private readonly slot: 'project.tab' | 'worktree.panel') {
    void service.load();
  }
  activate(): void { if (this.projectId()) void this.service.loadProject(this.projectId(), true); }
}
