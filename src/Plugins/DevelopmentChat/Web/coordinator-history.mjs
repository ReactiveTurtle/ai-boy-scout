import { PluginWidget, html, nothing, icon } from '../../UI/sdk.mjs';
import { css, unsafeCSS } from 'lit';
import { repeat } from 'lit/directives/repeat.js';
import { renderNativeMessage } from './external-chat.mjs';
import styles from './external-chat.scss';

class CoordinatorHistory extends PluginWidget {
  static properties = { ...PluginWidget.properties, messages: { state: true }, reading: { state: true }, nextCursor: { state: true }, updatedAt: { state: true } };
  static styles = [PluginWidget.styles, css`${unsafeCSS(styles)}`, css`:host { display: block; flex: none; width: 100%; }`];
  constructor() { super(); this.pluginId = 'development-chat'; this.messages = null; this.reading = false; this.nextCursor = null; this.updatedAt = null; this.generation = 0; }
  updated(changed) { if (changed.has('context') && this.address !== `${this.projectId}:${this.context.ownerId}:${this.context.chatId}`) { this.address = `${this.projectId}:${this.context.ownerId}:${this.context.chatId}`; this.generation++; this.messages = null; this.reading = false; this.nextCursor = null; this.error = ''; void this.load(); } }
  disconnectedCallback() { this.generation++; super.disconnectedCallback(); }
  async load(older = false) {
    if (this.reading || !this.context.ownerId) return;
    const generation = this.generation; this.reading = true;
    try {
      const query = new URLSearchParams({ ownerId: this.context.ownerId }); if (older && this.nextCursor) query.set('cursor', this.nextCursor);
      const page = await this.request(this.url('coordinator/history?') + query);
      if (!this.isConnected || generation !== this.generation) return;
      this.messages = [...new Map([...(older ? this.messages ?? [] : []), ...page.messages].map(item => [item.id, item])).values()]; this.nextCursor = page.nextCursor; this.updatedAt = page.observedAt; this.error = '';
    } catch (error) { if (this.isConnected && generation === this.generation) this.error = error.message; }
    finally { if (this.isConnected && generation === this.generation) this.reading = false; }
  }
  render() { return html`<section class="native-history" aria-label="Контекст подключённого чата" aria-busy=${this.reading && this.messages === null}>
    <div class="heading"><strong>${icon('history')}До подключения · контекст координатора</strong><button type="button" ?disabled=${this.reading} @click=${() => this.load()}>Обновить историю</button></div>
    ${this.updatedAt ? html`<p class="hint">Обновлено: ${new Date(this.updatedAt).toLocaleString('ru-RU')}</p>` : nothing}
    ${this.reading && this.messages === null ? html`<span class="preloader" role="status" aria-label="Загрузка контекста подключённого чата"></span>` : nothing}
    ${this.error ? html`<p class="error" role="alert">${this.error} <button type="button" ?disabled=${this.reading} @click=${() => this.load()}>Повторить чтение истории</button></p>` : nothing}
    ${this.nextCursor ? html`<button type="button" ?disabled=${this.reading} @click=${() => this.load(true)}>Предыдущие сообщения OpenCode</button>` : nothing}
    ${repeat([...(this.messages ?? [])].reverse(), item => item.id, renderNativeMessage)}
    ${this.messages?.length === 0 && !this.nextCursor && !this.error ? html`<p class="hint">Предыдущих сообщений нет. Новые сообщения и ответы координатора показаны в общей ленте.</p>` : nothing}
  </section>`; }
}
customElements.define('tg-coordinator-history', CoordinatorHistory);
