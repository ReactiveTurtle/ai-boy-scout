import { Injectable, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { TaskPanel, taskPanels } from '../models/project-navigation.models';
import { TODO_GRAPH_API } from './todo-graph-api.service.interface';
import { ProjectNavigationServiceInterface } from './project-navigation.service.interface';

@Injectable({ providedIn: 'root' })
export class ProjectNavigationService implements ProjectNavigationServiceInterface {
  private readonly router = inject(Router);
  private readonly api = inject(TODO_GRAPH_API);
  private readonly storageKey = 'todograph.project-navigation.v1';
  private readonly savedUrl = signal(this.validUrl(this.read(this.storageKey)) ?? '/');
  readonly lastUrl = this.savedUrl.asReadonly();
  private readonly panels = new Map<string, TaskPanel>();

  remember(url: string): void {
    const valid = this.validUrl(url);
    if (valid === null) return;
    this.savedUrl.set(valid);
    this.write(this.storageKey, valid);
  }

  async resume(): Promise<string> {
    const url = this.lastUrl();
    if (url === '/') return url;
    const segments = this.router.parseUrl(url).root.children['primary'].segments;
    const projectId = segments[1].path;
    try {
      const projects = await this.api.listProjects();
      if (!projects.some(project => project.id === projectId)) {
        this.remember('/');
        return '/';
      }
      if (segments[2]?.path === 'tasks' && segments[3] && !await this.api.getTask(projectId, segments[3].path)) {
        const fallback = this.router.serializeUrl(this.router.createUrlTree(['/projects', projectId]));
        this.remember(fallback);
        return fallback;
      }
    } catch {
      // A temporary API outage must not erase the user's last location.
    }
    return url;
  }

  taskPanel(projectId: string, taskId: string): TaskPanel {
    const key = this.panelKey(projectId, taskId);
    const saved = this.panels.get(key) ?? this.read(key);
    return taskPanels.includes(saved as TaskPanel) ? saved as TaskPanel : 'progress';
  }

  saveTaskPanel(projectId: string, taskId: string, panel: TaskPanel): void {
    const key = this.panelKey(projectId, taskId);
    this.panels.set(key, panel);
    this.write(key, panel);
  }

  private panelKey(projectId: string, taskId: string): string {
    return `${this.storageKey}.panel.${encodeURIComponent(projectId)}.${encodeURIComponent(taskId)}`;
  }

  private validUrl(url: string | null): string | null {
    if (!url?.startsWith('/') || url.startsWith('//')) return null;
    try {
      const tree = this.router.parseUrl(url);
      if (Object.keys(tree.root.children).some(outlet => outlet !== 'primary')) return null;
      const group = tree.root.children['primary'];
      if (!group) return url === '/' ? '/' : null;
      if (Object.keys(group.children).length || group.segments.some(segment => Object.keys(segment.parameters).length)) return null;
      const paths = group.segments.map(segment => segment.path);
      if (paths[0] !== 'projects' || !paths[1]) return null;
      const project = paths.length === 2 || paths.length === 3 && ['settings', 'rules', 'tasks', 'worktree', 'content'].includes(paths[2]);
      const task = paths[2] === 'tasks' && !!paths[3] && (paths.length === 4 || paths.length === 5 && paths[4] === 'rule-review');
      const extension = paths.length === 5 && paths[2] === 'extensions' && !!paths[3] && !!paths[4];
      return project || task || extension ? this.router.serializeUrl(tree) : null;
    } catch { return null; }
  }

  private read(key: string): string | null {
    try { return globalThis.localStorage?.getItem(key) ?? null; } catch { return null; }
  }

  private write(key: string, value: string): void {
    try { globalThis.localStorage?.setItem(key, value); } catch { /* Navigation also works without browser storage. */ }
  }
}
