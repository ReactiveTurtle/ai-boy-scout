import { computed, signal } from '@angular/core';
import { PluginContext, PluginServiceInterface } from '../../../shared/plugins/plugin.service.interface';
import { PluginCard, PluginFilter, PluginsPageModel } from './plugins.model';
import { pluginReleaseDate } from '../../../shared/plugins/plugin-release-date';

const slotDescriptions: Record<string, { label: string; icon: string }> = {
  'worktree.changes': { label: 'Изменения файлов worktree', icon: 'account_tree' },
  'worktree.commit': { label: 'Коммиты worktree', icon: 'chat_bubble_outline' },
  'worktree.toolbar': { label: 'Панель действий worktree', icon: 'layers' },
  'worktree.tab': { label: 'Вкладка worktree', icon: 'tab' },
  'worktree.panel': { label: 'Панель внутри worktree', icon: 'layers' },
  'worktree.remarks': { label: 'Замечания worktree', icon: 'chat_bubble_outline' },
  'repository.content': { label: 'Список worktree репозитория', icon: 'layers' },
  'repository.toolbar': { label: 'Панель действий репозитория', icon: 'layers' },
  'repository.row-menu': { label: 'Меню строки worktree', icon: 'layers' },
  'repository.row-actions': { label: 'Действия в строке worktree', icon: 'layers' },
  'project.content': { label: 'Экран проекта', icon: 'layers' },
  'project.tab': { label: 'Вкладка проекта', icon: 'tab' },
  'development.dialog': { label: 'Чат разработки worktree', icon: 'chat_bubble_outline' },
  'navigation': { label: 'Меню рабочего пространства', icon: 'extension' },
  'page': { label: 'Отдельная страница', icon: 'extension' },
  'plugin.settings': { label: 'Настройки плагина', icon: 'settings' },
};

export class PluginsViewModel {
  private readonly model = signal<PluginsPageModel>({
    busy: null, notice: null, error: null, loading: true, query: '', filter: 'all', selectedKey: null, configured: {},
  });
  readonly platformError = computed(() => this.service.error());
  readonly busy = computed(() => this.model().busy);
  readonly loading = computed(() => this.model().loading);
  readonly notice = computed(() => this.model().notice);
  readonly error = computed(() => this.model().error);
  readonly query = computed(() => this.model().query);
  readonly filter = computed(() => this.model().filter);
  readonly entries = computed<PluginCard[]>(() => {
    const configured = new Map(Object.entries(this.model().configured));
    const catalog = this.service.catalog();
    return [
      ...catalog.plugins.map(plugin => {
        const interfaceLocations = [...new Set(plugin.contributions.map(item => slotDescriptions[item.slot]?.label ?? `Точка интерфейса «${item.slot}»`))];
        return {
          key: `loaded:${plugin.id}`, id: plugin.id, name: plugin.name, version: plugin.version,
          releasedAt: plugin.releasedAt ?? null, releaseDate: pluginReleaseDate(plugin.releasedAt),
          state: 'loaded' as const, status: 'Включён', icon: plugin.icon || slotDescriptions[plugin.contributions[0]?.slot]?.icon || 'extension',
          description: null,
          scope: plugin.ownerProjectId ? `Проект «${plugin.ownerProjectName ?? plugin.ownerProjectId}»` : 'TodoGraph в целом',
          interfaceLocations,
          message: null, canConfigure: true, enabled: configured.get(plugin.id) ?? true,
          pendingLabel: configured.get(plugin.id) === false ? 'Отключится после перезапуска' : null,
          hasSettings: !plugin.ownerProjectId && plugin.contributions.some(item => item.slot === 'plugin.settings'),
        };
      }),
      ...catalog.errors.map((problem, index) => ({
        key: `problem:${index}:${problem.id}`, id: problem.id, name: problem.id, version: null,
        releasedAt: null, releaseDate: null,
        state: problem.state === 'Disabled' ? 'disabled' as const : 'failed' as const,
        status: problem.state === 'Disabled' ? 'Отключён' : 'Ошибка загрузки',
        icon: problem.state === 'Disabled' ? 'extension_off' : 'error_outline',
        description: problem.state === 'Disabled' ? 'Плагин отключён. Его данные сохранены.' : 'Не удалось загрузить пакет плагина.',
        scope: null, interfaceLocations: [], message: problem.message, canConfigure: problem.state === 'Disabled',
        enabled: configured.get(problem.id) ?? false,
        pendingLabel: configured.get(problem.id) === true ? 'Включится после перезапуска' : null,
        hasSettings: false,
      })),
    ];
  });
  readonly total = computed(() => this.entries().length);
  readonly visible = computed(() => {
    const query = this.query().trim().toLocaleLowerCase('ru');
    return this.entries().filter(plugin => (this.filter() === 'all' || plugin.state === this.filter()) &&
      [plugin.name, plugin.id, plugin.description, plugin.scope, ...plugin.interfaceLocations].join(' ').toLocaleLowerCase('ru').includes(query));
  });
  readonly selected = computed(() => this.visible().find(plugin => plugin.key === this.model().selectedKey) ?? this.visible()[0] ?? null);
  readonly settingsContext: PluginContext = { projectId: '', application: true };

  constructor(private readonly service: PluginServiceInterface) {
    void service.load().finally(() => this.model.update(model => ({ ...model, loading: false })));
  }
  search(query: string): void { this.model.update(model => ({ ...model, query })); }
  setFilter(filter: string): void {
    if (['all', 'loaded', 'disabled', 'failed'].includes(filter)) this.model.update(model => ({ ...model, filter: filter as PluginFilter }));
  }
  select(key: string): void { this.model.update(model => ({ ...model, selectedKey: key })); }
  resetFilters(): void { this.model.update(model => ({ ...model, query: '', filter: 'all' })); }
  toggle(plugin: PluginCard): Promise<void> {
    return plugin.canConfigure ? this.configure(plugin.id, !plugin.enabled) : Promise.resolve();
  }
  private async configure(id: string, enabled: boolean): Promise<void> {
    if (this.busy()) return;
    this.model.update(model => ({ ...model, busy: id, error: null, notice: null }));
    try {
      await this.service.setEnabled(id, enabled);
      this.model.update(model => ({ ...model, configured: { ...model.configured, [id]: enabled },
        notice: 'Настройка сохранена. Вступит в силу после штатного перезапуска TodoGraph; данные не удаляются.' }));
    } catch (error) {
      this.model.update(model => ({ ...model, error: error instanceof Error ? error.message : 'Настройка не сохранена.' }));
    } finally { this.model.update(model => ({ ...model, busy: null })); }
  }
}
