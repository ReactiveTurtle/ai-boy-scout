import { PluginWidget, html, nothing } from 'todograph:ui/sdk.mjs';

class CommentApiPanel extends PluginWidget {
  static properties = { ...PluginWidget.properties, comments: { state: true }, loaded: { state: true }, updatedAt: { state: true } };
  constructor() { super(); this.pluginId = 'comment-api-panel'; this.comments = []; this.loaded = false; this.updatedAt = null; this.scope = ''; this.read = null; }
  async load() {
    const scope = JSON.stringify([this.projectId, this.directory]);
    if (scope !== this.scope) { this.comments = []; this.loaded = false; this.updatedAt = null; this.error = ''; this.scope = scope; }
    this.read?.abort(); const read = new AbortController(); this.read = read;
    const current = () => this.isConnected && this.read === read && this.scope === scope;
    if (!this.projectId || !this.directory) return;
    this.busy = true;
    try {
      const value = await this.request('comments?' + new URLSearchParams({ directory: this.directory }), { signal: read.signal });
      if (!current()) return;
      if (value.sourceAvailable !== true) { this.error = value.reason || 'Источник Diff недоступен. Панель продолжает работать.'; return; }
      if (!Array.isArray(value.comments?.items)) throw new Error('Источник не передал совместимый список замечаний.');
      this.comments = value.comments.items; this.loaded = true; this.error = ''; this.updatedAt = new Date().toISOString();
    } catch (error) { if (current() && !read.signal.aborted) this.error = error.message || 'Не удалось прочитать источник Diff.'; }
    finally { if (current()) this.busy = false; }
  }
  disconnectedCallback() { this.read?.abort(); this.read = null; super.disconnectedCallback(); }
  render() {
    return html`<section aria-label="Публичный API комментариев" aria-busy=${this.busy && !this.loaded ? 'true' : 'false'}>
      <p class="hint">Данные принадлежат Diff. Панель получает их через объявленный публичный API.</p>
      ${this.busy && !this.loaded ? html`<span class="preloader" role="status" aria-label="Читаем источник Diff">Читаем источник Diff…</span>` : nothing}
      ${this.error ? html`<p class="error" role="alert">${this.error}</p>${this.loaded ? html`<p class="hint">Показан предыдущий снимок, свежесть не подтверждена.</p>` : nothing}` : nothing}
      <button type="button" @click=${() => this.load()} ?disabled=${this.busy}>Перечитать источник Diff</button>
      ${this.updatedAt ? html`<p class="hint">Получено: <time datetime=${this.updatedAt}>${new Date(this.updatedAt).toLocaleTimeString('ru-RU')}</time></p>` : nothing}
      ${this.comments.map(comment => html`<article data-comment-id=${comment.id}><p>${comment.text}</p><p class="hint">${comment.target?.path ?? ''}</p></article>`)}
      ${this.loaded && !this.error && !this.comments.length ? html`<p>В Diff пока нет локальных замечаний.</p>` : nothing}
    </section>`;
  }
}
customElements.define('tg-comment-api-panel', CommentApiPanel);
