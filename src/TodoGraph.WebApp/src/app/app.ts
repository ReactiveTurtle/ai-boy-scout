import { Component, computed, inject, signal } from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { filter, map } from 'rxjs';
import { IconComponent } from './core/components/icon/icon.component';
import { OPEN_CODE_INBOX } from './shared/services/open-code-inbox.service.interface';
import { PROJECT_NAVIGATION } from './shared/services/project-navigation.service.interface';
import { ProjectNavigationContext } from './shared/models/project-navigation.models';
import { PluginService } from './shared/plugins/plugin.service';
import { comparePluginContributions } from './shared/plugins/plugin-contribution-order';
import { WORKSHOP_ATTENTION } from './shared/services/workshop-attention.service.interface';

@Component({
  imports: [RouterLink, RouterLinkActive, RouterOutlet, IconComponent],
  selector: 'app-root',
  styleUrl: './app.scss',
  templateUrl: './app.html',
})
export class App {
  private readonly plugins = inject(PluginService);
  readonly pluginPages = computed(() => {
    const seen = new Set<string>();
    // The existing global route is per package, so its first ordered page contribution owns its menu position.
    return this.plugins.catalog().plugins.filter(plugin => !plugin.ownerProjectId)
      .flatMap(plugin => plugin.contributions.filter(ui => ui.slot === 'page').map(ui => ({ ...ui, pluginId: plugin.id, plugin })))
      .sort(comparePluginContributions)
      .filter(item => { if (seen.has(item.pluginId)) return false; seen.add(item.pluginId); return true; })
      .map(item => item.plugin);
  });
  readonly pluginLoadError = computed(() => this.plugins.error());
  private readonly router = inject(Router);
  private readonly currentUrl = toSignal(this.router.events.pipe(filter(event => event instanceof NavigationEnd),
    map(() => this.router.url)), { initialValue: this.router.url });
  private readonly navigation = inject(PROJECT_NAVIGATION);
  private readonly activePage = signal<{ vm?: { navigation?: () => ProjectNavigationContext } } | null>(null);
  readonly isProjectPage = computed(() => /^\/projects\/[^/?#]+(?:\/(?:settings|tasks|worktree|content)|\/extensions\/[^/?#]+\/[^/?#]+)?(?:[?#].*)?$/.test(this.currentUrl()));
  readonly isWorkshopPage = computed(() => /^\/workshop(?:[?#]|$)/.test(this.currentUrl()));
  readonly isProjectArea = computed(() => /^\/(?:[?#]|$)/.test(this.currentUrl()) || this.currentUrl().startsWith('/projects/'));
  readonly projectsLink = computed(() => this.isProjectArea() ? '/' : this.navigation.lastUrl());
  readonly breadcrumbs = computed(() => {
    const url = this.currentUrl();
    if (!this.isProjectArea()) return [];
    const segments = this.router.parseUrl(url).root.children['primary']?.segments.map(segment => segment.path) ?? [];
    const crumbs: { label: string; url: string | null }[] = [{ label: 'Проекты', url: segments.length ? '/' : null }];
    if (segments.length < 2) return crumbs;
    const context = this.activePage()?.vm?.navigation?.();
    const projectUrl = this.router.serializeUrl(this.router.createUrlTree(['/projects', segments[1]]));
    const archive = this.router.parseUrl(url).queryParams['view'] === 'archive';
    crumbs.push({ label: context?.projectName || 'Проект', url: segments.length > 2 || archive ? projectUrl : null });
    if (segments[2] === 'tasks' && segments[3]) {
      const taskUrl = this.router.serializeUrl(this.router.createUrlTree(['/projects', segments[1], 'tasks', segments[3]]));
      crumbs.push({ label: context?.taskTitle || 'Задача', url: segments.length > 4 ? taskUrl : null });
      if (segments[4] === 'rule-review') crumbs.push({ label: 'Ревью по правилам', url: null });
    } else {
      const label = segments[2] === 'settings' ? 'Настройки проекта' : segments[2] === 'rules' ? 'Правила ревью'
        : segments[2] === 'extensions' ? context?.extensionTitle || 'Раздел плагина'
        : segments[2] === 'worktree' ? 'Worktree' : archive ? 'Архив' : segments[2] === 'tasks' ? 'Задачи' : null;
      if (label) crumbs.push({ label, url: null });
    }
    return crumbs;
  });
  readonly pageLabel = toSignal(this.router.events.pipe(filter(event => event instanceof NavigationEnd),
    map(() => this.router.url.startsWith('/workshop') ? 'Мастерская' : this.router.url.startsWith('/inbox') ? 'Входящие' : this.router.url.startsWith('/plugins') ? 'Плагины' : 'TodoGraph')), { initialValue: 'TodoGraph' });
  readonly inboxCount = inject(OPEN_CODE_INBOX).pendingCount;
  readonly workshopAttention = inject(WORKSHOP_ATTENTION);
  readonly workshopAttentionDescription = computed(() => this.workshopAttention.error()
    ? `Статус внимания мастерской подтверждён не полностью. Известных чатов, требующих внимания: ${this.workshopAttention.items().length}. ${this.workshopAttention.error()}`
    : !this.workshopAttention.confirmed() ? 'Проверяем запросы мастерской.'
    : `Чатов, требующих внимания: ${this.workshopAttention.items().length}.`);

  constructor() {
    void this.plugins.load();
    this.router.events.pipe(filter(event => event instanceof NavigationEnd), takeUntilDestroyed())
      .subscribe(event => this.navigation.remember(event.urlAfterRedirects));
  }

  async openProjects(event: MouseEvent): Promise<void> {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    const from = this.router.url;
    const target = this.isProjectArea() ? '/' : await this.navigation.resume();
    if (this.router.url === from) await this.router.navigateByUrl(target);
  }

  onPageActivated(component: unknown): void {
    this.activePage.set(component as { vm?: { navigation?: () => ProjectNavigationContext } });
  }
}
