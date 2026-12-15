import { LitElement, html, css, unsafeCSS, nothing } from 'lit';
import { icon } from 'todograph:ui/sdk.mjs';
import { markdown } from 'todograph:ui/markdown.mjs';
import baseStyles from 'todograph:ui/styles.scss';
import styles from './card.scss';
import './code.mjs';

class RemarkCard extends LitElement {
  static properties = { row: { attribute: false }, ordinal: { type: Number }, panelError: { state: true } };
  static styles = [css`${unsafeCSS(baseStyles)}`, css`${unsafeCSS(styles)}`];
  constructor() { super(); this.row = null; this.ordinal = 0; this.panels = []; this.panelError = ''; this.address = ''; }
  disconnectedCallback() {
    super.disconnectedCallback();
    // Lit keyed reorder is not a final unmount. Source-owned drafts stay mounted.
    queueMicrotask(() => { if (!this.isConnected) this.release(); });
  }
  release() {
    for (const panel of this.panels) this.panelConnection?.releasePanel(panel);
    this.panels = []; this.panelConnection = null; this.address = '';
  }
  preparePanels() {
    const row = this.row; if (!row || !this.isConnected) return;
    const address = row.id;
    if (address === this.address && row.connection === this.panelConnection) return;
    this.release(); this.address = address; this.panelConnection = row.connection; this.panelError = '';
    const kinds = row.connection.splitPresentation ? ['answer', 'actions'] : ['discussion'];
    this.panels = kinds.map(kind => row.connection.createPanel(row.item.key, kind));
    if (this.panels.some(panel => !panel)) this.panelError = 'Панель источника не загрузилась. Остальные данные сохранены.';
    this.requestUpdate();
  }
  updated() { this.preparePanels(); }
  render() {
    if (!this.row) return nothing;
    const { item, presentation, connection } = this.row, code = item.code;
    const author = item.author?.trim() ? item.author : null;
    return html`<article class="remark" data-comment-id=${item.key} data-source-id=${this.row.sourceId}>
      <div class="remark-columns"><section class="remark-source-column" aria-label="Исходный код и комментарий">
        <header class="remark-heading"><div class="remark-location">
        <span class=${`source-label source-${presentation.tone}`}>${icon(presentation.icon)}${presentation.label}</span>
        <span class="comment-kind">Замечание</span><span class="remark-number">#${this.ordinal}</span>
        </div></header>
        <div class="remark-code-context" role="group" aria-label="Место комментария">
          <div class="remark-file-heading">${icon(item.path || code?.path ? 'description' : 'chat_bubble_outline')}<span class="remark-file">${code?.path || item.path || 'Общее обсуждение · без привязки к файлу'}</span>${item.lineLabel ? html`<span class="line-badge">${item.lineLabel}</span>` : nothing}</div>
        ${code?.state === 'ready' ? html`<tg-remarks-code .code=${code} .connection=${connection}></tg-remarks-code>` : code ? html`<p class="code-message" aria-busy=${code.state === 'loading'}>${code.state === 'loading' ? html`<span class="preloader" role="status" aria-label="Загрузка исходного кода"></span>` : nothing}${code.message}</p>` : nothing}
        </div>
        <div class="comment-block" data-author-known=${!!author}><span class=${`comment-author-avatar ${author ? '' : 'unknown'}`} aria-hidden="true">${icon(author ? 'person' : 'help_outline')}</span><div class="comment-content"><header class="comment-note-heading"><strong class="comment-author-name">${author ?? 'Автор не указан'}</strong><time datetime=${item.createdAt}>${new Date(item.createdAt).toLocaleString('ru-RU')}</time></header>
          ${item.format === 'markdown' ? html`<div class="comment-text">${markdown(item.text)}</div>` : html`<p class="comment-text plain">${item.text}</p>`}
        </div><footer class="remark-badges" aria-label="Статусы замечания"><span class=${`local-status ${item.closedLocally ? 'closed' : ''}`} aria-label=${`Локальная отметка: ${item.closedLocally ? 'У нас: закрыто' : 'У нас: открыто'}`}>${icon(item.closedLocally ? 'check_circle' : 'radio_button_unchecked')}<span class="local-status-label">${item.closedLocally ? 'У нас: закрыто' : 'У нас: открыто'}</span></span>
          ${item.externalStatus ? html`<span class="external-status">${icon('forum')}<span>${item.externalStatus}</span></span>` : nothing}<span class=${`remark-status ${item.status.tone}`}>${icon(({ neutral: 'info', pending: 'schedule', success: 'check_circle', error: 'error_outline' })[item.status.tone])}<span>${item.status.label}</span></span>
        </footer></div>
      </section><section class=${`remark-answer-column ${item.status.tone === 'error' ? 'answer-error' : ''}`} aria-label="Анализ замечания">
        ${this.panels[0] ?? nothing}
      </section></div>
      ${connection.splitPresentation ? html`<div class="remark-actionbar" aria-label="Действия источника">${this.panels[1] ?? nothing}</div>` : nothing}
      ${this.panelError ? html`<div class="panel-error"><p class="error" role="alert">${this.panelError}</p><button @click=${() => { this.release(); this.preparePanels(); }}>Повторить загрузку панелей</button></div>` : nothing}
    </article>`;
  }
}
customElements.define('tg-remarks-card', RemarkCard);
