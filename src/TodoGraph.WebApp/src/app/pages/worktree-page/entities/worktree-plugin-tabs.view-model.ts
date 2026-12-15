import { computed, signal } from '@angular/core';
import { PluginServiceInterface, PluginTabStatus } from '../../../shared/plugins/plugin.service.interface';
import { comparePluginContributions } from '../../../shared/plugins/plugin-contribution-order';

// Preserve the requested URL value until discovery can resolve it, including an unknown alias.
export type WorktreeSection = string;
export interface WorktreePluginTab {
  key: WorktreeSection; pluginId: string; slot: string; element: string; title: string; pluginName: string; enabled: boolean; reason: string | null; order: number; aliases: string[];
}

/** Host-owned discovery and availability; never imports or implements a plugin's UI. */
export class WorktreePluginTabsViewModel {
  private readonly visited = signal<ReadonlySet<string>>(new Set());
  private readonly statuses = signal<ReadonlyMap<string, PluginTabStatus>>(new Map());
  private readonly projectState = computed(() => this.service.projectStates().get(this.projectId));
  readonly loading = computed(() => !this.projectState() || !!this.projectState()?.loading);
  readonly error = computed(() => this.projectState()?.error ?? this.service.error());
  readonly selected = computed(() => this.section() !== 'work' && this.section() !== 'changes');
  readonly entries = computed<WorktreePluginTab[]>(() => {
    const states = new Map(this.projectState()?.catalog?.plugins.map(plugin => [plugin.id, plugin]) ?? []);
    return this.service.catalog().plugins
      .filter(plugin => !plugin.ownerProjectId || plugin.ownerProjectId === this.projectId)
      .flatMap(plugin => plugin.contributions.filter(ui => ui.slot === 'worktree.tab' && typeof ui.title === 'string')
         .map(ui => ({ key: `plugin:${plugin.id}:${ui.element}` as WorktreeSection, pluginId: plugin.id, slot: ui.slot, element: ui.element,
          title: ui.title!, pluginName: plugin.name, enabled: !!states.get(plugin.id)?.enabled,
           reason: states.get(plugin.id)?.reason ?? null, order: ui.order, aliases: Array.isArray(ui.aliases) ? ui.aliases.filter(alias => typeof alias === 'string') : [] })))
       .sort(comparePluginContributions);
  });
  private matches(value: string): WorktreePluginTab[] {
    return value === 'work' || value === 'changes' ? [] : this.entries().filter(tab => tab.key === value || tab.aliases.includes(value));
  }
  private readonly selectedMatches = computed(() => this.selected() ? this.matches(this.section()) : []);
  readonly selectedTab = computed(() => this.selectedMatches().length === 1 ? this.selectedMatches()[0] : null);
  readonly resolved = computed(() => this.selectedTab()?.key ?? this.section());
  readonly visible = computed(() => this.entries().filter(tab => (!this.loading() && !this.error() && tab.enabled) || tab.key === this.selectedTab()?.key));
  readonly mounted = computed(() => this.loading() || this.error() ? [] : this.entries().filter(tab => tab.enabled && (this.visited().has(tab.key) || tab.key === this.selectedTab()?.key)));
  readonly unavailable = computed(() => {
    if (!this.selected() || this.loading()) return null;
    if (this.error()) return this.error();
    if (this.selectedMatches().length > 1) return `Адрес вкладки «${this.section()}» неоднозначен: его объявляют несколько расширений. Откройте нужную вкладку по её названию.`;
    const tab = this.selectedTab();
    return !tab ? 'Вкладка плагина недоступна. Проверьте установку пакета и его принадлежность проекту.' :
      !tab.enabled ? tab.reason ?? 'Плагин отключён для этого проекта.' : null;
  });
  constructor(private readonly service: PluginServiceInterface, private readonly projectId: string, private readonly section: () => WorktreeSection) {
    void service.load(); if (projectId) void service.loadProject(projectId, true);
  }
  visit(section: WorktreeSection): void {
    const matches = this.matches(section), key = matches.length === 1 ? matches[0].key : null;
    if (key && !this.visited().has(key)) this.visited.update(previous => new Set(previous).add(key));
  }
  retry(): void { if (this.projectId) void this.service.loadProject(this.projectId, true); }
  navigationTarget(alias: string): { tab: WorktreePluginTab | null; reason: string | null } {
    if (this.loading() || this.error()) return { tab: null, reason: this.error() ?? 'Доступность вкладок ещё не подтверждена. Повторите проверку перед переходом.' };
    const matches = this.matches(alias);
    if (matches.length > 1) return { tab: null, reason: `Адрес вкладки «${alias}» неоднозначен. Откройте нужную вкладку по её названию.` };
    const tab = matches[0];
    return !tab ? { tab: null, reason: `Вкладка «${alias}» недоступна. Проверьте подключение и принадлежность расширения проекту.` }
      : !tab.enabled ? { tab: null, reason: tab.reason ?? 'Целевая вкладка отключена для этого проекта.' } : { tab, reason: null };
  }
  status(key: string): PluginTabStatus | undefined { return this.statuses().get(key); }
  setStatus(key: string, status: PluginTabStatus): void {
    const old = this.statuses().get(key);
    if (old?.busy !== status.busy || old?.attention !== status.attention || old?.count !== status.count)
      this.statuses.update(previous => new Map(previous).set(key, { ...status }));
  }
  static parse(value: string | null): WorktreeSection {
    return value || 'work';
  }
}
