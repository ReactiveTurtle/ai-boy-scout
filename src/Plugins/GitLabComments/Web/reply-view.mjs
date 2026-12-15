import { html, nothing, icon } from '../../UI/sdk.mjs';

export function replyExpanded(view, item, discussion, includeOpen = true) {
  const key = view.replyKey(item, discussion), receipts = (item.replies ?? []).filter(receipt => receipt.request.discussionId === discussion.id);
  return !!(includeOpen && view.replyOpen[key] || view.replyDrafts[key] ||
    view.replyError && view.replyErrorKey === key ||
    view.replyPending?.subscriptionId === item.id && view.replyPending?.request?.discussionId === discussion.id ||
    receipts.some(receipt => ['Started', 'Unknown'].includes(receipt.state) && !receipt.acknowledgedAt) || receipts.at(-1)?.state === 'Rejected');
}

export function renderReplyComposer(view, item, discussion) {
  const receipts = (item.replies ?? []).filter(receipt => receipt.request.discussionId === discussion.id), latest = receipts.at(-1);
  const blocked = receipts.find(receipt => ['Started', 'Unknown'].includes(receipt.state) && !receipt.acknowledgedAt);
  const draft = view.replyDrafts[view.replyKey(item, discussion)] ?? blocked?.request.body ?? '';
  const pendingHere = view.replyPending?.subscriptionId === item.id && view.replyPending?.request?.discussionId === discussion.id;
  const expanded = replyExpanded(view, item, discussion);
  return html`<section id=${'reply-' + view.replyKey(item, discussion)} class=${expanded ? 'thread-reply expanded' : 'thread-reply'} aria-label=${`Ответ в обсуждение ${discussion.id}`} aria-busy=${view.busy && pendingHere}>
    ${!expanded ? nothing : html`
      ${view.connection?.readOnly ? html`<p class="hint">Черновик можно подготовить без права отправки. Чтобы опубликовать его, настройте ручные ответы проекта.</p><button @click=${() => view.editConnection()} ?disabled=${view.busy || view.loading}>Настроить отправку ответов</button>` : nothing}
      <form @submit=${event => { event.preventDefault(); return view.sendReply(item, discussion); }}>
        <label><span class="reply-label"><span>${icon('edit_note')}Ответить в GitLab</span><span class="hint">Markdown</span></span><textarea aria-label=${`Текст ответа ${discussion.id}`} placeholder="Напишите ответ…" rows="3" maxlength="16000" .value=${draft}
          @input=${event => view.draftReply(item, discussion, event.target.value)} ?disabled=${view.busy || !!blocked || pendingHere}></textarea></label>
        <div class="reply-actions"><span class="hint">${view.connectionLoading ? 'Подтверждаем подключение перед отправкой' : view.connectionError ? 'Для отправки перечитайте подключение' : view.connection?.readOnly ? 'Пока только черновик — отправка выключена' : 'От аккаунта настроенного токена'}</span>${!view.connection?.readOnly ? html`<button class="primary" type="submit" ?disabled=${view.busy || view.loading || view.connectionLoading || !!view.connectionError || !view.connection?.configured || view.stale || !view.fresh(item) || !draft.trim() || !!view.replyPending || !!blocked}>${icon('send')}Отправить ответ</button>` : nothing}</div>
      </form>`}
    ${view.busy && pendingHere ? html`<div class="preloader" role="status" aria-label="Отправка ответа">Отправка ответа в GitLab</div>` : nothing}
    ${latest?.state === 'Rejected' && !(view.busy && pendingHere) ? html`<p class="error" role="alert">${latest.error}</p>` : nothing}
    ${view.replyError && view.replyErrorKey === view.replyKey(item, discussion) && latest?.state !== 'Rejected' && !blocked ? html`<p class="error" role="alert">${view.replyError}</p>` : nothing}
    ${latest?.state === 'Completed' ? html`<p class="reply-success" role="status">${icon('check_circle')}Ответ опубликован · <a href=${`${item.url}#note_${latest.noteId}`} target="_blank" rel="noopener noreferrer">Открыть в GitLab</a></p>` : nothing}
    ${blocked || pendingHere ? html`<div class="attention" role="status"><p>${blocked?.error ?? 'Ожидается подтверждение исходного ответа. Новый ответ не отправляется.'}</p><p>RequestId: <code>${blocked?.requestId ?? view.replyPending.request.requestId}</code></p>
      ${blocked || pendingHere ? html`<button @click=${() => blocked ? view.checkStoredReply(item, blocked) : view.submitReply()} ?disabled=${view.busy || view.loading}>Проверить исходный запрос</button>` : nothing}
      <a href=${`${item.url}#note_${discussion.notes[0].id}`} target="_blank" rel="noopener noreferrer">Проверить обсуждение в GitLab</a>
      ${blocked?.state === 'Unknown' ? html`<button @click=${() => view.acknowledgeReply(item, blocked)} ?disabled=${view.busy || view.loading}>Проверено в GitLab — закрыть ожидание</button>` : nothing}
    </div>` : nothing}
  </section>`;
}
