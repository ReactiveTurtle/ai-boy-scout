import { PluginWidget, html, nothing, icon } from '../../UI/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import styles from './styles.scss';

class ArchiveSettings extends PluginWidget {
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`];
  static properties = { ...PluginWidget.properties, loading: { state: true }, saved: { state: true }, days: { state: true } };
  constructor() { super(); this.pluginId = 'git-worktrees'; this.loading = true; this.saved = null; this.days = ''; this.readRevision = 0; }
  valid(value) { return value && Number.isInteger(value.archiveRetentionDays) && value.archiveRetentionDays >= 1 && value.archiveRetentionDays <= 3650 && typeof value.revision === 'string' && /^(default|[0-9a-f]{32})$/.test(value.revision); }
  async load(preserveDraft = false) {
    if (this.busy) return;
    const revision = ++this.readRevision;
    this.loading = true; this.error = ''; this.notice = ''; this.saved = null;
    try {
      const value = await this.request('/api/plugins/git-worktrees/settings', { cache: 'no-store' });
      if (!this.isConnected || this.readRevision !== revision) return;
      if (!this.valid(value)) throw new Error('Сохранённый срок хранения не подтверждён.');
      this.saved = value;
      if (!preserveDraft) this.days = String(value.archiveRetentionDays);
    } catch (error) { if (this.isConnected && this.readRevision === revision) this.error = error.message; }
    finally { if (this.isConnected && this.readRevision === revision) this.loading = false; }
  }
  async save(event) {
    event.preventDefault();
    if (this.busy || this.loading || !this.saved || !event.target.reportValidity()) return;
    const days = Number(this.days), revision = ++this.readRevision;
    if (!Number.isInteger(days) || days < 1 || days > 3650) { this.error = 'Укажите целое число дней от 1 до 3650.'; return; }
    const previous = this.saved;
    this.busy = true; this.error = ''; this.notice = '';
    try {
      const value = await this.request('/api/plugins/git-worktrees/settings', { method: 'PUT', body: JSON.stringify({ archiveRetentionDays: days, expectedRevision: previous.revision }) });
      if (!this.isConnected || this.readRevision !== revision) return;
      if (!this.valid(value) || value.archiveRetentionDays !== days || value.revision === previous.revision) throw new Error('Сохранение срока не подтверждено. Перечитайте сохранённое значение.');
      this.saved = value; this.notice = 'Срок хранения сохранён. Перезапуск не нужен.';
    } catch (error) {
      if (this.isConnected && this.readRevision === revision) { this.saved = null; this.error = error.message + ' Введённое число сохранено в форме. Перечитайте значение перед повторным сохранением.'; }
    } finally { if (this.readRevision === revision) this.busy = false; }
  }
  disconnectedCallback() { this.readRevision++; super.disconnectedCallback(); }
  render() {
    return html`<section class="archive-settings" aria-label="Хранение архивов worktree" aria-busy=${this.loading || this.busy}>
      <h3>${icon('inventory_2')}Хранение архивов worktree</h3>
      <p>Общий срок для новых архивов всех проектов. Изменение настройки не сокращает срок уже созданных архивов.</p>
      <p class="archive-settings-stage" role="note">Автоочистка включена: ZIP завершённых и отменённых удалений очищаются после закреплённой даты. Архивы незавершённых операций и операций с неизвестным исходом сохраняются. Ошибки и необходимые решения видны в очереди удаления. Старые архивы без исходного отпечатка требуют адресного подтверждения; архивы только метаданных Git не очищаются.</p>
      ${this.loading ? html`<span class="preloader" role="status" aria-label="Загрузка настроек архивов"></span>` : nothing}
      <form @submit=${this.save}>
        <label for="archive-days">Хранить архивы, дней<input id="archive-days" type="number" min="1" max="3650" step="1" required .value=${this.days} @input=${event => { this.days = event.target.value; this.notice = ''; }} ?disabled=${this.loading || this.busy || !this.saved} aria-describedby="archive-days-hint"></label>
        <p id="archive-days-hint" class="hint">От 1 до 3650 дней. По умолчанию — 30. Дата удаления закрепляется при создании архива.</p>
        ${this.saved ? html`<p class="hint">Сохранённый срок: ${this.saved.archiveRetentionDays} дн.</p>` : nothing}
        <div class="actions"><button class="primary" type="submit" ?disabled=${this.loading || this.busy || !this.saved || this.days === String(this.saved.archiveRetentionDays)}>Сохранить</button>
          ${this.busy ? html`<span class="preloader" role="status" aria-label="Сохранение настроек архивов"></span>` : nothing}
          ${this.error ? html`<button type="button" @click=${() => this.load(this.days !== '')} ?disabled=${this.loading || this.busy}>Перечитать сохранённое значение</button>` : nothing}</div>
      </form>
      ${this.error ? html`<p class="error" role="alert">${this.error}</p>` : nothing}
      ${this.notice ? html`<p class="notice" role="status">${this.notice}</p>` : nothing}
    </section>`;
  }
}
customElements.define('tg-worktree-archive-settings', ArchiveSettings);
