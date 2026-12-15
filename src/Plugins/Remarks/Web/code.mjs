import { LitElement, html, css, unsafeCSS, nothing } from 'lit';
import baseStyles from 'todograph:ui/styles.scss';
import styles from './code.scss';

/** Literal original code, not HTML and not the current worktree file. */
class RemarksCode extends LitElement {
  static properties = { code: { attribute: false }, connection: { attribute: false }, selected: { state: true }, pending: { state: true }, notice: { state: true } };
  static styles = [css`${unsafeCSS(baseStyles)}`, css`${unsafeCSS(styles)}`];
  constructor() { super(); this.code = null; this.connection = null; this.selected = null; this.pending = false; this.notice = ''; this.copyRevision = 0; }
  willUpdate(changed) {
    if (changed.has('code') && (changed.get('code')?.text !== this.code?.text || changed.get('code')?.path !== this.code?.path || changed.get('code')?.firstLine !== this.code?.firstLine) || changed.has('connection')) {
      this.selected = null; this.notice = ''; this.copyRevision++;
    }
  }
  selectLine(index, extend) {
    this.selected = extend && this.selected ? { start: this.selected.start, end: index } : { start: index, end: index };
    this.notice = '';
  }
  async copy(selection = false) {
    if (this.pending || !this.connection?.current() || this.code?.state !== 'ready') return;
    const code = this.code, connection = this.connection, revision = this.copyRevision;
    const lines = code.text.split('\n');
    const text = selection && this.selected ? lines.slice(Math.min(this.selected.start, this.selected.end), Math.max(this.selected.start, this.selected.end) + 1).join('\n') : code.text;
    this.pending = true; this.notice = '';
    const current = () => this.isConnected && this.copyRevision === revision && this.connection === connection && connection.current();
    try {
      if (!navigator.clipboard?.writeText) throw new Error('Буфер обмена недоступен. Выделите исходный код и скопируйте его вручную.');
      await navigator.clipboard.writeText(text);
      if (current()) this.notice = selection ? 'Выбранные строки скопированы полностью.' : 'Исходный фрагмент скопирован полностью.';
    } catch (error) { if (current()) this.notice = error.message || 'Не удалось скопировать. Выделите исходный код и скопируйте вручную.'; }
    finally { this.pending = false; }
  }
  render() {
    const code = this.code; if (code?.state !== 'ready') return nothing;
    const low = this.selected ? Math.min(this.selected.start, this.selected.end) : -1, high = this.selected ? Math.max(this.selected.start, this.selected.end) : -1;
    return html`<section class="original-code" aria-label=${`Сохранённый исходный код · ${code.path}`}>
      <div class="code-toolbar"><div class="code-caption"><strong class="path">Исходный фрагмент</strong><span class="hint selection-hint" id="selection-hint">Номер строки — выбрать; Shift + номер — диапазон.</span></div><div class="actions">
        <button @click=${() => this.copy()} ?disabled=${this.pending}>Копировать код</button>
        ${this.selected ? html`<button @click=${() => this.copy(true)} ?disabled=${this.pending}>Копировать строки ${code.firstLine + low}–${code.firstLine + high}</button><button @click=${() => { this.selected = null; }}>Снять выделение</button>` : nothing}
      </div></div>
      <div class="code-scroll" tabindex="0" role="region" aria-label="Исходный фрагмент кода" aria-describedby="selection-hint"><table><tbody>
        ${code.text.split('\n').map((line, index) => html`<tr class=${index >= low && index <= high && low >= 0 ? 'selected' : ''}><td class="line-number"><button aria-label=${`Выбрать строку ${code.firstLine + index}`} aria-pressed=${index >= low && index <= high && low >= 0} @click=${event => this.selectLine(index, event.shiftKey)}>${code.firstLine + index}</button></td><td class="line-code"><code>${line}</code></td></tr>`)}
      </tbody></table></div>
      ${this.pending ? html`<span class="hint" role="status">Копирование…</span>` : nothing}${this.notice ? html`<p class="hint" role="status">${this.notice}</p>` : nothing}
    </section>`;
  }
}
customElements.define('tg-remarks-code', RemarksCode);
