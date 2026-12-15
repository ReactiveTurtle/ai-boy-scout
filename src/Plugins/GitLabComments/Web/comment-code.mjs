import { html, nothing } from '../../UI/sdk.mjs';
import { originalCommentCode } from './discussion-context.mjs';
import { commentSyntax } from './comment-syntax.mjs';

// The original comment side is immutable. Never substitute current published or
// working code, even when those versions can be loaded more easily.
export function renderCommentCode(item, discussion, note) {
  const source = originalCommentCode(item, discussion, note);
  if (!source) return nothing;
  const syntax = source.lines ? commentSyntax(source.path, source.lines.map(line => line.text)) : null;
  const context = item.codeContexts?.[discussion.id]?.snapshot, refresh = item.codeRefresh?.[discussion.id];
  const loading = !source.lines && !context && (!refresh || ['Queued', 'Checking'].includes(refresh.state));
  const root = item.url.split('/-/merge_requests/')[0];
  const link = source.path && /^(?:[0-9a-f]{40}|[0-9a-f]{64})$/i.test(source.revision ?? '') ? `${root}/-/blob/${source.revision}/${source.path.split('/').map(encodeURIComponent).join('/')}#L${source.start}` : null;
  return html`<section class="comment-code" aria-label=${`Исходный код комментария ${note.id}`} data-code-revision=${source.revision ?? ''} aria-busy=${loading}>
    <div class="comment-code-heading"><span>Код замечания · ${source.side === 'Old' ? 'до изменений MR' : 'исходная версия MR'}${source.start ? ` · строк${source.end !== source.start ? 'и' : 'а'} ${source.start}${source.end !== source.start ? '–' + source.end : ''}` : ''}</span>
      ${link ? html`<a href=${link} target="_blank" rel="noopener noreferrer" title=${`${source.path} · ${source.revision}`}>${source.path} · ${source.revision.slice(0, 8)}</a>` : nothing}</div>
    ${source.lines ? html`<pre class="comment-code-lines">${source.lines.map((line, index) => html`<span class="comment-code-line" data-original-line=${line.number} data-highlight=${line.selected}><span class="comment-code-number" aria-hidden="true">${line.number}</span><code>${syntax[index].map(token => token.classes ? html`<span class=${token.classes}>${token.text}</span>` : token.text)}</code></span>`)}</pre>${source.limited ? html`<p class="hint">Показана часть диапазона; полный исходный код — по ссылке версии.</p>` : nothing}` : loading ? html`<div class="preloader" role="status" aria-label="Получение исходного кода">Получаем фрагмент исходной версии</div>` : html`<p class="hint">${refresh?.state === 'Error' ? refresh.error : source.warning}</p>`}
  </section>`;
}
