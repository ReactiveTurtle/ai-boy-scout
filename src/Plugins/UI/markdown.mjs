import { marked } from 'marked';
import { html, nothing } from './sdk.mjs';

// Use the installed parser, but render only safe Lit nodes. Raw HTML is never inserted.
function href(value) { try { const url = new URL(value, location.origin); return ['http:', 'https:'].includes(url.protocol) ? url.href : null; } catch { return null; } }
function tokens(items = []) {
  return items.map(token => {
    const content = () => token.tokens ? tokens(token.tokens) : token.text ?? '';
    switch (token.type) {
      case 'space': return nothing;
      case 'heading': return html`<h4>${content()}</h4>`;
      case 'paragraph': return html`<p>${content()}</p>`;
      case 'text': return content();
      case 'strong': return html`<strong>${content()}</strong>`;
      case 'em': return html`<em>${content()}</em>`;
      case 'del': return html`<del>${content()}</del>`;
      case 'codespan': return html`<code>${token.text}</code>`;
      case 'code': return html`<pre><code>${token.text}</code></pre>`;
      case 'br': return html`<br>`;
      case 'hr': return html`<hr>`;
      case 'blockquote': return html`<blockquote>${content()}</blockquote>`;
      case 'list': return token.ordered ? html`<ol start=${token.start ?? 1}>${token.items.map(item => html`<li>${tokens(item.tokens)}</li>`)}</ol>`
        : html`<ul>${token.items.map(item => html`<li>${item.task ? (item.checked ? '☑ ' : '☐ ') : ''}${tokens(item.tokens)}</li>`)}</ul>`;
      case 'link': return href(token.href) ? html`<a href=${href(token.href)} target="_blank" rel="noopener noreferrer">${content()}</a>` : content();
      case 'image': return html`<span>${token.text || 'Изображение'}${href(token.href) ? html` — <a href=${href(token.href)} target="_blank" rel="noopener noreferrer">открыть</a>` : nothing}</span>`;
      case 'table': return html`<div class="table-scroll"><table><thead><tr>${token.header.map(cell => html`<th>${tokens(cell.tokens)}</th>`)}</tr></thead>
        <tbody>${token.rows.map(row => html`<tr>${row.map(cell => html`<td>${tokens(cell.tokens)}</td>`)}</tr>`)}</tbody></table></div>`;
      default: return token.text ?? token.raw ?? '';
    }
  });
}
export function markdown(text) { return html`<div class="markdown">${tokens(marked.lexer(text ?? ''))}</div>`; }
