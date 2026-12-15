import { html, nothing } from '../../UI/sdk.mjs';

const labels = { Preserved: 'Файл сохранён', Located: 'Фрагмент найден', Changed: 'Контекст изменён', Deleted: 'Файл отсутствует', Unknown: 'Не удалось сопоставить' };
const sides = { commented: 'Строка, к которой написан комментарий', originalResult: 'Исходный результат MR', published: 'Текущий MR', localHead: 'Локальный HEAD', index: 'Индекс — подготовлено к коммиту', working: 'Рабочий файл' };

export class CodeContextView {
  constructor(host) { this.host = host; this.reset(); }
  reset() { this.generation = (this.generation ?? 0) + 1; this.errors = new Map(); this.pendingKeys = new Set(); this.open = {}; }
  async check(item, discussion) {
    const host = this.host; if (host.busy || host.loading || !host.worktree?.isCurrent || !host.fresh(item)) return;
    const key = item.id + ':' + discussion.id, address = host.scopeAddress, generation = this.generation;
    if (this.pendingKeys.has(key)) return;
    this.pendingKeys.add(key); this.errors.delete(key); host.requestUpdate();
    try {
      await host.request(`subscriptions/${item.id}/code-context`, { method: 'POST', body: JSON.stringify({
        directory: host.worktree.directory, expectedWorktreeRevision: host.worktree.revision,
        discussionId: discussion.id, expectedVersion: discussion.version, expectedBinding: item.reviewBinding }) });
      if (address === host.scopeAddress && generation === this.generation && host.isConnected) await host.load();
    } catch (error) {
      if (address === host.scopeAddress && generation === this.generation && host.isConnected) { this.errors.set(key, error.message); await host.load(); }
    } finally {
      if (address === host.scopeAddress && generation === this.generation) { this.pendingKeys.delete(key); host.requestUpdate(); }
    }
  }
  render(item, discussion, historical) {
    if (historical) return nothing;
    const host = this.host, key = item.id + ':' + discussion.id, view = item.codeContexts?.[discussion.id];
    const context = view?.snapshot, anchors = context?.anchors ?? [], refresh = item.codeRefresh?.[discussion.id];
    const checking = this.pendingKeys.has(key) || refresh?.state === 'Checking' && Date.now() - Date.parse(refresh.at) < 120000;
    return html`<details class="code-evidence" @toggle=${event => { if (this.open[key] !== event.currentTarget.open) { this.open[key] = event.currentTarget.open; host.requestUpdate(); } }}><summary>Исходный код и сравнение версий</summary>
      ${this.open[key] ? html`<div aria-label=${`Доказательства из кода ${discussion.id}`} aria-busy=${checking}>
        <p class="hint">Это исходные данные для разбора, а не оценка актуальности замечания.${context ? ` Снимок: ${new Date(context.observedAt).toLocaleString('ru-RU')}.` : ' Снимок ещё не получен.'}</p>
        ${view?.isCurrent === false ? html`<p class="hint">Снимок изменился; фоновое обновление не заменяет повторный ИИ-разбор.</p>` : nothing}
        ${checking ? html`<div class="preloader" role="status" aria-label="Обновление исходных данных">Обновляем версии кода</div>` : nothing}
        ${this.errors.has(key) || refresh?.state === 'Error' ? html`<p class="error" role="alert">${this.errors.get(key) ?? refresh.error}</p>` : nothing}
        ${view?.warning ? html`<p class="hint">${view.warning}</p>` : nothing}
        <button @click=${() => this.check(item, discussion)} ?disabled=${checking || host.loading || !host.fresh(item)}>Обновить исходные данные</button>
        ${context ? html`
          ${anchors.map(anchor => html`<div class="code-anchor"><p class="hint">Комментарии ${anchor.noteIds.join(', ')} · исходная сторона ${anchor.side === 'Old' ? 'до изменений' : 'после изменений'}</p>
            ${Object.entries(sides).map(([side, label]) => {
              const file = anchor[side]; return html`<details class="code-version"><summary>${label} · ${labels[file.state] ?? (file.state === 'Ready' ? 'исходная версия' : file.state === 'Missing' ? 'файл отсутствует' : 'не подтверждено')}</summary>
                <p class="path">${file.path} · ${file.revision}${file.firstLine ? ` · фрагмент со строки ${file.firstLine}` : ''}</p>
                ${file.warning ? html`<p class="hint">${file.warning}</p>` : nothing}${file.excerpt !== null ? html`<pre>${file.excerpt}</pre>` : nothing}
                ${file.difference ? html`<p class="hint">Отличия от исходного результата MR</p><pre>${file.difference}</pre>` : nothing}</details>`;
            })}
            ${anchor.originalDiff ? html`<details class="code-version"><summary>Исходный Diff комментария · ${anchor.originalDiff.state}</summary>${anchor.originalDiff.warning ? html`<p class="hint">${anchor.originalDiff.warning}</p>` : nothing}${anchor.originalDiff.files.map(file => html`<p class="path">${file.oldPath} → ${file.newPath}</p><pre>${file.diff}</pre>`)}</details>` : nothing}
          </div>`)}
        ` : nothing}
      </div>` : nothing}
    </details>`;
  }
}
