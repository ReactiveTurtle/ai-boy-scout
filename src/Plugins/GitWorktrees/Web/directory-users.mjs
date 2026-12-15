import { LitElement, css, unsafeCSS } from 'lit';
import { PluginWidget, html, nothing, icon } from '../../UI/sdk.mjs';
import { pluginHttpError } from '../../UI/http-error.mjs';
import styles from './styles.scss';
import './process-stop.mjs';

class DirectoryUsers extends LitElement {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { projectId: { attribute: false }, requestId: { attribute: false }, job: { attribute: false }, result: { state: true }, loading: { state: true }, error: { state: true } };
  constructor() { super(); this.result = null; this.loading = false; this.error = ''; }
  updated(changed) {
    if (changed.has('projectId') || changed.has('requestId')) { this.controller?.abort(); this.result = null; this.error = ''; this.loading = false; void this.refresh(); }
  }
  connectedCallback() { super.connectedCallback(); if (this.hasUpdated) void this.refresh(); }
  disconnectedCallback() { this.controller?.abort(); this.controller = null; this.loading = false; super.disconnectedCallback(); }
  async refresh() {
    if (!this.projectId || !this.requestId || this.loading || !this.isConnected) return;
    const project = this.projectId, request = this.requestId, controller = new AbortController();
    this.controller = controller; this.loading = true;
    const current = () => this.isConnected && this.controller === controller && this.projectId === project && this.requestId === request;
    try {
      const response = await fetch(`/api/plugins/git-worktrees/projects/${encodeURIComponent(project)}/removal-queue/${encodeURIComponent(request)}/directory-users`, { cache: 'no-store', signal: controller.signal });
      const value = await response.json();
      if (!response.ok) throw new Error(pluginHttpError(response.status, value));
      if (!['Ready', 'Partial', 'Unavailable', 'Unsupported'].includes(value.state) || !Array.isArray(value.processes)) throw new Error('Неподдерживаемый ответ диагностики. Обновите приложение.');
      if (!current()) return;
      if (['Ready', 'Partial'].includes(value.state)) { this.result = value; this.error = ''; }
      else this.error = value.message;
    } catch (error) { if (current() && error.name !== 'AbortError') this.error = error.message; }
    finally { if (current()) this.loading = false; }
  }
  userRow(user) {
    const intent = this.job?.processStops?.findLast(stop => stop.pid === user.pid && new Date(stop.startedAt).getTime() === new Date(user.startedAt).getTime());
    return html`<li data-pid=${user.pid}><div class="directory-user-heading"><strong>${user.name ?? 'Имя недоступно'}</strong><span class="badge">PID ${user.pid}</span></div>${user.executable ? html`<p class="path">${user.executable}</p>` : nothing}${user.error ? html`<p class="hint">${user.error}</p>` : nothing}${!user.diagnosticProcess && this.job ? this.stopPanel(user, intent) : nothing}</li>`;
  }
  stopPanel(user, intent) { return html`<tg-worktree-process-stop .context=${{ projectId: this.projectId, directory: this.job?.directory }} .jobId=${this.requestId} .user=${user} .intent=${intent}></tg-worktree-process-stop>`; }
  render() {
    const external = this.result?.processes.filter(user => !user.diagnosticProcess) ?? [];
    const diagnostic = this.result?.processes.filter(user => user.diagnosticProcess) ?? [];
    const past = this.job?.processStops?.filter(stop => !external.some(user => stop.pid === user.pid && new Date(stop.startedAt).getTime() === new Date(user.startedAt).getTime())) ?? [];
    return html`<section class="directory-users" aria-label="Процессы, использующие папку" aria-busy=${this.loading}>
      <strong class="directory-users-heading">${icon('memory')}<span>Связанные программы</span></strong>
      <p class="hint">Эти программы используют папку, но не обязательно мешают удалению. Останавливать их заранее не нужно.</p>
      ${!this.result && this.loading ? html`<span class="preloader" role="status" aria-label="Поиск владельцев папки"></span>` : nothing}
      ${this.result ? html`<ul class="directory-user-list directory-external-users" aria-label="Внешние владельцы папки">${external.map(user => this.userRow(user))}</ul>
        ${!external.length ? html`<p class="directory-users-empty">Внешние владельцы папки не найдены. Это не подтверждение возможности удаления.</p>` : nothing}
        ${diagnostic.length ? html`<section class="directory-diagnostic" aria-label="Сама диагностика TodoGraph"><p class="directory-diagnostic-heading">${icon('info')}<span><strong>Сама диагностика TodoGraph</strong><br>Не закрывайте ради удаления.</span></p><ul class="directory-user-list" aria-label="Служебные процессы диагностики">${diagnostic.map(user => this.userRow(user))}</ul></section>` : nothing}
        <p class="hint">${this.result.message}</p><p class="hint">Последняя проверка: <time datetime=${this.result.checkedAt}>${new Date(this.result.checkedAt).toLocaleString()}</time>${this.error ? ' · данные могли устареть' : ''}</p>` : nothing}
      ${this.error ? html`<p class="error" role="alert">${this.error}</p>` : nothing}
      <button @click=${this.refresh} ?disabled=${this.loading}>${icon('refresh')}Проверить процессы</button>
      ${past.map(stop => this.stopPanel(null, stop))}
    </section>`;
  }
}
customElements.define('tg-worktree-directory-users', DirectoryUsers);
