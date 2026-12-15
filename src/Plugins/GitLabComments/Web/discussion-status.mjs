import { html, nothing, icon } from '../../UI/sdk.mjs';
import { commentRelevance } from './comment-relevance.mjs';

export const states = { New: 'Открыто', Selected: 'Открыто', NeedsFix: 'Нужна правка', NeedsResponse: 'Открыто', Reviewed: 'Открыто', Done: 'Закрыто у нас', Ignored: 'Пропущено ранее' };
export const displayState = mark => mark?.state === 'Done' ? 'Done' : mark?.state === 'NeedsFix' ? 'NeedsFix' : 'New';
const icons = { New: 'radio_button_unchecked', Selected: 'rate_review', NeedsFix: 'build', NeedsResponse: 'chat', Reviewed: 'fact_check', Done: 'check_circle', Ignored: 'skip_next' };
export function markStale(item, discussion, mark) {
  if (!mark) return false;
  const review = mark.reviewId && item.reviews?.find(job => job.id === mark.reviewId);
  return mark.version !== discussion.version || !!mark.binding && mark.binding !== item.reviewBinding || review?.codeContext?.isCurrent === false;
}
export function statusBadge(item, discussion) {
  const mark = item.marks[discussion.id], state = displayState(mark), stale = markStale(item, discussion, mark);
  return html`<span class="discussion-status" data-local-state=${state} aria-label=${`Локальный статус: ${states[state] ?? state}${stale ? ', прежний контекст' : ''}`}>
    ${icon(icons[state] ?? 'help')}${states[state] ?? state}
    ${stale ? html`<span class="status-origin">${icon('update')}прежний контекст</span>` : nothing}</span>`;
}

export function relevanceBadge(item, discussion, historical = false) {
  const { state, label, reason } = commentRelevance(item, discussion, historical);
  return html`<span class="comment-relevance" data-relevance=${state} title=${reason} aria-label=${`Актуальность замечания: ${label}`} aria-live="polite">${state === 'Assessing' ? html`<span class="preloader" role="status" aria-label="Оценка актуальности"></span>` : icon('auto_awesome')}<span>ИИ: ${label}</span></span>`;
}
