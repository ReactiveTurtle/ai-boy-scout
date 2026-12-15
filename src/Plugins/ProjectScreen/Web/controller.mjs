import { initialRead, projectPlugins } from './model.mjs';
import { normalizeContribution, compareContributions } from 'todograph:ui/contributions.mjs';
import { pluginHttpError } from 'todograph:ui/http-error.mjs';

/** Package-owned presentation state; the host owns persistence and enablement checks. */
export class ProjectScreenController {
  constructor(changed, { fetch: fetcher = globalThis.fetch, now = () => new Date().toISOString(), origin = location.origin, broadcast = () => {} } = {}) {
    this.changed = changed; this.fetcher = fetcher.bind(globalThis); this.now = now; this.origin = origin; this.broadcast = broadcast;
    this.epoch = 0; this.projectId = ''; this.disposed = false; this.operations = new Map(); this.reset();
  }
  reset() {
    this.project = initialRead(); this.plugins = initialRead(); this.navigation = initialRead();
    this.busy = null; this.uncertain = false; this.notice = ''; this.section = 'worktrees'; this.query = ''; this.filter = 'all';
  }
  emit() { if (!this.disposed) this.changed(); }
  setContext(context) {
    const address = JSON.stringify([context.projectId, context.epoch ?? 0]);
    if (address === this.address) return;
    this.cancel(); this.address = address; this.projectId = context.projectId; this.reset(); this.emit();
    if (!/^[0-9a-f-]{36}$/i.test(this.projectId ?? '')) { this.project.error = 'Контекст проекта не подтверждён.'; this.emit(); return; }
    void this.readProject(); void this.readPlugins(); void this.readNavigation();
  }
  cancel() { this.epoch++; for (const operation of this.operations.values()) operation.abort(); this.operations.clear(); }
  dispose() { this.disposed = true; this.cancel(); }
  async json(path, signal, init = {}) {
    const response = await this.fetcher(path, { ...init, signal: AbortSignal.any([signal, AbortSignal.timeout(15000)]),
      credentials: 'same-origin', cache: 'no-store', redirect: 'error', headers: { Accept: 'application/json', ...(init.body ? { 'Content-Type': 'application/json' } : {}) } });
    if (!response.headers.get('Content-Type')?.includes('application/json')) throw new Error('Сервер не подтвердил JSON-ответ. Перечитайте состояние.');
    const value = await response.json();
    if (!response.ok) throw new Error(pluginHttpError(response.status, value));
    return value;
  }
  async read(key, path, parse) {
    if (this.disposed || this.operations.has(key) || key === 'plugins' && this.busy) return;
    const epoch = this.epoch, projectId = this.projectId, abort = new AbortController(); this.operations.set(key, abort);
    const current = () => !this.disposed && epoch === this.epoch && this.operations.get(key) === abort;
    this[key] = { ...this[key], reading: true, error: '' }; this.emit();
    try {
      const value = parse(await this.json(path, abort.signal), projectId);
      if (current()) { this[key] = { value, reading: false, error: '', updatedAt: this.now() }; if (key === 'plugins') this.uncertain = false; }
    } catch (error) { if (current()) this[key] = { ...this[key], reading: false, error: error.message }; }
    finally { if (current()) { this.operations.delete(key); this.emit(); } }
  }
  readProject() {
    return this.read('project', '/api/projects', (value, id) => {
      const project = Array.isArray(value) && value.find(project => project.id === id);
      if (!project || typeof project.name !== 'string' || typeof project.fullPath !== 'string') throw new Error('Проект не найден. Вернитесь к списку проектов или повторите чтение.');
      return { id: project.id, name: project.name, fullPath: project.fullPath };
    });
  }
  readPlugins() { return this.read('plugins', `/api/plugins/projects/${encodeURIComponent(this.projectId)}`, projectPlugins); }
  readNavigation() {
    return this.read('navigation', '/api/plugins', value => {
      if (value?.apiVersion !== 1 || !Array.isArray(value.plugins)) throw new Error('Дополнительные разделы проекта не подтверждены.');
      const links = [];
      for (const plugin of value.plugins) {
        if (plugin.ownerProjectId != null && plugin.ownerProjectId !== this.projectId) continue;
        if (!Array.isArray(plugin.contributions)) throw new Error('Объявления разделов проекта не подтверждены.');
        for (const contribution of plugin.contributions.filter(item => item.slot === 'project.tab')) {
          const item = normalizeContribution(contribution, plugin.id, 'project.tab', this.origin);
          if (!item.title) throw new Error('Название дополнительного раздела не подтверждено.');
          links.push({ ...item, pluginName: plugin.name });
        }
      }
      return links.sort(compareContributions);
    });
  }
  async toggle(pluginId) {
    const plugin = this.plugins.value?.find(plugin => plugin.id === pluginId);
    if (!plugin || !plugin.available || this.disposed || this.busy || this.uncertain || this.plugins.error || this.plugins.reading) return;
    const projectId = this.projectId, epoch = this.epoch, enabled = !plugin.configuredEnabled, abort = new AbortController();
    // Supersede any old read before the write; never let a late GET undo a receipt.
    this.operations.get('plugins')?.abort(); this.operations.delete('plugins'); this.operations.set('save', abort);
    const current = () => !this.disposed && epoch === this.epoch && this.operations.get('save') === abort;
    this.busy = plugin.id; this.notice = ''; this.emit();
    try {
      const plugins = projectPlugins(await this.json(`/api/plugins/projects/${encodeURIComponent(projectId)}/${encodeURIComponent(plugin.id)}/enabled`, abort.signal,
        { method: 'POST', body: JSON.stringify({ enabled }) }), projectId);
      if (plugins.find(item => item.id === plugin.id)?.configuredEnabled !== enabled) throw new Error('Сохранение настройки не подтверждено.');
      if (current()) {
        // A POST receipt is authoritative for state, not a new successful GET time.
        this.plugins = { ...this.plugins, value: plugins, reading: false, error: '' }; this.uncertain = false;
        this.notice = 'Настройка применена к проекту и всем его worktree. Данные сохранены.';
      }
    } catch (error) {
      if (current()) { this.uncertain = true; this.plugins = { ...this.plugins, reading: false,
        error: `${error.message} Исход не подтверждён. Перечитайте состояние перед новым изменением; повторной отправки нет.` }; }
    } finally {
      if (current()) { this.operations.delete('save'); this.busy = null; this.emit(); this.broadcast(projectId); }
    }
  }
}
