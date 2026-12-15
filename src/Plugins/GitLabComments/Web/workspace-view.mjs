import { html, nothing, icon } from '../../UI/sdk.mjs';
import { newestDiscussions } from './presentation-order.mjs';

const disabled = view => view.loading || view.busy;

export function renderConnection(view) {
  const connection = view.connection; if (!connection) return nothing;
  if (!view.connectionEditing) return !connection.configured ? html`<section class="card setup-card" aria-label="Подключение GitLab">
    <div class="setup-icon">${icon('link')}</div><div><h3>${connection.source === 'Disconnected' ? 'GitLab отключён для проекта' : 'Настройте доступ к GitLab'}</h3>
      <p>Укажите сервер и токен один раз для проекта — настройка будет доступна во всех его worktree.</p>
      ${connection.error ? html`<p class="error" role="alert">${connection.error}</p>` : nothing}
      <button class="primary" @click=${() => view.editConnection()} ?disabled=${disabled(view) || !connection.canSave}>Настроить подключение</button>
      ${!connection.canSave ? html`<p class="attention">Защищённое сохранение токена доступно только на Windows. Нужна настройка процесса TodoGraph.</p>` : nothing}
    </div></section>` : nothing;
  return html`<section class="card connection-editor" aria-label="Подключение GitLab"><h3>Доступ к GitLab проекта</h3>
    <p class="hint">Для этого проекта и всех его worktree. Изменение не запускает ревью.</p>
    <form aria-label="Настройка подключения GitLab" @submit=${event => view.saveConnection(event)} @keydown=${event => { if (event.key === 'Escape') { event.preventDefault(); view.cancelConnection(); } }}>
      <div class="fields"><label>Сервер GitLab<input aria-label="Сервер GitLab" type="url" required .value=${view.serverDraft} @input=${event => view.serverDraft = event.target.value} ?disabled=${view.busy} placeholder="https://gitlab.example"></label>
        <label>Личный токен read_api / api<input aria-label="Личный токен read_api" name="gitlab-token" type="password" autocomplete="off" spellcheck="false" ?disabled=${view.busy} placeholder=${connection.authenticated ? 'Пусто — оставить прежний токен' : 'read_api — читать, api — отвечать'}></label></div>
      <label class="write-permission"><input type="checkbox" aria-label="Разрешить ручные ответы в GitLab" .checked=${view.allowWritesDraft} @change=${event => view.allowWritesDraft = event.target.checked} ?disabled=${view.busy}>Разрешить ручные ответы в GitLab</label>
      <label class="write-permission"><input type="checkbox" aria-label="Разрешить удаление своих комментариев" .checked=${view.allowDeleteDraft} @change=${event => view.allowDeleteDraft = event.target.checked} ?disabled=${view.busy}>Разрешить удаление своих комментариев</label>
      <label class="write-permission"><input type="checkbox" aria-label="Разрешить закрытие и переоткрытие обсуждений" .checked=${view.allowResolveDraft} @change=${event => { view.allowResolveDraft = event.target.checked; }} ?disabled=${view.busy}>Разрешить закрытие и переоткрытие обсуждений</label>
      <p class="hint">Для ручных действий нужен личный токен api и права аккаунта в MR. Scope api даёт широкие права API GitLab, не только комментарии. Настройка не подтверждает scope токена и не разрешает ИИ выполнять эти действия. Удаление каждой своей реплики требует отдельного подтверждения.</p>
      <p class="hint">Пустой токен сохраняет прежний только для того же сервера. Для другого сервера введите новый.</p>
      ${view.connectionDraftRevision !== connection.revision ? html`<p class="attention">Настройки изменились. Нажмите «Настроить подключение», чтобы перечитать их; введённый адрес не применится автоматически.</p>` : nothing}
      <div class="actions"><button class="primary" type="submit" ?disabled=${disabled(view) || view.stale || view.connectionDraftRevision !== connection.revision}>Сохранить и проверить</button>
        <button type="button" @click=${() => view.cancelConnection()} ?disabled=${view.busy}>Отмена</button></div>
    </form>
    <details class="connection-details"><summary>Хранение токена и управление доступом</summary><p class="hint">Токен не передаётся ИИ и не возвращается API. На диске он защищён Data Protection и Windows DPAPI текущего пользователя. После переноса на другой компьютер или учётную запись его потребуется ввести заново.</p>
      <p class="hint">Источник: ${connection.source === 'Environment' ? 'настройка сервера TodoGraph' : connection.source === 'Project' ? 'настройка проекта' : 'явное отключение'}. Проверка аккаунта не подтверждает доступ ко всем MR.</p>
      ${connection.configured ? html`<button class="danger" @click=${() => view.disconnectConnection()} ?disabled=${disabled(view)}>Отключить для проекта</button>` : nothing}
    </details></section>`;
}

export function connectForm(view) {
  const worktree = view.worktree;
  return html`<section class="card connect-card" aria-label="Подключение собственного MR"><div class="connect-heading">${icon('merge_type')}<div>
    <h3>${worktree.isCurrent ? 'Изменить собственный MR' : 'MR этой ветки'}</h3><p class="hint">Ветка <code>${worktree.branch ?? 'Detached HEAD'}</code></p></div></div>
    ${view.mrSearch.panel()}
    ${!worktree.branch ? html`<p class="hint">Для поиска MR переключитесь на именованную ветку.</p>` : nothing}
    <details class="manual-mr" .open=${view.editingMr || !!view.urlDraft || !!view.mrError}><summary>Указать ссылку вручную</summary>
    <form aria-label="Подключение MR" aria-busy=${view.busy || view.mrSearch.connecting} @submit=${event => view.connectMr(event)}>
      <label>Ссылка на merge request<input aria-label="URL merge request" aria-describedby="mr-url-hint" type="url" required .value=${view.urlDraft} @input=${event => view.urlDraft = event.target.value} ?disabled=${view.busy || view.mrSearch.connecting} placeholder="https://gitlab.example/group/project/-/merge_requests/123"></label>
      <p class="hint" id="mr-url-hint">Source-ветка MR должна совпадать с веткой этого worktree. Ссылка на родительский MR не подойдёт.</p>
      ${view.mrError ? html`<p class="error" role="alert">${view.mrError} Перечитайте состояние перед повтором — ссылка сохранена.</p>` : nothing}
      <div class="actions"><button class="primary" type="submit" ?disabled=${disabled(view) || view.mrSearch.connecting || !view.connection?.configured || !worktree.branch || !view.urlDraft.trim() || view.stale}>${view.busy ? 'Подключаем MR…' : 'Подключить MR'}</button>
        ${worktree.isCurrent ? html`<button type="button" @click=${() => { view.editingMr = false; view.mrError = ''; }} ?disabled=${view.busy}>Отмена</button>` : nothing}</div>
    </form></details></section>`;
}

export function reviewOptions(view, label = 'review') {
  return html`<tg-ai-profile .address=${{ projectId: view.projectId, pluginId: view.pluginId, purpose: 'review', directory: view.worktreeDirectory, legacyPurpose: 'plugin:gitlab-comments-review' }} modelLabel=${'Модель ' + label} variantLabel=${'Режим ' + label} .disabled=${view.busy || !!view.reviewPending} @profilechange=${event => view.profileChanged(event)}></tg-ai-profile>`;
}

function reviewControls(view, current) {
  return html`<section class="review-controls" aria-label="Управление разбором MR"><section class="review-profile" data-review-settings aria-label="Настройка review" aria-busy=${view.modelLoading}>
      ${reviewOptions(view, 'разбора')}
    </section><div class="review-primary-actions">${view.historyPicker(current)}<button class="primary" @click=${() => view.batches.open()}>${icon('playlist_play')}Массовый разбор</button><span class="hint">Сначала состав, затем подтверждение запуска.</span>${view.batches.summary(current)}</div>
    <p class="review-controls-caption hint">Модель — для новых разборов. Выбор ничего не запускает; обращения к ИИ могут оплачиваться провайдеру.</p></section>`;
}

export function renderWorkspace(view) {
  const connection = view.connection, current = view.subscriptions?.[0];
  return html`<section class="workspace" aria-label="GitLab review" aria-busy=${view.loading || view.busy}>
    ${!current ? html`<header class="workspace-heading"><h2>GitLab review</h2><button @click=${() => view.refreshProjection()} ?disabled=${disabled(view) || view.refreshing}>${icon('refresh')}Обновить</button></header>` : nothing}
    ${view.loading || view.busy ? html`<div class="preloader" role="status" aria-label=${view.busy ? 'Выполняется действие' : 'Загрузка обсуждений'}>${view.busy ? 'Выполняется действие' : view.subscriptions ? 'Обновление состояния' : 'Загрузка обсуждений'}</div>` : nothing}
    ${view.error ? html`<p class="error" role="alert">${view.error}</p>` : nothing}${view.notice ? html`<p class="notice" role="status">${view.notice}</p>` : nothing}
    ${view.replyPending?.invalid ? html`<p class="attention" role="status">Отправка ответов заблокирована: сохранённая запись недоступна. Проверьте историю GitLab; новый запрос не создаётся.</p>` : nothing}
    <div class="connection-read" aria-busy=${view.connectionLoading}>
      ${view.connectionLoading ? html`<span class="preloader" role="status" aria-label="Чтение подключения GitLab">Проверяем подключение</span>` : nothing}
      ${view.connectionError ? html`<p class="error" role="alert">Настройка подключения не подтверждена: ${view.connectionError}</p><button ?disabled=${view.connectionLoading || view.busy} @click=${() => view.loadConnection()}>Повторить загрузку подключения</button>` : nothing}
      ${renderConnection(view)}
    </div>
    ${view.deletion.panel()}
    ${view.resolution.panel()}
    ${view.worktree?.warning ? html`<p class="attention" role="status">${view.worktree.warning}</p>` : nothing}
    ${view.worktree && (!current || view.editingMr) && connection?.configured ? connectForm(view) : nothing}
    ${view.worktree && !current && connection && !connection.configured && !view.connectionLoading && !view.connectionError && !view.loading && !view.stale ? html`<section class="card empty-mr"><h3>Собственный MR не подключён</h3><p>Настройте доступ к GitLab — MR ветки <code>${view.worktree.branch ?? 'Detached HEAD'}</code> найдётся автоматически. Ссылку также можно указать вручную.</p></section>` : nothing}
    ${view.reviewPending ? html`<section class="attention" aria-label="Ожидающий запуск review"><p>${view.reviewPending.invalid ? 'Запись ожидающего запуска повреждена. Новые review заблокированы.' : 'Исход регистрации review не подтверждён. Сохранён исходный RequestId; новый запрос не создаётся.'}</p><button @click=${() => view.reviewPending.invalid ? view.resetInvalidIntent() : view.submitPending()} ?disabled=${disabled(view)}>${view.reviewPending.invalid ? 'Сессии проверены — сбросить запись вкладки' : 'Проверить исходный запуск'}</button></section>` : nothing}
    ${current ? html`<section class="mr-section" aria-label=${`MR ${current.snapshot?.iid ?? current.id}`}><div class="mr-overview"><div class="toolbar"><div class="mr-summary" role="group" aria-label="Сведения о MR"><h3><a href=${current.url} target="_blank" rel="noopener noreferrer">${current.snapshot ? '!' + current.snapshot.iid + ' · ' + current.snapshot.title : current.url}${icon('open_in_new')}</a></h3>
        ${current.snapshot ? html`<p class="mr-summary-meta"><span class="mr-state" data-mr-state=${current.snapshot.state}>${({ opened: 'Открыт', closed: 'Закрыт', merged: 'Влит', locked: 'Заблокирован' })[current.snapshot.state] ?? 'Статус неизвестен'}</span><span class="mr-branches"><code title=${current.snapshot.sourceBranch}>${current.snapshot.sourceBranch}</code> → <code title=${current.snapshot.targetBranch}>${current.snapshot.targetBranch}</code></span></p>` : html`<p class="hint">Данные MR пока не подтверждены.</p>`}
      </div>
      <button aria-label="Обновить из GitLab" @click=${() => view.syncMr(current)} ?disabled=${view.syncing || !connection?.configured}>${icon('refresh')}Обновить</button>
      </div>
      ${reviewControls(view, current)}
      <div class="review-service-actions"><button @click=${() => view.refreshProjection()} ?disabled=${view.refreshing}>Перечитать состояние</button><button @click=${() => view.editMr()}>Изменить MR</button><button @click=${() => view.editConnection()} ?disabled=${!connection?.canSave}>Настроить подключение</button><button @click=${() => view.act(`subscriptions/${current.id}/tracking`, { enabled: !current.enabled }, 'PUT')} ?disabled=${disabled(view)}>${current.enabled ? 'Не отслеживать' : 'Отслеживать'}</button><button aria-expanded=${view.reviewHelp} aria-controls="review-context-help" @click=${() => view.reviewHelp = !view.reviewHelp}>Что получает ИИ</button></div>
      ${view.reviewHelp ? html`<section id="review-context-help" class="review-context-help" aria-label="Что получает ИИ"><p class="hint">Выбранное обсуждение, Diff закреплённой версии MR и ограниченные снимки исходного, опубликованного и локального кода, включая индекс и незакоммиченные изменения. Инструменты запрещены. ИИ предлагает следующий шаг и локальный статус; правка, отправка ответа и закрытие требуют отдельных действий человека.</p></section>` : nothing}
      <p class="hint review-updated">Данные GitLab обновлены: ${current.synchronizedAt ? html`<time datetime=${current.synchronizedAt}>${new Date(current.synchronizedAt).toLocaleString('ru-RU')}</time>` : 'успешное обновление ещё не подтверждено'}. Актуальность кода проверяется в фоне.</p>
      ${current.error ? html`<p class="error" role="alert">${current.error} Последний успешный снимок сохранён, но может быть устаревшим.</p>` : !view.fresh(current) ? html`<p class="attention">Данные требуют обновления. Отметки заблокированы до успешной синхронизации.</p>` : nothing}
      ${view.mrError ? html`<p class="error" role="alert">${view.mrError}</p>` : nothing}
    </div>
       ${view.batches.render(current)}
       ${view.historyPanel(current, false)}
      <h3 class="discussions-heading">Обсуждения <span class="badge">${current.snapshot?.discussions.length ?? 0}</span><span class="hint">Сначала новые</span></h3>
      ${current.snapshot?.discussions.length === 0 ? html`<div class="card"><p>В успешном снимке нет пользовательских комментариев.</p></div>` : newestDiscussions(current.snapshot?.discussions).map(discussion => view.discussion(current, discussion))}
    </section>` : nothing}
    ${view.previousSubscriptions.length ? html`<details class="card previous-mrs"><summary>Прежние и непривязанные MR · ${view.previousSubscriptions.length}</summary><p class="hint">История, отметки и сессии сохранены. Эти MR не назначаются текущему worktree автоматически. Новый review здесь не запускается.</p>${view.previousSubscriptions.map(item => html`<details class="card"><summary>!${item.snapshot?.iid} · ${item.snapshot?.title ?? item.url}</summary><p><a href=${item.url} target="_blank" rel="noopener noreferrer">${item.url}</a></p><p class="hint">${item.snapshot?.sourceBranch} → ${item.snapshot?.targetBranch}</p><button @click=${() => view.act(`subscriptions/${item.id}/tracking`, { enabled: !item.enabled }, 'PUT')} ?disabled=${disabled(view)}>${item.enabled ? 'Не отслеживать' : 'Отслеживать'}</button>${view.historyPanel(item)}${newestDiscussions(item.snapshot?.discussions).map(discussion => view.discussion(item, discussion, true))}</details>`)}</details>` : nothing}
  </section>`;
}
