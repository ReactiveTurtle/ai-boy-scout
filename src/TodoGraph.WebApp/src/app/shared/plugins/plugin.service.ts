import { Injectable, signal } from '@angular/core';
import { PluginCatalog, PluginServiceInterface, ProjectPluginCatalog, ProjectPluginState } from './plugin.service.interface';
import { confirmedProjectAvailability } from './project-plugin-availability';
@Injectable({ providedIn: 'root' })
export class PluginService implements PluginServiceInterface {
  readonly catalog = signal<PluginCatalog>({ apiVersion: 1, plugins: [], errors: [] });
  readonly error = signal<string | null>(null);
  private pending: Promise<void> | null = null;
  private loaded = false;
  private supported = true;
  readonly projectStates = signal<ReadonlyMap<string, ProjectPluginState>>(new Map());
  private readonly projectPending = new Map<string, Promise<void>>();
  private readonly projectRevisions = new Map<string, number>();
  private readonly channel = typeof BroadcastChannel === 'undefined' ? null : new BroadcastChannel('todograph-project-plugins');
  constructor() {
    if (this.channel) this.channel.onmessage = event => {
      if (typeof event.data === 'string' && this.projectStates().has(event.data)) {
        const projectId = event.data;
        void (this.projectPending.get(projectId) ?? Promise.resolve()).then(() => this.loadProject(projectId, true));
      }
    };
  }
  private setProjectState(projectId: string, state: ProjectPluginState): void {
    this.projectStates.update(states => new Map(states).set(projectId, state));
  }
  private readProject(value: ProjectPluginCatalog, projectId: string): ProjectPluginCatalog {
    if (value.projectId !== projectId || !Array.isArray(value.plugins) || value.plugins.some(plugin =>
      typeof plugin.id !== 'string' || typeof plugin.enabled !== 'boolean' || typeof plugin.configuredEnabled !== 'boolean' || typeof plugin.available !== 'boolean'))
      throw new Error('Состояние плагинов проекта не подтверждено.');
    return value;
  }
  loadProject(projectId: string, refresh = false): Promise<void> {
    const pending = this.projectPending.get(projectId);
    if (pending) return pending;
    if (!refresh && this.projectStates().get(projectId)?.catalog) return Promise.resolve();
    const revision = (this.projectRevisions.get(projectId) ?? 0) + 1;
    this.projectRevisions.set(projectId, revision);
    const previous = this.projectStates().get(projectId), confirmed = confirmedProjectAvailability(previous) ?? undefined;
    this.setProjectState(projectId, { catalog: previous?.catalog ?? null, confirmed, loading: true, error: null });
    const operation = (async () => {
      try {
        await this.load();
        if (this.error()) throw new Error(this.error()!);
        let catalog: ProjectPluginCatalog, updatedAt: number | null = null;
        if (!this.supported) catalog = { projectId, plugins: [] }; // Legacy hosts have no plugin capability to re-enable.
        else {
          const response = await fetch(`/api/plugins/projects/${encodeURIComponent(projectId)}`);
          if (!response.ok) throw new Error('Не удалось загрузить плагины проекта.');
          catalog = this.readProject(await response.json(), projectId);
          updatedAt = Date.now();
        }
        if (this.projectRevisions.get(projectId) === revision) this.setProjectState(projectId, { catalog, confirmed: { catalog, updatedAt }, loading: false, error: null });
      } catch (error) {
        if (this.projectRevisions.get(projectId) === revision) this.setProjectState(projectId, { catalog: null, confirmed, loading: false,
          error: error instanceof Error ? error.message : 'Плагины проекта недоступны.' });
      } finally { this.projectPending.delete(projectId); }
    })();
    this.projectPending.set(projectId, operation);
    return operation;
  }
  async setProjectEnabled(projectId: string, id: string, enabled: boolean): Promise<void> {
    this.projectRevisions.set(projectId, (this.projectRevisions.get(projectId) ?? 0) + 1);
    const previousState = this.projectStates().get(projectId), previous = previousState?.catalog ?? null;
    this.setProjectState(projectId, { catalog: previous, loading: true, error: null });
    try {
      const response = await fetch(`/api/plugins/projects/${encodeURIComponent(projectId)}/${encodeURIComponent(id)}/enabled`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ enabled }),
      });
      if (!response.ok) throw new Error('Не удалось подтвердить настройку. Обновите состояние перед повторным действием.');
      const catalog = this.readProject(await response.json(), projectId);
      if (catalog.plugins.find(plugin => plugin.id === id)?.configuredEnabled !== enabled) throw new Error('Настройка плагина не подтверждена.');
      this.projectRevisions.set(projectId, (this.projectRevisions.get(projectId) ?? 0) + 1);
      // The response is authoritative for enablement, but is not a new GET/read timestamp.
      this.setProjectState(projectId, { catalog, confirmed: { catalog, updatedAt: previousState?.confirmed?.updatedAt ?? null }, loading: false, error: null });
    } catch (error) {
      this.projectRevisions.set(projectId, (this.projectRevisions.get(projectId) ?? 0) + 1);
      this.setProjectState(projectId, { catalog: null, loading: false, error: error instanceof Error ? error.message : 'Настройка не подтверждена.' });
      throw error;
    } finally { this.channel?.postMessage(projectId); }
  }
  async setEnabled(id: string, enabled: boolean): Promise<void> {
    const response = await fetch(`/api/plugins/${encodeURIComponent(id)}/enabled`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ enabled }) });
    if (!response.ok) throw new Error('Не удалось сохранить настройку плагина.');
    const receipt = await response.json();
    if (receipt.id !== id || receipt.enabled !== enabled || receipt.restartRequired !== true) throw new Error('Настройка плагина не подтверждена.');
  }
  load(): Promise<void> {
    if (this.pending) return this.pending;
    if (this.loaded) return Promise.resolve();
    this.pending = (async () => {
      try {
        const response = await fetch('/api/plugins');
        if (response.status === 404) { this.supported = false; this.loaded = true; return; } // Legacy fixture/server: no invented plugin operations.
        if (!response.ok) throw new Error('Каталог плагинов недоступен.');
        if (!response.headers.get('Content-Type')?.includes('application/json')) { this.supported = false; this.loaded = true; return; } // Legacy SPA fallback is not a plugin catalog.
        const catalog = await response.json() as PluginCatalog;
        if (catalog.apiVersion !== 1 || !Array.isArray(catalog.plugins)) throw new Error('Неподдерживаемый plugin ABI.');
        this.catalog.set(catalog); this.error.set(null); this.loaded = true;
      } catch (error) { this.error.set(error instanceof Error ? error.message : 'Плагины недоступны.'); }
      finally { this.pending = null; }
    })();
    return this.pending;
  }
}
