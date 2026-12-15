import { html, nothing, icon } from '../../UI/sdk.mjs';
import { renderConnection, reviewOptions } from './workspace-view.mjs';

export function renderRemarksSourceControls(view) {
  const current = view.subscriptions?.[0], connection = view.connection;
  return html`<section class="card remarks-source-controls" aria-label="Источник GitLab">
    <header class="toolbar"><h3>${current ? html`<a href=${current.url} target="_blank" rel="noopener noreferrer">${current.snapshot ? '!' + current.snapshot.iid + ' · ' + current.snapshot.title : 'MR этой ветки'}${icon('open_in_new')}</a>` : 'MR этой ветки'}</h3>
      ${current ? html`<button @click=${() => view.syncMr(current)} ?disabled=${view.syncing || view.loading || view.refreshing || !connection?.configured}>${icon('refresh')}Обновить из GitLab</button>` : nothing}</header>
    ${view.worktree?.warning ? html`<p class="attention" role="status">${view.worktree.warning}</p>` : nothing}
    ${view.error && !view.stale ? html`<p class="error" role="alert">${view.error}</p>` : nothing}${view.notice ? html`<p class="notice" role="status">${view.notice}</p>` : nothing}
    ${view.analysis.error ? html`<p class="error" role="alert">${view.analysis.error}</p>` : nothing}
    ${view.connectionLoading && !connection ? html`<div class="preloader" role="status" aria-label="Чтение подключения GitLab">Проверяем подключение GitLab</div>` : nothing}
    ${view.connectionError ? html`<p class="error" role="alert">Подключение GitLab не подтверждено: ${view.connectionError}</p><button @click=${() => view.loadConnection()} ?disabled=${view.connectionLoading}>Повторить чтение подключения</button>` : nothing}
    ${renderConnection(view)}
    ${current ? html`<div class="actions review-primary-actions">${view.historyPicker(current)}
      <button @click=${() => view.batches.open()}>${icon('playlist_play')}Разобрать GitLab…</button>
      <button @click=${() => view.refreshProjection()} ?disabled=${view.refreshing || view.loading}>Перечитать состояние</button>
      <button @click=${() => view.editMr()}>Изменить MR</button><button @click=${() => view.editConnection()} ?disabled=${!connection?.canSave}>Подключение GitLab</button>
      <button @click=${() => view.act(`subscriptions/${current.id}/tracking`, { enabled: !current.enabled }, 'PUT')} ?disabled=${view.busy || view.loading}>${current.enabled ? 'Не отслеживать' : 'Отслеживать'}</button>
      <button aria-expanded=${view.reviewHelp} @click=${() => { view.reviewHelp = !view.reviewHelp; }}>Что получает ИИ</button>
    </div><section class="source-profile" aria-label="Настройки ИИ GitLab">${reviewOptions(view, 'GitLab')}<p class="hint">Профиль только для новых разборов GitLab; выбор ничего не запускает.</p></section>
    ${view.reviewHelp ? html`<p class="hint">Новый разбор получает выбранное обсуждение, Diff и доступные снимки исходного, опубликованного и локального кода. Поддерживается ограниченное read-only исследование. Правки, ответ в GitLab и закрытие требуют отдельных действий человека.</p>` : nothing}
    <p class="hint">Снимок GitLab: ${current.synchronizedAt ? html`<time datetime=${current.synchronizedAt}>${new Date(current.synchronizedAt).toLocaleString('ru-RU')}</time>` : 'успешное обновление ещё не подтверждено'}. Локальное закрытие не меняет статус GitLab.</p>
    ${current.error ? html`<p class="error" role="alert">${current.error} Прежний снимок сохранён.</p>` : nothing}
    ${view.batches.render(current)}${view.historyPanel(current, false)}` : nothing}
    ${view.worktree && (!current || view.editingMr) && connection?.configured ? html`<section aria-label="Подключение собственного MR">${view.mrSearch.panel()}
      ${!view.editingMr ? html`<button @click=${() => view.editMr()}>Указать MR по ссылке</button>` : html`<form @submit=${event => view.connectMr(event)}><label>Ссылка на merge request<input aria-label="URL merge request" type="url" required .value=${view.urlDraft} @input=${event => { view.urlDraft = event.target.value; }} ?disabled=${view.busy || view.mrSearch.connecting}></label>
      <div class="actions"><button type="submit" ?disabled=${view.busy || view.loading || view.stale || view.mrSearch.connecting || !view.urlDraft.trim() || !view.worktree.branch}>Подключить MR</button><button type="button" @click=${() => { view.editingMr = false; view.mrError = ''; }}>Отмена</button></div></form>`}</section>` : nothing}
    ${view.mrError ? html`<p class="error" role="alert">${view.mrError}</p>` : nothing}
    ${view.reviewPending ? html`<section class="attention" aria-label="Ожидающий запуск review"><p>${view.reviewPending.invalid ? 'Запись ожидающего запуска повреждена. Новые review заблокированы.' : 'Исход регистрации review не подтверждён. Сохранён исходный RequestId.'}</p><button @click=${() => view.reviewPending.invalid ? view.resetInvalidIntent() : view.submitPending()} ?disabled=${view.busy || view.loading}>${view.reviewPending.invalid ? 'Сессии проверены — сбросить запись вкладки' : 'Проверить исходный запуск'}</button></section>` : nothing}
    ${view.replyPending?.invalid ? html`<p class="attention" role="status">Запись ожидающего ответа недоступна. Проверьте историю GitLab; новая отправка заблокирована.</p>` : nothing}
    ${view.deletion.panel()}${view.resolution.panel()}
    ${view.previousSubscriptions.length ? html`<button aria-expanded=${view.sourceHistoryOpen} @click=${() => { view.sourceHistoryOpen = !view.sourceHistoryOpen; }}>Прежние и непривязанные MR · ${view.previousSubscriptions.length}</button>${view.sourceHistoryOpen ? html`<section aria-label="Прежние MR"><p class="hint">Это история, а не текущие замечания worktree. Истории и адресные квитанции сохранены.</p>${view.previousSubscriptions.map(item => html`<section class="card"><h3><a href=${item.url} target="_blank" rel="noopener noreferrer">!${item.snapshot?.iid ?? ''} · ${item.snapshot?.title ?? item.url}</a></h3><button @click=${() => view.act(`subscriptions/${item.id}/tracking`, { enabled: !item.enabled }, 'PUT')} ?disabled=${view.busy || view.loading}>${item.enabled ? 'Не отслеживать' : 'Отслеживать'}</button>${view.historyPanel(item)}${(item.snapshot?.discussions ?? []).map(discussion => view.discussion(item, discussion, true))}</section>`)}</section>` : nothing}` : nothing}
  </section>`;
}
