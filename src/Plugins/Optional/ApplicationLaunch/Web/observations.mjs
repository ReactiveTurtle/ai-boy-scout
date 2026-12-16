import { observationOperations, observationPath, validateObservation, observationStartBlock } from './observation-state.mjs';

// Ephemeral UI projections only. Discovery is not permission and never selects a launch provider.
export class LaunchObservations {
  constructor(widget) { this.widget = widget; this.reset(); }
  get scope() { return JSON.stringify([this.widget.projectId, this.widget.directory, this.widget.context.epoch ?? 0]); }
  get values() { return [...this.sources.values()]; }
  reset() {
    this.dispose(); this.disposed = false; this.address = this.scope; this.sources = new Map(); this.error = ''; this.discovered = false; this.discovering = false; this.discoveredAt = -Infinity;
  }
  dispose() { this.disposed = true; this.epoch = (this.epoch ?? 0) + 1; for (const abort of this.aborts ?? []) abort.abort(); this.aborts = new Set(); }
  current(epoch) { return !this.disposed && this.widget.isConnected && this.address === this.scope && epoch === this.epoch; }
  notify() { this.widget.requestUpdate(); }
  blockStart(name) { return observationStartBlock(this.values, name); }
  async request(path) {
    const abort = new AbortController(); this.aborts.add(abort);
    try { return await this.widget.request(path, { signal: AbortSignal.any([abort.signal, AbortSignal.timeout(15000)]), redirect: 'error', cache: 'no-store', credentials: 'same-origin' }); }
    finally { this.aborts.delete(abort); }
  }
  async load() {
    if (this.disposed || !this.widget.projectId || !this.widget.directory || this.widget.context.active === false || this.widget.context.tree?.main) return;
    if (this.address !== this.scope) this.reset();
    if (!this.discovering && performance.now() - this.discoveredAt >= 15000) void this.discover();
    await Promise.allSettled(this.values.map(source => this.read(source)));
  }
  async discover() {
    if (this.disposed || this.discovering) return;
    const epoch = this.epoch, projectId = this.widget.projectId;
    this.discovering = true; this.notify();
    try {
      const catalog = await this.request(`/api/plugin-catalog?${new URLSearchParams({ projectId })}`);
      if (!this.current(epoch)) return;
      if (!Array.isArray(catalog?.plugins)) throw new Error('Публичный каталог источников недоступен. Проверьте подключение плагинов.');
      const ids = new Set(catalog.plugins.map(plugin => plugin.id));
      for (const source of this.values) if (!ids.has(source.pluginId)) { source.revision++; source.error = 'Источник больше не объявлен в каталоге. Восстановите его подключение.'; source.available = false; }
      const failures = [];
      await Promise.allSettled(catalog.plugins.filter(plugin => plugin.contractVersion && (plugin.ownerProjectId == null || plugin.ownerProjectId === projectId)).map(async plugin => {
        try {
          const descriptor = await this.request(`/api/plugin-catalog/${encodeURIComponent(plugin.id)}?${new URLSearchParams({ projectId })}`);
          if (!this.current(epoch)) return;
          if (descriptor.id !== plugin.id || typeof descriptor.available !== 'boolean' || descriptor.ownerProjectId != null && descriptor.ownerProjectId !== projectId)
            throw new Error('Принадлежность источника не подтверждена.');
          const operations = observationOperations(descriptor), keys = new Set(operations.map(op => JSON.stringify([plugin.id, op.id])));
          for (const [key, source] of this.sources) if (source.pluginId === plugin.id && !keys.has(key)) { source.error = 'Источник больше не поддерживает контракт наблюдения. Нужна совместимая версия.'; source.available = false; }
          for (const operation of operations) {
            const key = JSON.stringify([plugin.id, operation.id]);
            let source = this.sources.get(key);
            if (!source) { source = { pluginId: plugin.id, label: descriptor.name, value: null, reading: false, error: '', names: new Map(), revision: 0 }; this.sources.set(key, source); }
            source.revision++; source.available = descriptor.available; source.label = descriptor.name;
            source.path = observationPath(plugin.id, operation, projectId, this.widget.directory);
            source.error = source.available ? source.error : descriptor.reason || 'Источник отключён. Восстановите подключение в настройках проекта.';
            this.notify(); if (source.available) void this.read(source);
          }
        } catch (error) {
          if (!this.current(epoch)) return;
          failures.push(`${plugin.name}: ${error.message}`);
          for (const source of this.values.filter(value => value.pluginId === plugin.id)) { source.revision++; source.available = false; source.error = error.message; }
        }
      }));
      if (!this.current(epoch)) return;
      this.error = failures.join(' '); this.discovered = true; this.discoveredAt = performance.now();
    } catch (error) { if (this.current(epoch)) { this.error = error.message; this.discoveredAt = performance.now(); } }
    finally { if (this.current(epoch)) { this.discovering = false; this.notify(); } }
  }
  async read(source) {
    if (source.reading || !source.available || !source.path) return;
    const epoch = this.epoch, revision = source.revision, directory = this.widget.directory;
    source.reading = true; this.notify();
    try {
      const value = await this.request(source.path);
      if (!this.current(epoch) || source.revision !== revision || !source.available) return;
      source.value = validateObservation(value, directory); source.error = '';
      for (const run of value.runs) if (run.component) source.names.set(run.manifestPath, run.component);
    } catch (error) {
      if (this.current(epoch) && source.revision === revision) { source.error = error.message; if ([403, 404].includes(error.status)) source.available = false; }
    } finally { if (this.current(epoch)) { source.reading = false; this.notify(); } }
  }
  async retry(source) {
    if (!source || !source.available) { this.discoveredAt = -Infinity; return this.discover(); }
    return this.read(source);
  }
}
